namespace SmartAwake;

public enum DisplayBehaviorMode
{
    Default,
    KeepScreenOn,
    TurnScreenOffNoLock
}

public static class DisplayBehaviorModeExtensions
{
    public static string ToDisplayText(this DisplayBehaviorMode mode)
    {
        return mode switch
        {
            DisplayBehaviorMode.Default => "Default (Windows managed)",
            DisplayBehaviorMode.KeepScreenOn => "Keep Screen On",
            DisplayBehaviorMode.TurnScreenOffNoLock => "Turn Screen Off (No Lock)",
            _ => mode.ToString()
        };
    }

    public static string ToDescription(this DisplayBehaviorMode mode)
    {
        return mode switch
        {
            DisplayBehaviorMode.Default => "Uses normal Windows display policy while keeping the system awake.",
            DisplayBehaviorMode.KeepScreenOn => "Prevents display idle-off and lock while awake mode is active.",
            DisplayBehaviorMode.TurnScreenOffNoLock => "Powers the screen off to save energy while the system stays awake and unlocked.",
            _ => string.Empty
        };
    }
}
