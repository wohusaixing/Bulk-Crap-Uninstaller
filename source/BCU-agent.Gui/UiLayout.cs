/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Drawing;
using System.Runtime.InteropServices;

namespace BCU_agent.Gui;

/// <summary>
/// Shared visual measurements for the normal-privilege workbench. Kept as pure data so tests can
/// assert the minimum window/pane sizes and splitter math without showing a window.
/// </summary>
public static class UiLayout
{
    public const int MinimumWindowWidth = 1080;
    public const int MinimumWindowHeight = 660;
    public const int InitialWindowWidth = 1420;
    public const int InitialWindowHeight = 900;

    public const int PagePadding = 12;
    public const int SectionGap = 10;
    public const int ContentGap = 8;
    public const int SplitterWidth = 8;
    public const int LeftPaneMinWidth = 340;
    public const int RightPaneMinWidth = 320;
    public const double LeftPanePreferredShare = 0.65;
    public const int ButtonMinHeight = 32;
    public const int ButtonMinWidth = 88;
    public const int ButtonHorizontalPadding = 10;
    public const int ButtonVerticalPadding = 3;
    public const int SearchPreferredWidth = 300;
    public const int GitHubAssetPreferredWidth = 380;
    public const int WingetSourcePreferredWidth = 240;
    public const int WingetVersionPreferredWidth = 220;
    public const int InstallerSourcePreferredWidth = 220;

    private static readonly Lazy<float> DpiScaleLazy = new(ReadDpiScale);

    /// <summary>
    /// Effective physical-pixel scale for this display (1.0 at 96 DPI, 2.0 at 192 DPI). The
    /// workbench uses this for explicit window/minimum sizes, fixed input widths, gaps and padding
    /// because AutoSize buttons and labels grow with the high-DPI font independently of Form.Size.
    /// </summary>
    public static float DisplayScale => DpiScaleLazy.Value;

    public static Size MinimumWindowSize => ScaledSize(MinimumWindowWidth, MinimumWindowHeight);
    public static Size InitialWindowSize => ScaledSize(InitialWindowWidth, InitialWindowHeight);
    public static Padding PagePaddingValue => ScaledPadding(PagePadding, PagePadding, PagePadding, PagePadding);
    public static Padding ButtonMargin => ScaledPadding(0, 0, ContentGap, 0);
    public static Padding SectionMargin => ScaledPadding(0, 0, 0, SectionGap);

    public static readonly Color PageBackColor = Color.FromArgb(247, 249, 252);
    public static readonly Color TextColor = Color.FromArgb(31, 41, 55);
    public static readonly Color MutedTextColor = Color.FromArgb(75, 85, 99);
    public static readonly Color PanelBackColor = Color.White;
    public static readonly Color ReadyTextColor = Color.FromArgb(22, 101, 52);
    public static readonly Color NotReadyTextColor = Color.FromArgb(146, 64, 14);

    public static int Scale(int logical, float? scale = null) =>
        (int)Math.Round(logical * (scale ?? DisplayScale), MidpointRounding.AwayFromZero);

    public static Size ScaledSize(int width, int height, float? scale = null)
    {
        var factor = scale ?? DisplayScale;
        return new Size(
            (int)Math.Round(width * factor, MidpointRounding.AwayFromZero),
            (int)Math.Round(height * factor, MidpointRounding.AwayFromZero));
    }

    public static Padding ScaledPadding(int left, int top, int right, int bottom, float? scale = null)
    {
        var factor = scale ?? DisplayScale;
        int P(int value) => (int)Math.Round(value * factor, MidpointRounding.AwayFromZero);
        return new Padding(P(left), P(top), P(right), P(bottom));
    }

    private static float ReadDpiScale()
    {
        try
        {
            using var graphics = Graphics.FromHwnd(IntPtr.Zero);
            return Math.Clamp(graphics.DpiX / 96f, 1f, 3f);
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException)
        {
            return 1f;
        }
    }

    /// <summary>
    /// Returns a balanced vertical splitter position that always respects both pane minimums when
    /// the control is wide enough. Narrow transient sizes yield the left minimum without throwing.
    /// </summary>
    public static int ComputeSplitterDistance(int splitWidth, int leftMinimum = LeftPaneMinWidth, int rightMinimum = RightPaneMinWidth, int splitterWidth = SplitterWidth)
    {
        var available = splitWidth - splitterWidth;
        if (available <= leftMinimum + rightMinimum)
            return leftMinimum;
        var preferred = (int)Math.Round(available * LeftPanePreferredShare, MidpointRounding.AwayFromZero);
        return Math.Clamp(preferred, leftMinimum, available - rightMinimum);
    }

    /// <summary>
    /// Allocates the installed-software list width so the full name gets the most room, while the
    /// version, publisher and uninstall-kind columns still fit common values. Returns
    /// [name, version, publisher, kind]; the widths sum to the drawable client width.
    /// </summary>
    public static int[] ComputeAppColumnWidths(int listClientWidth, int verticalScrollbarWidth, float? scale = null)
    {
        var minimum = Scale(300, scale);
        var available = Math.Max(minimum, listClientWidth - verticalScrollbarWidth - Scale(6, scale));
        var name = (int)Math.Round(available * 0.36, MidpointRounding.AwayFromZero);
        var version = (int)Math.Round(available * 0.24, MidpointRounding.AwayFromZero);
        var publisher = (int)Math.Round(available * 0.25, MidpointRounding.AwayFromZero);
        var kind = available - name - version - publisher;
        return new[] { name, version, publisher, kind };
    }
}
