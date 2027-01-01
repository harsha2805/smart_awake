using System.Collections.Concurrent;
using System.Diagnostics;
using SmartAwake;

if (args.Contains("--update"))
{
    await UpdateServiceTests.RunAsync();
    return;
}

if (args.Contains("--startup"))
{
    StartupManagerTests.Run();
    return;
}

if (args.Contains("--screensaver"))
{
    ScreensaverTests.Run();
    return;
}

if (args.Contains("--settings"))
{
    SettingsStoreTests.Run();
    return;
}

if (args.Contains("--scheduler"))
{
    PowerSchedulerTests.Run();
    return;
}

if (args.Contains("--tasks"))
{
    TaskMonitorTests.Run();
    return;
}

if (args.Contains("--tray"))
{
    TrayIconTests.Run();
    return;
}

if (args.Contains("--network"))
{
    // The real adapters of this PC, past the 30-second refresh: a reading that is
    // wrongly "unavailable" would keep a download session from ever finishing.
    using var real = new NetworkActivityDetector();
    var unavailable = 0;
    var active = 0;
    const int samples = 35;
    for (var i = 0; i < samples; i++)
    {
        var speed = real.GetDownloadSpeed();
        if (speed is null) unavailable++;
        if (speed > 0) active++;
        await Task.Delay(1000);
    }
    Console.WriteLine($"{samples} real network samples: {unavailable} unavailable, {active} with traffic");
    Check(unavailable == 0, "Real adapters give a reading on every sample");
    return;
}

if (args.Contains("--benchmark"))
{
    using var detector = new NetworkActivityDetector();
    for (var i = 0; i < 20; i++) detector.GetDownloadSpeed();
    var allocated = GC.GetAllocatedBytesForCurrentThread();
    using var process = Process.GetCurrentProcess();
    var cpu = process.TotalProcessorTime;
    var watch = Stopwatch.StartNew();
    for (var i = 0; i < 1000; i++) detector.GetDownloadSpeed();
    watch.Stop();
    Console.WriteLine($"BENCHMARK 1000 network samples: {watch.Elapsed.TotalMilliseconds:F2} ms wall, " +
        $"{(process.TotalProcessorTime - cpu).TotalMilliseconds:F2} ms CPU, " +
        $"{GC.GetAllocatedBytesForCurrentThread() - allocated:N0} allocated bytes");
    return;
}

using var cancellation = new CancellationTokenSource();
var fake = new CountingDetector();
var controller = new AwakeController();
using var engine = new SmartAwakeEngine([fake], controller,
    new SmartAwakeBehaviorOptions(100, 2, 1, 0));
engine.SetSmartMode(false);
engine.Start(cancellation.Token);
await Task.Delay(250);
var before = fake.Samples;
await Task.Delay(4500);
var idleSamples = fake.Samples - before;
Console.WriteLine($"Idle background detector samples in 4.5 seconds: {idleSamples}");
Check(idleSamples == 0, "No detector polling while idle in background");
engine.SetKeepAwakeIndefinitely(true);
await Until(() => engine.GetCurrentStatus().IsAwake);
before = fake.Samples;
await Task.Delay(2300);
Check(fake.Samples == before, "Indefinite hold needs no network polling");
engine.SetDisplayBehaviorMode(DisplayBehaviorMode.Default);
await Until(() => controller.Calls.Any(c => c.Mode == DisplayBehaviorMode.Default));
engine.ClearKeepAwakeOverride();
await Until(() => !engine.GetCurrentStatus().IsAwake);
engine.SetKeepAwakeFor(TimeSpan.FromMilliseconds(300));
await Until(() => engine.GetCurrentStatus().IsAwake);
await Until(() => !engine.GetCurrentStatus().IsAwake);
Check(!engine.GetCurrentStatus().KeepAwakeUntilLocal.HasValue, "Timed hold expires without background polling");
before = fake.Samples;
engine.SetNetworkMetricsEnabled(true);
await Until(() => fake.Samples > before);
await Task.Delay(2200);
Check(fake.Samples >= before + 2, "Visible metrics resume periodic sampling");
engine.SetNetworkMetricsEnabled(false);
await Task.Delay(100);
before = fake.Samples;
await Task.Delay(2200);
Check(fake.Samples == before, "Hiding metrics suspends sampling again");
fake.Speed = 200 * 1024;
engine.SetSmartMode(true);
await Until(() => engine.GetCurrentStatus().IsActive);
Check(engine.GetCurrentStatus().IsAwake, "Download activity holds system awake");

