using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using QuantumUpdater.Views.Controls;

namespace QuantumUpdater;

/// <summary>Colour kinds for <see cref="Chrome.Chip"/>.</summary>
public enum ChipKind { Neutral, Accent, Ok, Warn, Bad }

static class Chrome
{
    public static readonly FontFamily Font = new("Segoe UI Variable");

    /// <summary>Icon font with a fallback for older Windows versions.</summary>
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private static readonly SolidColorBrush PrimaryHoverBg = BrushFromHex("#332B23");
    private static readonly SolidColorBrush PrimaryPressBg = BrushFromHex("#0F0C09");
    private static readonly SolidColorBrush SecondaryHoverBg = BrushFromHex("#DDD0BA");
    private static readonly SolidColorBrush SecondaryPressBg = BrushFromHex("#CFC0A6");
    private static readonly SolidColorBrush DangerHoverBg = BrushFromHex("#8C2121");
    private static readonly SolidColorBrush DangerPressBg = BrushFromHex("#731919");
    private static readonly SolidColorBrush DisabledBg = BrushFromHex("#E6DEC8");

    public static TextBlock Title(string text)
    {
        return new TextBlock
        {
            Text = text,
            Foreground = Theme.Text,
            FontFamily = Font,
            FontSize = 28,
            FontWeight = FontWeights.SemiBold,
        };
    }

    /// <summary>Warm Cream editorial page header with left burnt-orange accent bar.</summary>
    public static StackPanel PageTitle(string text) => WrapWithAccentBar(Title(text));

    /// <summary>Wraps an existing title <see cref="TextBlock"/> with the Warm Cream left orange accent bar.</summary>
    public static StackPanel WrapWithAccentBar(TextBlock titleBlock)
    {
        var bar = new Border
        {
            Width = 5,
            Height = 28,
            CornerRadius = new CornerRadius(3),
            Background = Theme.Accent,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        row.Children.Add(bar);
        row.Children.Add(titleBlock);
        return row;
    }

    public static TextBlock Line(string text, SolidColorBrush? color = null) => new()
    {
        Text = text,
        Foreground = color ?? Theme.Muted,
        FontFamily = Font,
        FontSize = 14,
        TextWrapping = TextWrapping.Wrap,
    };

    public static Button Action(string label)
    {
        var btn = new Button
        {
            Content = label,
            Background = Theme.PrimaryBg,
            Foreground = Theme.PrimaryFg,
            BorderThickness = new Thickness(0),
            CornerRadius = Theme.RadiusSmall,
            Padding = new Thickness(15, 8, 15, 8),
            FontFamily = Font,
            FontWeight = FontWeights.SemiBold,
        };
        StyleButton(btn, Theme.PrimaryBg, Theme.PrimaryFg, PrimaryHoverBg, PrimaryPressBg);
        return btn;
    }

    /// <summary>Burnt-orange accent CTA button (cream-white text).</summary>
    public static Button AccentAction(string label)
    {
        var btn = new Button
        {
            Content = label,
            Background = Theme.Accent,
            Foreground = Theme.OnAccent,
            BorderThickness = new Thickness(0),
            CornerRadius = Theme.RadiusSmall,
            Padding = new Thickness(15, 8, 15, 8),
            FontFamily = Font,
            FontWeight = FontWeights.SemiBold,
        };
        StyleButton(btn, Theme.Accent, Theme.OnAccent, Theme.AccentHover, Theme.AccentPressed);
        return btn;
    }

    public static Border Card(UIElement child) => new()
    {
        Background = Theme.Card,
        BorderBrush = Theme.Stroke,
        BorderThickness = new Thickness(1),
        CornerRadius = Theme.RadiusLarge,
        Padding = new Thickness(18),
        Margin = new Thickness(0, 0, 0, 8),
        Child = child,
    };

    public static CheckBox Confirm(string label) => new()
    {
        Content = label,
        IsChecked = false,
        Foreground = Theme.Text,
        FontFamily = Font,
    };

    /// <summary>Secondary button: warm sand fill, 1 px stroke border, ink text. Mockup: cream/02-updates.html .btn.sec.</summary>
    public static Button SecondaryButton(string text)
    {
        var btn = new Button
        {
            Content = text,
            Background = Theme.Chip,
            Foreground = Theme.Text,
            BorderBrush = Theme.StrokeStrong,
            BorderThickness = new Thickness(1),
            CornerRadius = Theme.RadiusSmall,
            Padding = new Thickness(14, 7, 14, 7),
            FontFamily = Font,
            FontWeight = FontWeights.SemiBold,
        };
        StyleButton(btn, Theme.Chip, Theme.Text, SecondaryHoverBg, SecondaryPressBg, Theme.StrokeStrong);
        return btn;
    }

    /// <summary>Ghost button: no fill, no border, accent ink text.</summary>
    public static Button GhostButton(string text)
    {
        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var btn = new Button
        {
            Content = text,
            Background = transparent,
            Foreground = Theme.AccentText,
            BorderThickness = new Thickness(0),
            CornerRadius = Theme.RadiusSmall,
            Padding = new Thickness(8, 6, 8, 6),
            FontFamily = Font,
            FontWeight = FontWeights.SemiBold,
        };
        StyleButton(btn, transparent, Theme.AccentText, Theme.AccentChip, SecondaryHoverBg);
        return btn;
    }

    /// <summary>Danger button: crimson fill, cream-white text.</summary>
    public static Button DangerButton(string text)
    {
        var btn = new Button
        {
            Content = text,
            Background = Theme.Critical,
            Foreground = Theme.OnAccent,
            BorderThickness = new Thickness(0),
            CornerRadius = Theme.RadiusSmall,
            Padding = new Thickness(14, 7, 14, 7),
            FontFamily = Font,
            FontWeight = FontWeights.SemiBold,
        };
        StyleButton(btn, Theme.Critical, Theme.OnAccent, DangerHoverBg, DangerPressBg);
        return btn;
    }

    /// <summary>Applies Warm Cream pill button styling with clean hover/press visual states.</summary>
    public static Button PillButton(string text, bool active)
    {
        var bg = active ? Theme.AccentChip : Theme.Card;
        var fg = active ? Theme.AccentText : Theme.Muted;
        var border = active ? Theme.Accent : Theme.Stroke;
        var hoverBg = active ? Theme.AccentChip : Theme.CardHover;
        var btn = new Button
        {
            Content = text,
            Background = bg,
            Foreground = fg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(12, 4, 12, 4),
            FontFamily = Font,
            FontSize = 13,
            FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
        };
        StyleButton(btn, bg, fg, hoverBg, Theme.Chip, border);
        return btn;
    }

    /// <summary>Pins WinUI button state brushes so dark/warm fills never flash pale gray on hover.</summary>
    public static void StyleButton(
        Button btn,
        Brush normalBg,
        Brush normalFg,
        Brush hoverBg,
        Brush pressBg,
        Brush? border = null)
    {
        btn.Resources["ButtonBackground"] = normalBg;
        btn.Resources["ButtonBackgroundPointerOver"] = hoverBg;
        btn.Resources["ButtonBackgroundPressed"] = pressBg;
        btn.Resources["ButtonBackgroundDisabled"] = DisabledBg;

        btn.Resources["ButtonForeground"] = normalFg;
        btn.Resources["ButtonForegroundPointerOver"] = normalFg;
        btn.Resources["ButtonForegroundPressed"] = normalFg;
        btn.Resources["ButtonForegroundDisabled"] = Theme.TextSecondary;

        if (border is not null)
        {
            btn.Resources["ButtonBorderBrush"] = border;
            btn.Resources["ButtonBorderBrushPointerOver"] = border;
            btn.Resources["ButtonBorderBrushPressed"] = border;
        }
    }

    /// <summary>Small status label with a colour kind. Mockup: 01-updates.html .chip.</summary>
    public static Border Chip(string text, ChipKind kind)
    {
        var (background, foreground) = kind switch
        {
            ChipKind.Accent => (Theme.AccentChip, Theme.AccentText),
            ChipKind.Ok => (Theme.OkChip, Theme.HealthyText),
            ChipKind.Warn => (Theme.WarnChip, Theme.WarningText),
            ChipKind.Bad => (Theme.BadChip, Theme.CriticalText),
            _ => (Theme.Chip, Theme.Text),
        };

        return new Border
        {
            Background = background,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 2, 8, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                Foreground = foreground,
                FontFamily = Font,
                FontSize = Theme.CaptionSize,
            },
        };
    }

