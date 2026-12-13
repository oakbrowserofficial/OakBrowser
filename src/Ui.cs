namespace OakBB;

/// <summary>
/// DPI-aware sizing helper. All fixed chrome sizes are authored at 96 DPI
/// (logical pixels) and scaled to the monitor the window opens on, so fonts
/// and controls never clip on 125%/150% displays.
/// </summary>
public static class Ui
{
    public static float Factor { get; private set; } = 1f;

    /// <summary>Call once when the main window is created.</summary>
    public static void Init(int dpi) => Factor = dpi / 96f;

    public static int S(int v) => (int)Math.Round(v * Factor);
    public static float Sf(float v) => v * Factor;
}