fake.Speed = 0;
await Until(() => engine.GetCurrentStatus().IdleDuration > TimeSpan.Zero);
foreach (var throws in new[] { false, true })
{
    if (throws) fake.Throws = true; else fake.Unavailable = true;
    await Until(() => !engine.GetCurrentStatus().SpeedAvailable);
    var idleBefore = engine.GetCurrentStatus().IdleDuration;
    await Task.Delay(4500);
    Check(engine.GetCurrentStatus().IdleDuration == idleBefore && engine.GetCurrentStatus().IsAwake,
        $"{(throws ? "A failing detector" : "An unavailable reading")} pauses the idle clock and stays awake");
    fake.Throws = fake.Unavailable = false;
    await Until(() => engine.GetCurrentStatus().SpeedAvailable && engine.GetCurrentStatus().IdleDuration > idleBefore);
    Check(true, "The idle clock resumes once readings return");
}
engine.SetSmartMode(false);
await Until(() => !engine.GetCurrentStatus().IsAwake);
controller.FailNextEnable = true;
engine.SetKeepAwakeIndefinitely(true);
await Until(() => engine.GetCurrentStatus().IsAwake);
Check(!controller.FailNextEnable, "Transient power failure is retried while background polling is suspended");
var requests = controller.Calls.Count;
controller.NotifyStateChanged();
await Until(() => controller.Calls.Count > requests);
Check(true, "Blackout state changes wake a sleeping engine immediately");
cancellation.Cancel();
await engine.WaitForStopAsync().WaitAsync(TimeSpan.FromSeconds(2));
Check(controller.Calls.Select(c => c.Thread).Distinct().Count() == 1,
    "Power enable, mode changes, and release use one OS-owning thread");
Console.WriteLine("All engine checks passed.");

var disposableController = new AwakeController();
var disposableEngine = new SmartAwakeEngine([new CountingDetector()], disposableController);
disposableEngine.SetSmartMode(false);
disposableEngine.SetKeepAwakeIndefinitely(true);
disposableEngine.Start(CancellationToken.None);
await Until(() => disposableEngine.GetCurrentStatus().IsAwake);
disposableEngine.Dispose();
Check(disposableController.Calls.Last().Mode is null, "Dispose cancels the worker and releases the hold");

if (args.Contains("--extended"))
{
    using var graceCancellation = new CancellationTokenSource();
    var graceDetector = new CountingDetector();
    using var graceEngine = new SmartAwakeEngine([graceDetector], new AwakeController(),
        new SmartAwakeBehaviorOptions(100, 2, 1, 0));
    graceEngine.SetSmartMode(false);
    graceEngine.Start(graceCancellation.Token);
    Console.WriteLine("Checking that a parked worker does not consume the next session's idle grace period (65 seconds)...");
    await Task.Delay(TimeSpan.FromSeconds(65));
    graceEngine.SetSmartMode(true);
    await Until(() => graceEngine.GetCurrentStatus().IsAwake);
    Check(graceEngine.GetCurrentStatus().IdleDuration < TimeSpan.FromSeconds(3),
        "Time spent parked is excluded from a newly started download session");
    await Task.Delay(2200);
    Check(graceEngine.GetCurrentStatus().IsAwake, "Quiet downloads keep the full idle grace period");
    Console.WriteLine("Checking real idle-grace expiry (up to 63 seconds)...");
    var timeout = Stopwatch.StartNew();
    while (graceEngine.GetCurrentStatus().IsAwake && timeout.Elapsed < TimeSpan.FromSeconds(63))
        await Task.Delay(100);
    Check(!graceEngine.GetCurrentStatus().IsAwake &&
        graceEngine.GetCurrentStatus().IdleDuration >= TimeSpan.FromMinutes(1),
        "Download hold releases only after the complete idle grace period");
    graceCancellation.Cancel();
    await graceEngine.WaitForStopAsync();
}

static void Check(bool success, string message)
{
    if (!success) throw new Exception("FAIL: " + message);
    Console.WriteLine("PASS: " + message);
}

static async Task Until(Func<bool> predicate)
{
    var deadline = Stopwatch.StartNew();
    while (!predicate())
    {
        if (deadline.Elapsed > TimeSpan.FromSeconds(3)) throw new Exception("Timed out waiting for state change");
        await Task.Delay(20);
    }
}

sealed class CountingDetector : IActivityDetector
{
    private int _samples;
    public int Samples => Volatile.Read(ref _samples);
    public double Speed;
    public volatile bool Unavailable;
    public volatile bool Throws;
    public string Name => "Test";
    public double? GetDownloadSpeed()
    {
        Interlocked.Increment(ref _samples);
        if (Throws) throw new InvalidOperationException("Simulated detector failure");
        return Unavailable ? null : Speed;
    }
    public void Dispose() { }
}

namespace SmartAwake
{
    // Test double deliberately never calls Windows power APIs.
    public sealed class AwakeController : IDisposable
    {
        public ConcurrentQueue<(int Thread, DisplayBehaviorMode? Mode)> Calls { get; } = new();
        public event EventHandler? StateChanged;
        public volatile bool FailNextEnable;
        public static void ResetSystemIdleTimer() { }
        public void EnableAwake(DisplayBehaviorMode mode)
        {
            if (FailNextEnable)
            {
                FailNextEnable = false;
                throw new InvalidOperationException("Simulated power request failure");
            }
            Calls.Enqueue((Environment.CurrentManagedThreadId, mode));
        }
        public void DisableAwake() => Calls.Enqueue((Environment.CurrentManagedThreadId, null));
        public void NotifyStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);
        public void Dispose() { }
    }
}
