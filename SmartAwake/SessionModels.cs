namespace SmartAwake;

/// <summary>
/// Which of the three mutually exclusive main-window radio modes is active.
/// </summary>
public enum MainMode
{
    StayAwakeUntilCondition,
    StayAwakeIndefinitely,
    PowerTimer
}

/// <summary>
/// What the "stay awake until…" session is waiting for.
/// </summary>
public enum StayAwakeCondition
{
    DownloadsFinish,
    SpecificTaskFinishes
}

public static class StayAwakeConditionExtensions
{
    public static string ToDisplayText(this StayAwakeCondition condition)
    {
        return condition switch
        {
            StayAwakeCondition.DownloadsFinish => "Downloads finish",
            StayAwakeCondition.SpecificTaskFinishes => "A specific task finishes",
            _ => condition.ToString()
        };
    }
}

/// <summary>
/// What happens once the awaited condition completes.
/// </summary>
public enum SessionEndAction
{
    AllowSleep,
    Sleep,
    Hibernate,
    ShutDown
}

public static class SessionEndActionExtensions
{
    public static string ToDisplayText(this SessionEndAction action)
    {
        return action switch
        {
            SessionEndAction.AllowSleep => "Just allow sleep (default)",
            SessionEndAction.Sleep => "Sleep",
            SessionEndAction.Hibernate => "Hibernate",
            SessionEndAction.ShutDown => "Shut down",
            _ => action.ToString()
        };
    }

    /// <summary>
    /// Maps to the power action executed on completion; null means release
    /// the awake lock and let Windows' own power policy take over.
    /// </summary>
    public static ScheduledPowerAction? ToScheduledAction(this SessionEndAction action)
    {
        return action switch
        {
            SessionEndAction.Sleep => ScheduledPowerAction.Sleep,
            SessionEndAction.Hibernate => ScheduledPowerAction.Hibernate,
            SessionEndAction.ShutDown => ScheduledPowerAction.ShutDown,
            _ => null
        };
    }
}
