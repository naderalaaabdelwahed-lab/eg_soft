using System.Windows;
using System.Windows.Media;

namespace EGPOS.Desktop.Theme;

/// <summary>
/// Typed access to the theme brushes for the few screens that build UI in code
/// behind instead of XAML. Keys match Theme/EgSoftTheme.xaml.
/// </summary>
public static class Palette
{
    public static Brush Get(string key, Color fallback)
        => System.Windows.Application.Current?.TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);

    public static Brush AppBg => Get("AppBgBrush", Color.FromRgb(0x14, 0x18, 0x1B));
    public static Brush Surface => Get("SurfaceBrush", Color.FromRgb(0x1E, 0x24, 0x29));
    public static Brush SurfaceAlt => Get("SurfaceAltBrush", Color.FromRgb(0x26, 0x2D, 0x33));
    public static Brush SurfaceHover => Get("SurfaceHoverBrush", Color.FromRgb(0x2B, 0x33, 0x3A));
    public static Brush InputBg => Get("InputBgBrush", Color.FromRgb(0x19, 0x1E, 0x22));
    public static Brush BorderSoft => Get("BorderBrushSoft", Color.FromRgb(0x31, 0x3A, 0x42));
    public static Brush BorderStrong => Get("BorderBrushStrong", Color.FromRgb(0x3E, 0x4A, 0x54));
    public static Brush TextPrimary => Get("TextPrimaryBrush", Color.FromRgb(0xF2, 0xF4, 0xF5));
    public static Brush TextSecondary => Get("TextSecondaryBrush", Color.FromRgb(0xB4, 0xBE, 0xC6));
    public static Brush TextMuted => Get("TextMutedBrush", Color.FromRgb(0x8A, 0x95, 0x9D));
    public static Brush Accent => Get("AccentBrush", Color.FromRgb(0x34, 0xD3, 0x99));
    public static Brush AccentSoft => Get("AccentSoftBrush", Color.FromRgb(0x12, 0x3A, 0x2E));
    public static Brush Success => Get("SuccessBrush", Color.FromRgb(0x7E, 0xE2, 0xB8));
    public static Brush SuccessSoft => Get("SuccessSoftBrush", Color.FromRgb(0x12, 0x3A, 0x2E));
    public static Brush Warning => Get("WarningBrush", Color.FromRgb(0xF2, 0xB4, 0x55));
    public static Brush WarningSoft => Get("WarningSoftBrush", Color.FromRgb(0x2E, 0x27, 0x18));
    public static Brush Danger => Get("DangerBrush", Color.FromRgb(0xFF, 0x7A, 0x6B));
    public static Brush DangerSoft => Get("DangerSoftBrush", Color.FromRgb(0x2C, 0x1B, 0x1A));
}
