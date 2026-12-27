namespace SmartAwake;

/// <summary>
/// Plugin-style contract for activity detectors.
/// Each detector reports current download speed in bytes/sec.
/// </summary>
public interface IActivityDetector : IDisposable
{
    string Name { get; }

    /// <summary>
    /// Bytes/sec, or null when it can't be measured right now. Null is not zero:
    /// a failed reading must never look like a finished download.
    /// </summary>
    double? GetDownloadSpeed();
}
