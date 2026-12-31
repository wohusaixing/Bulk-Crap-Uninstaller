/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace BulkCrapUninstaller.SafeOperations;

/// <summary>
/// Explicit physical-pixel scaling and font metrics for the original-BCU safe-operation dialogs.
/// The upstream form designer normally supplies AutoScaleDimensions; these programmatic dialogs
/// set AutoScaleMode.None and scale every fixed measurement from logical 96-DPI units so their
/// minimum/initial sizes and text areas are predictable on 200% DPI displays.
/// </summary>
public static class OriginalDialogLayout
{
    private static readonly Lazy<float> CachedScale = new(ReadDisplayScale);
    private static readonly object RichTextMetricLock = new();
    private static readonly Dictionary<string, int> RichTextAdvanceCache = new(StringComparer.Ordinal);

    public static float DisplayScale => CachedScale.Value;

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

    /// <summary>Measured physical line height for the dialog font at the current device DPI.</summary>
    public static int LineHeight(Font font)
    {
        ArgumentNullException.ThrowIfNull(font);
        var measured = TextRenderer.MeasureText("国Ag", font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
        var height = Math.Max(measured.Height, (int)Math.Ceiling(font.GetHeight()));
        return Math.Max(1, height);
    }

    /// <summary>Approximate wrapped text height at a specific physical width, for size assertions and tuning.</summary>
    public static int WrappedTextHeight(string? text, Font font, int width)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var measured = TextRenderer.MeasureText(text, font, new Size(Math.Max(1, width), int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
        return measured.Height;
    }

    /// <summary>Physical height for a read-only box that should show at least the requested number of complete lines.</summary>
    public static int BoxHeightForLines(Font font, int lines, float? scale = null) =>
        LineHeight(font) * Math.Max(1, lines) + Scale(12, scale);

    /// <summary>
    /// Actual vertical advance between wrapped lines in a RichTextBox using this font. RichEdit's
    /// line spacing is larger than TextRenderer's glyph height (about 42 physical pixels for the
    /// 9.5pt font at 200% DPI), so clipping checks must use this value rather than GetHeight().
    /// </summary>
    public static int RichTextLineAdvance(Font font)
    {
        ArgumentNullException.ThrowIfNull(font);
        var key = font.Name + "|" + font.SizeInPoints.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "|" + font.Style;
        lock (RichTextMetricLock)
        {
            if (RichTextAdvanceCache.TryGetValue(key, out var cached)) return cached;
        }
        var measured = 0;
        try
        {
            using var probe = new RichTextBox
            {
                Font = font,
                WordWrap = false,
                ReadOnly = true,
                DetectUrls = false,
                BorderStyle = BorderStyle.None,
                ScrollBars = RichTextBoxScrollBars.None,
                Width = 360,
                Height = 180
            };
            probe.CreateControl();
            probe.Text = "Ag\r\nAg\r\nAg";
            var second = probe.Text.IndexOf('A', 1);
            if (second > 0)
            {
                var firstTop = probe.GetPositionFromCharIndex(0).Y;
                var secondTop = probe.GetPositionFromCharIndex(second).Y;
                if (secondTop > firstTop) measured = secondTop - firstTop;
            }
            probe.Dispose();
        }
        catch (Exception)
        {
            measured = 0;
        }
        if (measured <= 0) measured = (int)Math.Ceiling(font.GetHeight() * 1.32f);
        lock (RichTextMetricLock) RichTextAdvanceCache[key] = measured;
        return measured;
    }

    /// <summary>
    /// Returns a control height that shows only complete RichTextBox lines and hides the partially
    /// visible next line. If the current height already ends cleanly after a complete line, it is
    /// returned unchanged. The 4px border allowance matches FixedSingle RichTextBox client insets.
    /// </summary>
    public static int SnapRichTextBoxHeightToWholeLines(int currentControlHeight, Font font)
    {
        const int borderOverhead = 4;
        var advance = RichTextLineAdvance(font);
        var glyphHeight = LineHeight(font);
        var clientHeight = Math.Max(advance, currentControlHeight - borderOverhead);
        var fullLines = Math.Max(1, (clientHeight - 1 - glyphHeight) / advance + 1);
        var nextLineTop = 1 + fullLines * advance;
        var targetClient = nextLineTop < clientHeight ? nextLineTop : clientHeight;
        return targetClient + borderOverhead;
    }

    /// <summary>Performs layout on a container and every nested container, including TabPages.</summary>
    public static void PerformLayoutRecursive(Control root)
    {
        root.PerformLayout();
        if (root is TabControl tabs)
        {
            foreach (TabPage page in tabs.TabPages)
            {
                page.PerformLayout();
                PerformLayoutRecursive(page);
            }
            return;
        }
        foreach (Control child in root.Controls)
        {
            child.PerformLayout();
            PerformLayoutRecursive(child);
        }
    }

    private static float ReadDisplayScale()
    {
        try
        {
            using var graphics = Graphics.FromHwnd(IntPtr.Zero);
            return Math.Clamp(graphics.DpiX / 96f, 1f, 3f);
        }
        catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.ExternalException)
        {
            return 1f;
        }
    }
}
