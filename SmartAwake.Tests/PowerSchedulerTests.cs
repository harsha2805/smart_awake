using SmartAwake;

/// <summary>
/// Schedule bookkeeping only: every deadline is hours away and is canceled, so no
/// power action ever runs on the test machine.
/// </summary>
internal static class PowerSchedulerTests
{
    public static void Run()
    {
        using var scheduler = new PowerActionScheduler();
        var changes = 0;
        scheduler.ScheduleChanged += (_, _) => Interlocked.Increment(ref changes);

        var runAt = DateTime.Now.AddHours(3);
        scheduler.ScheduleAt(ScheduledPowerAction.Hibernate, runAt);
        Check(scheduler.ScheduledAction == ScheduledPowerAction.Hibernate, "Scheduled action is reported");
        Check(scheduler.ScheduledAtLocal is { } at && Math.Abs((at - runAt).TotalMilliseconds) < 1, "Deadline round-trips in local time");
        Check(scheduler.ScheduledAtLocal?.Kind == DateTimeKind.Local, "Deadline is exposed as local time");

        scheduler.Rearm();
        Check(scheduler.ScheduledAction == ScheduledPowerAction.Hibernate &&
              scheduler.ScheduledAtLocal is { } rearmed && Math.Abs((rearmed - runAt).TotalMilliseconds) < 1,
            "Re-arming keeps the same action and deadline");

        var utcRunAt = DateTime.UtcNow.AddHours(5);
        scheduler.ScheduleAt(ScheduledPowerAction.Sleep, utcRunAt);
        Check(scheduler.ScheduledAtLocal is { } local && Math.Abs((local.ToUniversalTime() - utcRunAt).TotalMilliseconds) < 1,
            "A UTC deadline is honored, not reinterpreted as local");

        try
        {
            scheduler.ScheduleAt(ScheduledPowerAction.ShutDown, DateTime.Now.AddMinutes(-1));
            Check(false, "A deadline in the past is rejected");
        }
        catch (ArgumentException)
        {
            Check(scheduler.ScheduledAction == ScheduledPowerAction.Sleep, "A deadline in the past is rejected and keeps the current schedule");
        }

        var before = changes;
        scheduler.Cancel();
        Check(scheduler.ScheduledAction is null && scheduler.ScheduledAtLocal is null, "Cancel clears the schedule");
        Check(changes > before, "Cancel raises ScheduleChanged");

        scheduler.Rearm();
        Check(scheduler.ScheduledAction is null, "Re-arming with nothing scheduled does nothing");

        Thread.Sleep(200);
        Check(scheduler.ScheduledAction is null, "Canceled waits don't restore the schedule");

        // Real-time mode: the tick deadline is authoritative. Without a clock change,
        // both bases agree, so switching and re-arming must not move the deadline.
        var realRunAt = DateTime.Now.AddHours(2);
        scheduler.ScheduleAt(ScheduledPowerAction.Sleep, realRunAt);
        scheduler.FollowSystemClock = false;
        Check(!scheduler.FollowSystemClock && scheduler.ScheduledAction == ScheduledPowerAction.Sleep,
            "Switching to real time keeps the countdown running");
        scheduler.Rearm();
        Check(scheduler.ScheduledAtLocal is { } real && Math.Abs((real - realRunAt).TotalSeconds) < 1,
            "Re-arming in real-time mode keeps the deadline (within tick resolution)");
        scheduler.FollowSystemClock = true;
        Check(scheduler.ScheduledAtLocal is { } back && Math.Abs((back - realRunAt).TotalSeconds) < 1,
            "Switching back to the Windows clock keeps the deadline");
        scheduler.Cancel();

        Console.WriteLine("All power scheduler checks passed.");
    }

    private static void Check(bool success, string message)
    {
        Console.WriteLine($"{(success ? "PASS" : "FAIL")}: {message}");
        if (!success) Environment.Exit(1);
    }
}
