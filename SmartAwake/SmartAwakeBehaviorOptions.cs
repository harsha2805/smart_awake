namespace SmartAwake;

public sealed record SmartAwakeBehaviorOptions(
    double DownloadThresholdKbps,
    int PollIntervalSeconds,
    int IdleTimeoutMinutes,
    int DisableCooldownSeconds)
{
    public static SmartAwakeBehaviorOptions Default { get; } = new(
        DownloadThresholdKbps: 100,
        PollIntervalSeconds: 5,
        IdleTimeoutMinutes: 3,
        DisableCooldownSeconds: 20);

    public double DownloadThresholdBytesPerSecond => DownloadThresholdKbps * 1024d;

    public static SmartAwakeBehaviorOptions Sanitize(SmartAwakeBehaviorOptions? value)
    {
        var source = value ?? Default;

        var threshold = double.IsNaN(source.DownloadThresholdKbps) || source.DownloadThresholdKbps <= 0
            ? Default.DownloadThresholdKbps
            : Math.Clamp(source.DownloadThresholdKbps, 1, 50000);

        var poll = Math.Clamp(source.PollIntervalSeconds, 2, 60);
        var idle = Math.Clamp(source.IdleTimeoutMinutes, 1, 1440);
        var cooldown = Math.Clamp(source.DisableCooldownSeconds, 0, 300);

        return new SmartAwakeBehaviorOptions(threshold, poll, idle, cooldown);
    }
}
