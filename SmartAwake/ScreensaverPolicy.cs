namespace SmartAwake;

/// <summary>What the PC looks like at one check of the screensaver timer.</summary>
/// <param name="Idle">Time since the last key press, click or mouse movement, or since another app stopped blocking.</param>
/// <param name="Blocked">A video, game, presentation or the lock screen is in the way.</param>
/// <param name="MayHold">The screensaver is allowed to keep the PC on (option on, plugged in, sleep not asked for).</param>
/// <param name="WindowsDisplayTimeout">When Windows itself turns the display off; zero means never.</param>
public readonly record struct ScreensaverSnapshot(
    TimeSpan Idle, TimeSpan Delay, bool Blocked, bool MayHold, TimeSpan WindowsDisplayTimeout);

public readonly record struct ScreensaverDecision(bool Start, bool Hold, TimeSpan NextCheck);

/// <summary>The screensaver's timing rules, free of Windows calls so they can be tested.</summary>
public static class ScreensaverPolicy
{
    /// <summary>The display is claimed this long before Windows would turn it off.</summary>
    public static readonly TimeSpan HoldMargin = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan MinCheck = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan MaxCheck = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BlockedCheck = TimeSpan.FromSeconds(5);

    /// <summary>
    /// When to start keeping the display on. If Windows turns it off before the
    /// screensaver is due, the claim has to come first or nothing would ever show.
    /// </summary>
    public static TimeSpan HoldFrom(TimeSpan delay, TimeSpan windowsDisplayTimeout)
    {
        if (windowsDisplayTimeout <= TimeSpan.Zero || windowsDisplayTimeout > delay + HoldMargin) return delay;
        var early = windowsDisplayTimeout - HoldMargin;
        return early < windowsDisplayTimeout / 2 ? windowsDisplayTimeout / 2 : early;
    }

    public static ScreensaverDecision Decide(ScreensaverSnapshot s)
    {
        if (s.Blocked) return new(false, false, BlockedCheck);
        if (s.Idle >= s.Delay) return new(true, s.MayHold, MinCheck);

        var holdFrom = HoldFrom(s.Delay, s.WindowsDisplayTimeout);
        var hold = s.MayHold && s.Idle >= holdFrom;
        var next = (s.Idle < holdFrom ? holdFrom : s.Delay) - s.Idle;
        return new(false, hold, next < MinCheck ? MinCheck : next > MaxCheck ? MaxCheck : next);
    }

    /// <summary>Windows would turn the display off before the screensaver is due, and nothing stops it.</summary>
    public static bool IsPreempted(TimeSpan delay, TimeSpan windowsDisplayTimeout, bool mayHold) =>
        !mayHold && windowsDisplayTimeout > TimeSpan.Zero && windowsDisplayTimeout <= delay;
}

/// <summary>
/// Decides when input should close the screensaver. Works from Windows' last-input
/// time, so it doesn't need keyboard focus. Mouse mover jumps don't change that time
/// and so never close it; a desk bump that shifts the cursor a few pixels doesn't either.
/// </summary>
public sealed class ScreensaverDismissal(uint inputTick, int x, int y, uint startedAt)
{
    /// <summary>The click or key that pressed "Start now" must not close it again.</summary>
    public const uint GraceMilliseconds = 1000;
    private const int BumpPixels = 10;

    private uint _inputTick = inputTick;
    private int _x = x;
    private int _y = y;

    public bool ShouldClose(uint inputTick, int x, int y, uint now)
    {
        var inGrace = unchecked(now - startedAt) < GraceMilliseconds;

        if (inGrace || inputTick == _inputTick)
        {
            (_inputTick, _x, _y) = (inputTick, x, y);
            return false;
        }

        _inputTick = inputTick;
        var distance = Math.Max(Math.Abs(x - _x), Math.Abs(y - _y));
        // Input without movement is a key or a button.
        return distance == 0 || distance >= BumpPixels;
    }
}