    /// <summary>Small secondary text. Mockup: 01-updates.html .cap.</summary>
    public static TextBlock Caption(string text) => new()
    {
        Text = text,
        Foreground = Theme.TextSecondary,
        FontFamily = Font,
        FontSize = Theme.CaptionSize,
    };

    /// <summary>Group header with a chevron (down when expanded, right when collapsed), bold text and a count chip. Mockup: 01-updates.html .group.</summary>
    public static StackPanel SectionHeader(string text, int count, bool expanded)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = Theme.Gap8,
        };

        panel.Children.Add(new FontIcon
        {
            Glyph = expanded ? "\uE70D" : "\uE76C",
            FontFamily = IconFont,
            FontSize = 12,
            Foreground = Theme.Muted,
            VerticalAlignment = VerticalAlignment.Center,
        });

        panel.Children.Add(new TextBlock
        {
            Text = text,
            FontWeight = FontWeights.SemiBold,
            FontFamily = Font,
            FontSize = Theme.BodySize,
            Foreground = Theme.Text,
            VerticalAlignment = VerticalAlignment.Center,
        });

        panel.Children.Add(Chip(count.ToString(), ChipKind.Neutral));
        return panel;
    }

    /// <summary>Search box, 240 px wide, with a search icon. Mockup: 01-updates.html .search.</summary>
    public static AutoSuggestBox SearchBox(string placeholder) => new()
    {
        PlaceholderText = placeholder,
        Width = 240,
        Background = Theme.Card,
        Foreground = Theme.Text,
        BorderBrush = Theme.StrokeStrong,
        BorderThickness = new Thickness(1),
        CornerRadius = Theme.RadiusSmall,
        FontFamily = Font,
        QueryIcon = new SymbolIcon(Symbol.Find),
    };

    /// <summary>App letter tile: one letter on a colour from the palette. Size 32 (radius 6) or 48 (radius 8). Mockup: 01-updates.html .ic.</summary>
    public static Border LetterTile(string name, double size)
    {
        var isLarge = size >= 48;
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(isLarge ? 8 : 6),
            Background = BrushFromHex(LetterTileRules.PaletteHex[LetterTileRules.ColourIndex(name)]),
            Child = new TextBlock
            {
                Text = LetterTileRules.Letter(name).ToString(),
                Foreground = Theme.Text,
                FontFamily = Font,
                FontWeight = FontWeights.Bold,
                FontSize = isLarge ? Theme.SectionSize : 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    /// <summary>Converts a #RRGGBB text to a solid brush. Used for the letter tile palette only.</summary>
    private static SolidColorBrush BrushFromHex(string hex)
    {
        var r = Convert.ToByte(hex.Substring(1, 2), 16);
        var g = Convert.ToByte(hex.Substring(3, 2), 16);
        var b = Convert.ToByte(hex.Substring(5, 2), 16);
        return new SolidColorBrush(Windows.UI.Color.FromArgb(255, r, g, b));
    }
}
