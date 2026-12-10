using Microsoft.UI;
using Microsoft.UI.Xaml.Media;

namespace QuantumUpdater;

/// <summary>
/// DeskVerve Full Warm Cream design tokens (design/mockups/cream/02-updates.html).
/// </summary>
public static class Theme
{
    // Core Warm Cream surfaces
    public static SolidColorBrush Canvas { get; } = Brush(0xF4, 0xEF, 0xE4);
    public static SolidColorBrush Sidebar { get; } = Brush(0xEB, 0xE3, 0xD4);
    public static SolidColorBrush Card { get; } = Brush(0xFF, 0xFB, 0xF3);
    public static SolidColorBrush Stroke { get; } = Brush(0xDD, 0xD0, 0xBA);
    public static SolidColorBrush StrokeStrong { get; } = Brush(0xCD, 0xBC, 0xA0);

    // Warm Burnt Orange & Espresso Ink accents
    public static SolidColorBrush Accent { get; } = Brush(0xE0, 0x6A, 0x1A);
    public static SolidColorBrush AccentHover { get; } = Brush(0xC9, 0x5B, 0x12);
    public static SolidColorBrush AccentPressed { get; } = Brush(0xB0, 0x4E, 0x0D);
    public static SolidColorBrush AccentText { get; } = Brush(0x9A, 0x40, 0x10);
    public static SolidColorBrush OnAccent { get; } = Brush(0xFF, 0xFB, 0xF3);

    // High-contrast Primary Ink CTA (--prim-bg / --prim-fg from Cream theme)
    public static SolidColorBrush PrimaryBg { get; } = Brush(0x1C, 0x18, 0x14);
    public static SolidColorBrush PrimaryFg { get; } = Brush(0xF4, 0xEF, 0xE4);

    // Typography inks
    public static SolidColorBrush Text { get; } = Brush(0x1C, 0x18, 0x14);
    public static SolidColorBrush Muted { get; } = Brush(0x5C, 0x53, 0x48);
    public static SolidColorBrush TextSecondary { get; } = Brush(0x6E, 0x64, 0x58);

    // Status colours (tuned for accessible contrast on Cream & Card surfaces)
    public static SolidColorBrush Healthy { get; } = Brush(0x1E, 0x7E, 0x48);
    public static SolidColorBrush Warning { get; } = Brush(0xB8, 0x78, 0x00);
    public static SolidColorBrush Critical { get; } = Brush(0xA6, 0x2B, 0x2B);

    /// <summary>Row and card hover background.</summary>
    public static SolidColorBrush CardHover { get; } = Brush(0xF7, 0xF0, 0xE2);

    /// <summary>List header, toolbar, and recessed inset surface.</summary>
    public static SolidColorBrush Subtle { get; } = Brush(0xED, 0xE5, 0xD5);

    /// <summary>Secondary control and neutral chip fill.</summary>
    public static SolidColorBrush Chip { get; } = Brush(0xE7, 0xDC, 0xC8);

    /// <summary>Progress bar track background (--track).</summary>
    public static SolidColorBrush Track { get; } = Brush(0xE4, 0xD7, 0xC2);

    /// <summary>Error text and Remove button text on cream backgrounds.</summary>
    public static SolidColorBrush CriticalText { get; } = Brush(0x8E, 0x2F, 0x2F);

    /// <summary>"Done" chip text and "Updated to" text.</summary>
    public static SolidColorBrush HealthyText { get; } = Brush(0x17, 0x60, 0x37);

    /// <summary>"Waiting" and "Stopping" chip text.</summary>
    public static SolidColorBrush WarningText { get; } = Brush(0x8A, 0x57, 0x00);

    // Chip brushes
    /// <summary>Accent chip background (15 percent alpha orange).</summary>
    public static SolidColorBrush AccentChip { get; } = Brush(0x26, 0xE0, 0x6A, 0x1A);

    /// <summary>Success chip background (14 percent alpha green).</summary>
    public static SolidColorBrush OkChip { get; } = Brush(0x24, 0x1E, 0x7E, 0x48);

    /// <summary>Warning chip background (16 percent alpha amber).</summary>
    public static SolidColorBrush WarnChip { get; } = Brush(0x29, 0xB8, 0x78, 0x00);

    /// <summary>Error chip background (13 percent alpha crimson).</summary>
    public static SolidColorBrush BadChip { get; } = Brush(0x21, 0xA6, 0x2B, 0x2B);

    // Spacing
    public const double Gap4 = 4;
    public const double Gap8 = 8;
    public const double Gap12 = 12;
    public const double Gap16 = 16;
    public const double Gap24 = 24;
    public const double Gap32 = 32;

    // Corner radius (Cream mockup --r1 / --r2)
    /// <summary>Buttons, inputs, and badges.</summary>
    public static Microsoft.UI.Xaml.CornerRadius RadiusSmall { get; } = new(8);

    /// <summary>Cards and dialogs.</summary>
    public static Microsoft.UI.Xaml.CornerRadius RadiusLarge { get; } = new(12);

    // Type sizes
    public const double TitleSize = 28;
    public const double SectionSize = 20;
    public const double BodySize = 14;
    public const double CaptionSize = 12;

    // Helpers
    private static SolidColorBrush Brush(byte r, byte g, byte b) =>
        new(Windows.UI.Color.FromArgb(255, r, g, b));

    private static SolidColorBrush Brush(byte a, byte r, byte g, byte b) =>
        new(Windows.UI.Color.FromArgb(a, r, g, b));
}
