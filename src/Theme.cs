namespace OakBB;

/// <summary>Accent color scheme — tints the highlights only.</summary>
public sealed record AccentTheme(string Name, Color Accent, Color AccentDark, Color AccentText);

/// <summary>Surface scheme — the browser chrome, modeled on Firefox's Proton themes.</summary>
public sealed record SurfaceTheme(
    string Name, Color Bg, Color Bg2, Color Panel, Color TabActive, Color TabIdle,
    Color TextBright, Color TextDim, Color Danger,
    Color Hover, Color Field, Color FieldBorder, Color Link);

public static class Theme
{
    // ---- Surfaces (the canvas) --------------------------------------------
    // "White" = Firefox Proton light (LibreWolf's default look).
    public static readonly SurfaceTheme Dark = new("Black",
        Color.FromArgb(43, 42, 51),      // Bg   — chrome / toolbar (#2B2A33)
        Color.FromArgb(28, 27, 34),      // Bg2  — page background (#1C1B22)
        Color.FromArgb(66, 65, 77),      // Panel — fields & menus (#42414D)
        Color.FromArgb(66, 65, 77),      // TabActive
        Color.FromArgb(54, 53, 63),      // TabIdle (hover on inactive tabs)
        Color.FromArgb(251, 251, 254),   // TextBright (#FBFBFE)
        Color.FromArgb(185, 185, 195),   // TextDim (#B9B9C3)
        Color.FromArgb(196, 43, 28),     // Danger — close-button hover (#C42B1C)
        Color.FromArgb(91, 91, 102),     // Hover — icon hover pill
        Color.FromArgb(66, 65, 77),      // Field — omnibox pill
        Color.FromArgb(101, 98, 109),    // FieldBorder
        Color.FromArgb(0, 221, 255));    // Link (#00DDFF)

    public static readonly SurfaceTheme Light = new("White",
        Color.FromArgb(240, 240, 244),   // Bg   — chrome / toolbar (#F0F0F4)
        Color.FromArgb(255, 255, 255),   // Bg2  — page background
        Color.FromArgb(255, 255, 255),   // Panel — fields & menus
        Color.FromArgb(255, 255, 255),   // TabActive — white floating tab
        Color.FromArgb(227, 227, 232),   // TabIdle (hover on inactive tabs)
        Color.FromArgb(21, 20, 26),      // TextBright (#15141A)
        Color.FromArgb(91, 91, 102),     // TextDim (#5B5B66)
        Color.FromArgb(196, 43, 28),     // Danger — close-button hover (#C42B1C)
        Color.FromArgb(224, 224, 230),   // Hover — icon hover pill (#E0E0E6)
        Color.White,                     // Field — omnibox pill (white on the gray toolbar)
        Color.FromArgb(191, 191, 201),   // FieldBorder (#BFBFC9)
        Color.FromArgb(0, 96, 223));     // Link — Firefox blue (#0060DF)

    public static readonly SurfaceTheme[] Surfaces = { Light, Dark };

    public static SurfaceTheme Surface { get; private set; } = Light;

    // Dynamic surface colors — read at paint time so switches apply live.
    public static Color Bg => Surface.Bg;
    public static Color Bg2 => Surface.Bg2;
    public static Color Panel => Surface.Panel;
    public static Color TabActive => Surface.TabActive;
    public static Color TabIdle => Surface.TabIdle;
    public static Color TextBright => Surface.TextBright;
    public static Color TextDim => Surface.TextDim;
    public static Color Danger => Surface.Danger;
    public static Color Hover => Surface.Hover;
    public static Color Field => Surface.Field;
    public static Color FieldBorder => Surface.FieldBorder;
    public static Color Link => Surface.Link;

    public static SurfaceTheme? FindSurface(string? name)
    {
        foreach (var s in Surfaces)
            if (s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return s;
        return null;
    }

    /// <summary>Sets the startup surface (no event, no save) before any UI exists.</summary>
    public static void SetSurfaceInitial(string? name) => Surface = FindSurface(name) ?? Light;

    public static void ApplyBackground(string? name)
    {
        Surface = FindSurface(name) ?? Light;
        AppSettings.State.Background = Surface.Name;
        AppSettings.Save();
        try { Changed?.Invoke(); } catch { /* listeners must never break theming */ }
    }

    // ---- Accents -----------------------------------------------------------
    public static readonly AccentTheme OakGreen = new("Oak Green",
        Color.FromArgb(122, 168, 74), Color.FromArgb(93, 138, 54), Color.FromArgb(14, 19, 10));
    public static readonly AccentTheme Yellow = new("Yellow",
        Color.FromArgb(230, 194, 41), Color.FromArgb(184, 154, 28), Color.FromArgb(21, 19, 10));
    public static readonly AccentTheme Red = new("Red",
        Color.FromArgb(224, 85, 69), Color.FromArgb(176, 58, 46), Color.FromArgb(26, 10, 10));
    public static readonly AccentTheme Purple = new("Purple",
        Color.FromArgb(160, 107, 224), Color.FromArgb(126, 79, 184), Color.FromArgb(20, 9, 31));
    public static readonly AccentTheme Black = new("Black",
        Color.FromArgb(142, 150, 137), Color.FromArgb(107, 114, 102), Color.FromArgb(14, 19, 10));
    public static readonly AccentTheme White = new("White",
        Color.FromArgb(234, 240, 226), Color.FromArgb(194, 204, 184), Color.FromArgb(16, 20, 13));

    public static readonly AccentTheme[] All = { OakGreen, Yellow, Red, Purple, Black, White };

    public static AccentTheme Current { get; private set; } = OakGreen;

    /// <summary>Raised whenever the accent or surface changes — listeners repaint from Theme.*.</summary>
    public static event Action? Changed;

    /// <summary>Dynamic accent — read at paint time so theme changes apply live.</summary>
    public static Color Accent => Current.Accent;

    /// <summary>Dark accent variant — read at paint time so theme changes apply live.</summary>
    public static Color AccentDark => Current.AccentDark;

    public static AccentTheme? Find(string? name)
    {
        foreach (var t in All)
            if (t.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return t;
        return null;
    }

    /// <summary>Sets the startup accent (no event, no save) before any UI exists.</summary>
    public static void SetInitial(string? name) => Current = Find(name) ?? OakGreen;

    /// <summary>User-initiated change: persist, then notify listeners.</summary>
    public static void Apply(string? name)
    {
        Current = Find(name) ?? OakGreen;
        AppSettings.State.Theme = Current.Name;
        AppSettings.Save();
        try { Changed?.Invoke(); } catch { /* listeners must never break theming */ }
    }
}
