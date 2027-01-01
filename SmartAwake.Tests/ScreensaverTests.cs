using SmartAwake;

internal static class ScreensaverTests
{
    public static void Run()
    {
        static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);
        static ScreensaverDecision At(double idle, double delay = 300, bool blocked = false, bool mayHold = true, double windows = 0) =>
            ScreensaverPolicy.Decide(new ScreensaverSnapshot(S(idle), S(delay), blocked, mayHold, S(windows)));

        Check(At(299) is { Start: false } && At(300) is { Start: true, Hold: true }, "Starts once the PC has been idle for the chosen time");
        Check(At(5000, blocked: true) is { Start: false, Hold: false }, "A video or game keeps it from starting, and the display isn't claimed");
        Check(At(300, mayHold: false) is { Start: true, Hold: false }, "On battery it still shows, without keeping the PC on");

        // Windows turns the display off after 3 minutes, the screensaver is due after 5.
        Check(At(150, windows: 180) is { Hold: false } && At(160, windows: 180) is { Hold: true, Start: false }, "The display is claimed before an earlier Windows timeout");
        Check(At(200, mayHold: false, windows: 180) is { Hold: false }, "Nothing is claimed when it isn't allowed to");
        Check(At(299, windows: 0) is { Hold: false } && At(299, windows: 900) is { Hold: false }, "A never or later Windows timeout needs no early claim");
        Check(At(299, windows: 300) is { Hold: true }, "An equal Windows timeout is beaten too");
        Check(ScreensaverPolicy.HoldFrom(S(300), S(30)) == S(15), "A very short Windows timeout still leaves time to claim the display");

        // Following NextCheck must reach the claim and the start without overshooting.
        double idle = 0, claimedAt = -1;
        var checks = 0;
        while (true)
        {
            var d = At(idle, windows: 180);
            checks++;
            if (d.Hold && claimedAt < 0) claimedAt = idle;
            if (d.Start) break;
            idle += d.NextCheck.TotalSeconds;
        }
        Check(claimedAt is >= 160 and < 180 && idle is >= 300 and < 301 && checks < 20, $"The checks land on time ({checks} checks in 5 minutes)");

        Check(ScreensaverPolicy.IsPreempted(S(300), S(180), false) && !ScreensaverPolicy.IsPreempted(S(300), S(180), true) &&
              !ScreensaverPolicy.IsPreempted(S(120), S(180), false) && !ScreensaverPolicy.IsPreempted(S(300), S(0), false), "The settings hint appears only when Windows would win");

        ScreensaverDismissal New(uint now = 10_000) => new(1000, 500, 500, now);
        Check(!New().ShouldClose(10_200, 700, 700, 10_500), "Input right after Start now doesn't close it");
        var afterGrace = New();
        afterGrace.ShouldClose(10_200, 700, 700, 10_500);
        Check(!afterGrace.ShouldClose(10_200, 700, 700, 11_500), "That input isn't held against it later");
        Check(New().ShouldClose(12_000, 500, 500, 12_000), "A key or click closes it");
        Check(New().ShouldClose(12_000, 540, 500, 12_000), "Moving the mouse closes it");
        Check(!New().ShouldClose(12_000, 503, 500, 12_000), "A desk bump of a few pixels doesn't");
        var mover = New();
        Check(!mover.ShouldClose(1000, 515, 490, 12_000) && !mover.ShouldClose(1000, 530, 480, 13_000), "Mouse mover jumps don't close it");
        Check(mover.ShouldClose(14_000, 530, 480, 14_000), "A key after a jump still does");
        var wrapped = new ScreensaverDismissal(1000, 0, 0, uint.MaxValue - 100);
        Check(!wrapped.ShouldClose(2000, 50, 50, 500) && wrapped.ShouldClose(3000, 90, 90, 2000), "The tick counter wrapping around is harmless");

        Check(ScreensaverStyleExtensions.Suggested(true) == ScreensaverStyle.Black && ScreensaverStyleExtensions.Suggested(false) == ScreensaverStyle.Shapes, "OLED suggests black, other panels suggest motion");

        var root = Path.Combine(Path.GetTempPath(), "SmartAwakeScreensaverTests", Guid.NewGuid().ToString("N"));
        try
        {
            new AppSettingsStore([root]).Save(new SmartAwakeSettings
            {
                ScreensaverEnabled = true, ScreensaverMinutes = 15, ScreensaverKeepsPcOn = false,
                ScreensaverMonitors = [new() { DevicePath = @"\\?\DISPLAY#A", IsOled = true, Style = ScreensaverStyle.Clock }]
            });
            var loaded = new AppSettingsStore([root]).Load();
            Check(loaded is { ScreensaverEnabled: true, ScreensaverMinutes: 15, ScreensaverKeepsPcOn: false } &&
                  loaded.ScreensaverMonitors is [{ DevicePath: @"\\?\DISPLAY#A", IsOled: true, Style: ScreensaverStyle.Clock }], "Screensaver settings load back");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
        var old = System.Text.Json.JsonSerializer.Deserialize<SmartAwakeSettings>("{}")!;
        Check(old is { ScreensaverEnabled: false, ScreensaverMinutes: 5, ScreensaverMonitors.Count: 0 }, "Settings from 3.1 leave it off");

        // Real Windows calls. Another program may hold the display on already, so compare with the start.
        var others = ScreensaverSystem.IsDisplayHeldOn();
        if (others) Console.WriteLine("  NOTE: another program keeps the display on, so the next two checks can't fail on this PC right now.");
        using (var power = new ScreensaverPowerRequest())
        {
            power.Set(true);
            Check(power.IsHeld && ScreensaverSystem.IsDisplayHeldOn(), "The power request reaches Windows");
            power.Set(false);
            Check(!power.IsHeld && ScreensaverSystem.IsDisplayHeldOn() == others, "Letting go reaches Windows");
        }
        var monitors = ScreensaverSystem.GetMonitors();
        foreach (var monitor in monitors) Console.WriteLine($"  {monitor.Name} {monitor.Bounds} {monitor.DevicePath.Length}-char path");
        Check(monitors.Count > 0 && monitors.Select(m => m.DevicePath).Distinct().Count() == monitors.Count, "Every monitor has its own key");
        Console.WriteLine($"  Windows display timeout: {ScreensaverSystem.WindowsDisplayTimeout(true)} plugged in, {ScreensaverSystem.WindowsDisplayTimeout(false)} on battery");

        Console.WriteLine("All screensaver checks passed.");
    }

    private static void Check(bool success, string message)
    {
        Console.WriteLine($"{(success ? "PASS" : "FAIL")}: {message}");
        if (!success) Environment.Exit(1);
    }
}
