using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace EGPOS.Desktop.Pages;

public sealed class ModulePage : Page
{
    public ModulePage(string title, string description)
    {
        FlowDirection = FlowDirection.RightToLeft;
        Background = new SolidColorBrush(Color.FromRgb(243,245,249));
        FontFamily = new FontFamily("Segoe UI");
        var root = new StackPanel { Margin = new Thickness(8) };
        var card = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(14), Padding = new Thickness(28), BorderBrush = new SolidColorBrush(Color.FromRgb(229,233,240)), BorderThickness = new Thickness(1) };
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = title, FontSize = 26, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(23,36,59)) });
        content.Children.Add(new TextBlock { Text = description, FontSize = 14, Foreground = new SolidColorBrush(Color.FromRgb(112,126,147)), Margin = new Thickness(0,8,0,22), TextWrapping = TextWrapping.Wrap });
        var notice = new Border { Background = new SolidColorBrush(Color.FromRgb(234,240,255)), CornerRadius = new CornerRadius(10), Padding = new Thickness(18) };
        notice.Child = new TextBlock { Text = "تم تجهيز نقطة الدخول لهذه الوحدة ضمن EG SOFT. سيتم ربط عملياتها بالجداول والخدمات الفعلية ضمن مرحلة تنفيذ الوحدة، بدون استخدام بيانات تجريبية.", Foreground = new SolidColorBrush(Color.FromRgb(36,87,197)), FontSize = 13, TextWrapping = TextWrapping.Wrap };
        content.Children.Add(notice);
        card.Child = content;
        root.Children.Add(card);
        Content = root;
    }
}
