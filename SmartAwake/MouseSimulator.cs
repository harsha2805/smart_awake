using System.Runtime.InteropServices;

namespace SmartAwake;

public sealed class MouseSimulator : IDisposable
{
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out WinPoint lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [StructLayout(LayoutKind.Sequential)]
    private struct WinPoint
    {
        public int X;
        public int Y;
    }

    private readonly object _sync = new();
    private readonly Random _random = new();
    private CancellationTokenSource? _cts;
    private Task? _task;
    private bool _disposed;

    public bool IsRunning
    {
        get
        {
            lock (_sync)
            {
                return _cts is not null && !_cts.IsCancellationRequested;
            }
        }
    }

    public void Start(int intervalMinSeconds, int intervalMaxSeconds)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(MouseSimulator));
            }

            if (_cts is not null)
            {
                return;
            }

            var minMs = Math.Max(1, intervalMinSeconds) * 1000;
            var maxMs = Math.Max(minMs, intervalMaxSeconds * 1000);

            _cts = new CancellationTokenSource();
            var token = _cts.Token;

            _task = Task.Run(async () =>
            {
                Console.WriteLine($"[MouseSimulator] Started (interval {intervalMinSeconds}-{intervalMaxSeconds}s)");

                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        var delay = _random.Next(minMs, maxMs + 1);
                        await Task.Delay(delay, token);

                        if (token.IsCancellationRequested)
                        {
                            break;
                        }

                        MoveMouseRandomly();
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }

                Console.WriteLine("[MouseSimulator] Stopped");
            }, token);
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        Task? task;

        lock (_sync)
        {
            cts = _cts;
            task = _task;
            _cts = null;
            _task = null;
        }

        if (cts is not null)
        {
            cts.Cancel();

            try
            {
                task?.Wait(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // Ignore
            }

            cts.Dispose();
        }
    }

    private void MoveMouseRandomly()
    {
        if (!GetCursorPos(out var pos))
        {
            return;
        }

        var offsetX = _random.Next(-15, 16);
        var offsetY = _random.Next(-15, 16);

        // Ensure at least some movement
        if (offsetX == 0 && offsetY == 0)
        {
            offsetX = 5;
        }

        SetCursorPos(pos.X + offsetX, pos.Y + offsetY);

        Console.WriteLine($"[MouseSimulator] Moved cursor by ({offsetX}, {offsetY})");
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        Stop();
    }
}
