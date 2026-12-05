using System.Windows;
using System.Windows.Media;

namespace EGPOS.Desktop.Theme;

/// <summary>
/// Typed access to the theme brushes for the few screens that build UI in code
/// behind instead of XAML. Keys match Theme/EgSoftTheme.xaml.
/// </summary>
public static class Palette
{
    public static Brush Brush(string key, Color fallback)
        => Application.Current?.TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);

    public static Brush AppBg => Brush("AppBgBrush", Color.FromRgb(0x0B, 0x0F, 0x14));
    public static Brush Surface => Brush("SurfaceBrush", Color.FromRgb(0x12, 0x18, 0x21));
    public static Brush SurfaceAlt => Brush("SurfaceAltBrush", Color.FromRgb(0x17, 0x20, 0x2B));
    public static Brush SurfaceHover => Brush("SurfaceHoverBrush", Color.FromRgb(0x1D, 0x27, 0x34));
    public static Brush InputBg => Brush("InputBgBrush", Color.FromRgb(0x0F, 0x15, 0x1D));
    public static Brush BorderSoft => Brush("BorderBrushSoft", Color.FromRgb(0x23, 0x2D, 0x3B));
    public static Brush BorderStrong => Brush("BorderBrushStrong", Color.FromRgb(0x33, 0x40, 0x4F));
    public static Brush TextPrimary => Brush("TextPrimaryBrush", Color.FromRgb(0xED, 0xF2, 0xF8));
    public static Brush TextSecondary => Brush("TextSecondaryBrush", Color.FromRgb(0x9D, 0xAA, 0xBD));
    public static Brush TextMuted => Brush("TextMutedBrush", Color.FromRgb(0x6C, 0x7A, 0x8D));
    public static Brush Accent => Brush("AccentBrush", Color.FromRgb(0x6E, 0x8B, 0xFF));
    public static Brush AccentSoft => Brush("AccentSoftBrush", Color.FromRgb(0x1A, 0x24, 0x40));
    public static Brush Success => Brush("SuccessBrush", Color.FromRgb(0x35, 0xD0, 0xA5));
    public static Brush SuccessSoft => Brush("SuccessSoftBrush", Color.FromRgb(0x12, 0x29, 0x1F));
    public static Brush Warning => Brush("WarningBrush", Color.FromRgb(0xF2, 0xB4, 0x55));
    public static Brush WarningSoft => Brush("WarningSoftBrush", Color.FromRgb(0x2A, 0x23, 0x17));
    public static Brush Danger => Brush("DangerBrush", Color.FromRgb(0xFF, 0x6B, 0x6B));
    public static Brush DangerSoft => Brush("DangerSoftBrush", Color.FromRgb(0x2A, 0x1A, 0x1E));
}
