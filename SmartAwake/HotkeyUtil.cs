using System.Text;
using System.Windows.Input;

namespace SmartAwake;

/// <summary>
/// Helpers for the global stop-mouse hotkey: Win32 modifier flags, a
/// human-readable formatter, and conversion from a captured WPF key press.
/// </summary>
public static class HotkeyUtil
{
    // Win32 RegisterHotKey modifier flags.
    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModShift = 0x0004;
    public const uint ModWin = 0x0008;

    // Default: Ctrl + Alt + M.
    public const uint DefaultModifiers = ModControl | ModAlt;
    public const uint DefaultVirtualKey = 0x4D; // 'M'

    /// <summary>Formats a hotkey for display, e.g. "Ctrl + Alt + M".</summary>
    public static string Format(uint modifiers, uint virtualKey)
    {
        var parts = new StringBuilder();

        if ((modifiers & ModControl) != 0) parts.Append("Ctrl + ");
        if ((modifiers & ModAlt) != 0) parts.Append("Alt + ");
        if ((modifiers & ModShift) != 0) parts.Append("Shift + ");
        if ((modifiers & ModWin) != 0) parts.Append("Win + ");

        parts.Append(KeyName(virtualKey));
        return parts.ToString();
    }

    /// <summary>
    /// Converts a captured WPF key press into Win32 hotkey values. Returns
    /// false when the press is modifier-only or otherwise not a usable key.
    /// </summary>
    public static bool TryFromKeyPress(ModifierKeys modifierKeys, Key key, out uint modifiers, out uint virtualKey)
    {
        modifiers = 0;
        virtualKey = 0;

        // AltGr and the Alt keys arrive as System keys; use the real key then.
        if (key == Key.System)
        {
            key = KeyInterop.KeyFromVirtualKey(KeyInterop.VirtualKeyFromKey(Key.System));
        }

        // Ignore presses that are only a modifier — wait for a real key.
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin
            or Key.System or Key.None)
        {
            return false;
        }

        if ((modifierKeys & ModifierKeys.Control) != 0) modifiers |= ModControl;
        if ((modifierKeys & ModifierKeys.Alt) != 0) modifiers |= ModAlt;
        if ((modifierKeys & ModifierKeys.Shift) != 0) modifiers |= ModShift;
        if ((modifierKeys & ModifierKeys.Windows) != 0) modifiers |= ModWin;

        // A global hotkey needs at least one modifier, otherwise it would
        // swallow a plain key everywhere in Windows.
        if (modifiers == 0)
        {
            return false;
        }

        var vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk <= 0)
        {
            return false;
        }

        virtualKey = (uint)vk;
        return true;
    }

    private static string KeyName(uint virtualKey)
    {
        var key = KeyInterop.KeyFromVirtualKey((int)virtualKey);
        return key switch
        {
            >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(),
            >= Key.NumPad0 and <= Key.NumPad9 => "NumPad" + (int)(key - Key.NumPad0),
            Key.None => "?",
            _ => key.ToString()
        };
    }
}
