using System.Runtime.InteropServices;

namespace SmartAwake;

/// <summary>
/// Detects whether this PC can truly power the display off without Windows
/// locking the session.
///
/// On Modern Standby (S0 / AoAc) machines, turning the display off via
/// SC_MONITORPOWER *enters* standby, and Windows then requires sign-in on wake
/// unless that policy is disabled. On classic S3 machines a display-off is not
/// a sleep transition, so no lock occurs.
/// </summary>
public static class ScreenOffCapability
{
    private const int SystemPowerCapabilitiesLevel = 4;
    private const int SystemPowerCapabilitiesSize = 76;
    private const int AoAcFieldOffset = 20;

    private static readonly Guid NoSubgroupGuid = new("fea3413e-7e05-4911-9a71-700331f1c294");
    private static readonly Guid ConsoleLockGuid = new("0e796bdb-100d-47d6-a2d5-f7d2daa51f51");

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern uint CallNtPowerInformation(
        int informationLevel, IntPtr inputBuffer, uint inputBufferSize, IntPtr outputBuffer, uint outputBufferSize);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(
        IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid settingGuid, out uint valueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(
        IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid settingGuid, out uint valueIndex);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    static ScreenOffCapability()
    {
        try
        {
            var isModernStandby = IsModernStandby();

            if (!isModernStandby)
            {
                // Classic S3/desktop: display-off is not a sleep transition.
                CanPowerOffWithoutLock = true;
                UnsupportedReason = string.Empty;
            }
            else if (!IsSignInRequiredOnWake())
            {
                // Modern Standby, but sign-in on wake is disabled.
                CanPowerOffWithoutLock = true;
                UnsupportedReason = string.Empty;
            }
            else
            {
                CanPowerOffWithoutLock = false;
                UnsupportedReason =
                    "This PC uses Modern Standby, and Windows is set to require sign-in when the display wakes.";
            }
        }
        catch (Exception ex)
        {
            // If detection fails, prefer the blackout fallback — it can never lock.
            CanPowerOffWithoutLock = false;
            UnsupportedReason = "Screen power-off support could not be determined on this PC.";
            Console.WriteLine($"[ScreenOffCapability] Detection failed: {ex.Message}");
        }

        Console.WriteLine(CanPowerOffWithoutLock
            ? "[ScreenOffCapability] True screen power-off is supported."
            : $"[ScreenOffCapability] Using blackout fallback: {UnsupportedReason}");
    }

    /// <summary>True when SC_MONITORPOWER can be used without triggering the lock screen.</summary>
    public static bool CanPowerOffWithoutLock { get; }

    /// <summary>Human-readable reason when <see cref="CanPowerOffWithoutLock"/> is false.</summary>
    public static string UnsupportedReason { get; }

    private static bool IsModernStandby()
    {
        var buffer = Marshal.AllocHGlobal(SystemPowerCapabilitiesSize);

        try
        {
            var status = CallNtPowerInformation(
                SystemPowerCapabilitiesLevel, IntPtr.Zero, 0, buffer, SystemPowerCapabilitiesSize);

            if (status != 0)
            {
                throw new InvalidOperationException($"CallNtPowerInformation failed (NTSTATUS=0x{status:X8}).");
            }

            // SYSTEM_POWER_CAPABILITIES.AoAc (Always On / Always Connected).
            return Marshal.ReadByte(buffer, AoAcFieldOffset) != 0;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static bool IsSignInRequiredOnWake()
    {
        var status = PowerGetActiveScheme(IntPtr.Zero, out var schemePtr);

        if (status != 0 || schemePtr == IntPtr.Zero)
        {
            throw new InvalidOperationException($"PowerGetActiveScheme failed (Win32={status}).");
        }

        try
        {
            var scheme = Marshal.PtrToStructure<Guid>(schemePtr);
            var subGroup = NoSubgroupGuid;
            var setting = ConsoleLockGuid;

            // "Require a password when the computer wakes" — treat a read failure
            // or a value of 1 on either power source as "sign-in required".
            var acRequired = PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref subGroup, ref setting, out var ac) != 0 || ac != 0;
            var dcRequired = PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref subGroup, ref setting, out var dc) != 0 || dc != 0;

            return acRequired || dcRequired;
        }
        finally
        {
            _ = LocalFree(schemePtr);
        }
    }
}
