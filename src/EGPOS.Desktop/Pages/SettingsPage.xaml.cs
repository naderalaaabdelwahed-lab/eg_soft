using System.Globalization;
using System.Net.Http.Json;
using System.Windows;
using EGPOS.Desktop.Theme;
using System.Windows.Controls;

namespace EGPOS.Desktop.Pages;

public partial class SettingsPage : Page
{
    private sealed class BranchSettingsDto
    {
        public decimal TaxRate { get; set; }
        public string ShopName { get; set; } = string.Empty;
        public string ShopAddress { get; set; } = string.Empty;
        public string ShopPhone { get; set; } = string.Empty;
        public string ShopTaxNumber { get; set; } = string.Empty;
    }

    public SettingsPage()
    {
        InitializeComponent();
        TablesCountInput.Text = HallSettings.TableCount.ToString();
        Loaded += (_, _) => _ = LoadShopSettingsAsync();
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

    private async void ReloadShopSettings_Click(object sender, RoutedEventArgs e) => await LoadShopSettingsAsync();

    private async Task LoadShopSettingsAsync()
    {
        try
        {
            var settings = await ApiSession.GetFromJsonAsync<BranchSettingsDto>("api/pos/settings");
            if (settings is null) return;
            ShopNameBox.Text = settings.ShopName;
            ShopAddressBox.Text = settings.ShopAddress;
            ShopPhoneBox.Text = settings.ShopPhone;
            ShopTaxNumberBox.Text = settings.ShopTaxNumber;
            TaxRateBox.Text = settings.TaxRate.ToString("0.##", CultureInfo.CurrentCulture);
            ShopSettingsStatus.Foreground = Palette.TextMuted;
            ShopSettingsStatus.Text = settings.ShopName.Length == 0 && settings.TaxRate == 0
                ? "لم تُحفظ بيانات المحل بعد، ونسبة الضريبة صفر."
                : string.Empty;
        }
        catch (Exception ex)
        {
            ShopSettingsStatus.Foreground = Palette.Danger;
            ShopSettingsStatus.Text = "تعذر تحميل بيانات المحل: " + ex.Message;
        }
    }

    private async void SaveShopSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!decimal.TryParse(TaxRateBox.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var taxRate) &&
            !decimal.TryParse(TaxRateBox.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out taxRate))
        {
            ShopSettingsStatus.Foreground = Palette.Danger;
            ShopSettingsStatus.Text = "اكتب نسبة ضريبة صحيحة، مثل 14 أو 0.";
            return;
        }

        if (taxRate < 0 || taxRate > 100)
        {
            ShopSettingsStatus.Foreground = Palette.Danger;
            ShopSettingsStatus.Text = "نسبة الضريبة يجب أن تكون بين 0 و100.";
            return;
        }

        SaveShopButton.IsEnabled = false;
        try
        {
            using var response = await ApiSession.Client.PutAsJsonAsync("api/pos/settings", new
            {
                taxRate,
                shopName = ShopNameBox.Text.Trim(),
                shopAddress = ShopAddressBox.Text.Trim(),
                shopPhone = ShopPhoneBox.Text.Trim(),
                shopTaxNumber = ShopTaxNumberBox.Text.Trim()
            });

            if (!response.IsSuccessStatusCode)
            {
                ShopSettingsStatus.Foreground = Palette.Danger;
                ShopSettingsStatus.Text = "تعذر الحفظ: " + await response.Content.ReadAsStringAsync();
                return;
            }

            ShopSettingsStatus.Foreground = Palette.Success;
            ShopSettingsStatus.Text = "تم حفظ بيانات المحل ونسبة الضريبة. تظهر على الإيصال من الطلب التالي.";
        }
        catch (Exception ex)
        {
            ShopSettingsStatus.Foreground = Palette.Danger;
            ShopSettingsStatus.Text = "تعذر الحفظ: " + ex.Message;
        }
        finally
        {
            SaveShopButton.IsEnabled = true;
        }
    }
}
