using System.Net.NetworkInformation;
using System.Diagnostics;

namespace SmartAwake;

/// <summary>
/// Detects download activity by polling NetworkInterface stats
/// and computing bytes received per second across all active interfaces.
/// Uses System.Net.NetworkInformation instead of PerformanceCounter
/// to avoid the heavy Windows Performance infrastructure (~10-25MB).
/// </summary>
public sealed class NetworkActivityDetector : IActivityDetector
{
    private sealed class InterfaceSample(NetworkInterface adapter)
    {
        public NetworkInterface Adapter { get; } = adapter;
        public long? BytesReceived { get; set; }
    }

    private static readonly TimeSpan MinSampleInterval = TimeSpan.FromMilliseconds(500);

    private InterfaceSample[] _interfaces = [];
    private long _lastSampleTime;
    private double? _lastSpeed;
    private long _lastRefreshTime;
    private int _refreshRequested = 1;
    private bool _disposed;

    public string Name => "Network Interface";

    public NetworkActivityDetector()
    {
        // Enumeration is deferred until a consumer actually needs a sample.
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
    }

    /// <summary>
    /// Gets total download speed in bytes/sec.
    /// First call warms up and returns 0. Returns null when the traffic since the
    /// last sample is unknown: the adapter list couldn't be read, no adapter was
    /// readable, or one being tracked failed. An adapter that never gave a reading
    /// doesn't count, so a permanently broken one can't hold the PC awake.
    /// </summary>
    public double? GetDownloadSpeed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(NetworkActivityDetector));
        }

        var now = Stopwatch.GetTimestamp();
        // Out-of-cycle wake-ups (blackout toggles, window show/hide, resume) can
        // land milliseconds after a poll; dividing a small burst by a tiny
        // interval would read as a download spike. Reuse the last rate instead.
        if (_lastSampleTime != 0 && Stopwatch.GetElapsedTime(_lastSampleTime, now) < MinSampleInterval)
        {
            return _lastSpeed;
        }

        var refreshed = true;
        if (Interlocked.Exchange(ref _refreshRequested, 0) != 0 ||
            Stopwatch.GetElapsedTime(_lastRefreshTime, now) >= TimeSpan.FromSeconds(30))
        {
            refreshed = RefreshInterfaces(now);
        }

        long received = 0;
        var readable = 0;
        var lostReading = false;
        foreach (var sample in _interfaces)
        {
            try
            {
                var current = sample.Adapter.GetIPStatistics().BytesReceived;
                // Track each adapter separately: a VPN appearing or a counter
                // resetting must not create a giant positive/negative spike.
                if (sample.BytesReceived is { } previous && current >= previous)
                    received += current - previous;
                sample.BytesReceived = current;
                readable++;
            }
            catch (NetworkInformationException)
            {
                lostReading |= sample.BytesReceived is not null;
                sample.BytesReceived = null;
                Interlocked.Exchange(ref _refreshRequested, 1);
            }
        }
        var elapsed = _lastSampleTime == 0 ? 0 : Stopwatch.GetElapsedTime(_lastSampleTime, now).TotalSeconds;
        _lastSampleTime = now;
        var available = refreshed && !lostReading && (readable > 0 || _interfaces.Length == 0);
        _lastSpeed = !available ? null : elapsed > 0 ? received / elapsed : 0;
        return _lastSpeed;
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e) =>
        Interlocked.Exchange(ref _refreshRequested, 1);

    private bool RefreshInterfaces(long now)
    {
        _lastRefreshTime = now;
        try
        {
            var previous = _interfaces.ToDictionary(s => s.Adapter.Id);
            _interfaces = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                            n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                            HasUnicastAddress(n))
                .Select(n => new InterfaceSample(n)
                {
                    BytesReceived = previous.TryGetValue(n.Id, out var old) ? old.BytesReceived : null
                }).ToArray();
            return true;
        }
        catch (NetworkInformationException ex)
        {
            Console.WriteLine($"[NetworkActivityDetector] Refresh failed: {ex.Message}");
            Interlocked.Exchange(ref _refreshRequested, 1);
            return false;
        }
    }

    // On .NET Core, NDIS filter layers (WFP, QoS, Native WiFi, VPN filters) are
    // listed as separate "Up" adapters that mirror their parent's byte counters.
    // They carry no IP address, so requiring one counts each link exactly once.
    private static bool HasUnicastAddress(NetworkInterface adapter)
    {
        try
        {
            return adapter.GetIPProperties().UnicastAddresses.Count > 0;
        }
        catch (NetworkInformationException)
        {
            return false;
        }
    }

    public static double ToKilobytesPerSecond(double bytesPerSecond)
    {
        return bytesPerSecond / 1024d;
    }

    public static double ToMegabytesPerSecond(double bytesPerSecond)
    {
        return bytesPerSecond / (1024d * 1024d);
    }

    public static string FormatSpeed(double bytesPerSecond)
    {
        if (bytesPerSecond >= 1024d * 1024d)
        {
            return $"{ToMegabytesPerSecond(bytesPerSecond):0.00} MB/s";
        }

        return $"{ToKilobytesPerSecond(bytesPerSecond):0.0} KB/s";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        _interfaces = [];
    }
}
