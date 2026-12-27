namespace SmartAwake;

public enum ScheduledPowerAction
{
    Sleep,
    Hibernate,
    ShutDown
}

public static class ScheduledPowerActionExtensions
{
    public static string ToDisplayText(this ScheduledPowerAction action)
    {
        return action switch
        {
            ScheduledPowerAction.Sleep => "Sleep",
            ScheduledPowerAction.Hibernate => "Hibernate",
            ScheduledPowerAction.ShutDown => "Shut Down",
            _ => action.ToString()
        };
    }
}
