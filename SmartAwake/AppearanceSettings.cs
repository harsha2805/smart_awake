namespace SmartAwake;

public enum AppThemeMode { System, Light, Dark }
public enum AccentChoice { Terracotta, Sage, Plum }

/// <summary>Semantic colors shared by the window, popups, and dialogs.</summary>
public static class AppearancePalette
{
    public static IReadOnlyDictionary<string, string> Create(bool dark, AccentChoice accent)
    {
        var primary = accent switch
        {
            AccentChoice.Sage => dark ? "#A8C594" : "#446831",
            AccentChoice.Plum => dark ? "#CAB1DB" : "#75518F",
            _ => dark ? "#E9A27B" : "#A84726"
        };
        var hover = accent switch
        {
            AccentChoice.Sage => dark ? "#BCD6AA" : "#365426",
            AccentChoice.Plum => dark ? "#DBC8E8" : "#604075",
            _ => dark ? "#F3B998" : "#8C381C"
        };
        return new Dictionary<string, string>
        {
            ["Window"] = dark ? "#1B1B19" : "#F3F0EA",
            ["Card"] = dark ? "#242422" : "#FFFDFA",
            ["CardBorder"] = dark ? "#3C3B37" : "#DDD5C9",
            ["CardBorderStrong"] = dark ? "#65615A" : "#9C9284",
            ["SubtleFill"] = dark ? "#2D2D29" : "#EAE5DC",
            ["Hover"] = dark ? "#383831" : "#DED7CB",
            ["Primary"] = primary,
            ["PrimaryDark"] = hover,
            ["PrimarySoft"] = dark ? "#26" + primary[1..] : "#15" + primary[1..],
            ["OnAccent"] = dark ? "#211D18" : "#FFFFFF",
            ["TextPrimary"] = dark ? "#F0EDE7" : "#29251F",
            ["TextSecondary"] = dark ? "#C0BCB5" : "#635C53",
            ["TextMuted"] = dark ? "#AAA69F" : "#6B6257",
            ["Success"] = dark ? "#82C99C" : "#287044",
            ["SuccessSoft"] = dark ? "#253B2D" : "#E2F0E5",
            ["Warning"] = dark ? "#EDC46A" : "#855508",
            ["WarningSoft"] = dark ? "#3D3422" : "#F5EACB",
            ["Danger"] = dark ? "#ED9D96" : "#AD352F",
            ["DangerSoft"] = dark ? "#48302D" : "#F5DEDA",
            ["Overlay"] = dark ? "#242422" : "#FFFDFA",
            ["Scrim"] = dark ? "#B20E0E0C" : "#6629251F"
        };
    }

    /// <summary>
    /// Windows high-contrast palette: every key maps onto the user's system colors
    /// (#RRGGBB), so text, borders, and the accent follow their chosen contrast theme.
    /// Status and tint colors collapse to plain text on window, as high-contrast themes intend.
    /// </summary>
    public static IReadOnlyDictionary<string, string> CreateHighContrast(string window, string windowText, string highlight, string highlightText)
    {
        return new Dictionary<string, string>
        {
            ["Window"] = window,
            ["Card"] = window,
            ["CardBorder"] = windowText,
            ["CardBorderStrong"] = windowText,
            ["SubtleFill"] = window,
            ["Hover"] = window,
            ["Primary"] = highlight,
            ["PrimaryDark"] = highlight,
            ["PrimarySoft"] = window,
            ["OnAccent"] = highlightText,
            ["TextPrimary"] = windowText,
            ["TextSecondary"] = windowText,
            ["TextMuted"] = windowText,
            ["Success"] = windowText,
            ["SuccessSoft"] = window,
            ["Warning"] = windowText,
            ["WarningSoft"] = window,
            ["Danger"] = windowText,
            ["DangerSoft"] = window,
            ["Overlay"] = window,
            ["Scrim"] = "#B2" + window[1..]
        };
    }
}
