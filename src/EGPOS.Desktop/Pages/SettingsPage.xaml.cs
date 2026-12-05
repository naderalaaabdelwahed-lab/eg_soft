using System.Windows;
using EGPOS.Desktop.Theme;
using System.Windows.Controls;

namespace EGPOS.Desktop.Pages;

public partial class SettingsPage : Page
{
    public SettingsPage()
    {
        InitializeComponent();
        TablesCountInput.Text = HallSettings.TableCount.ToString();
    }

    private void IncreaseTables_Click(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(TablesCountInput.Text, out var count))
            TablesCountInput.Text = Math.Min(100, count + 1).ToString();
        else
            TablesCountInput.Text = "1";
    }

    private void DecreaseTables_Click(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(TablesCountInput.Text, out var count))
            TablesCountInput.Text = Math.Max(1, count - 1).ToString();
        else
            TablesCountInput.Text = "1";
    }

    private void SaveHallSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(TablesCountInput.Text, out var count) || count < 1 || count > 100)
        {
            HallSettingsStatus.Foreground = EGPOS.Desktop.Theme.Palette.Danger;
            HallSettingsStatus.Text = "أدخل عددًا صحيحًا من 1 إلى 100.";
            return;
        }

        HallSettings.SaveTableCount(count);
        HallSettingsStatus.Foreground = EGPOS.Desktop.Theme.Palette.Success;
        HallSettingsStatus.Text = $"تم حفظ عدد الطاولات: {count}. افتح شاشة الصالة لعرضها.";
    }
}