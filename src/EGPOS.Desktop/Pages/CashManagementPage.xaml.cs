using System.Globalization;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using EGPOS.Desktop.Theme;

namespace EGPOS.Desktop.Pages;

public partial class CashManagementPage : Page
{
    private sealed class CurrentShiftDto
    {
        public bool Ready { get; set; }
        public string? Message { get; set; }
        public ShiftDto? Shift { get; set; }
    }

    private sealed class ShiftDto
    {
        public Guid Id { get; set; }
        public DateTimeOffset OpenedAt { get; set; }
        public decimal OpeningFloat { get; set; }
        public string OpenedBy { get; set; } = string.Empty;
        public DateTimeOffset? ClosedAt { get; set; }
        public decimal? CountedCash { get; set; }
        public decimal? ExpectedCash { get; set; }
        public decimal? Difference { get; set; }
        public string Status { get; set; } = string.Empty;
        public int Orders { get; set; }
        public decimal TotalSales { get; set; }
        public decimal CashSales { get; set; }
        public decimal OtherSales { get; set; }
        public decimal Refunds { get; set; }
        public decimal CashRefunds { get; set; }
    }

    private sealed class ShiftListDto
    {
        public bool Ready { get; set; }
        public List<ShiftDto> Shifts { get; set; } = [];
    }

    private sealed class ShiftRow
    {
        public string OpenedAt { get; init; } = string.Empty;
        public string ClosedAt { get; init; } = string.Empty;
        public string OpeningFloat { get; init; } = string.Empty;
        public string Sales { get; init; } = string.Empty;
        public string Expected { get; init; } = string.Empty;
        public string Counted { get; init; } = string.Empty;
        public string Difference { get; init; } = string.Empty;
        public string Status { get; init; } = string.Empty;
    }

    private ShiftDto? _current;
    private decimal _expectedCash;

    public CashManagementPage()
    {
        InitializeComponent();
        Loaded += (_, _) => _ = LoadAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private async Task LoadAsync()
    {
        try
        {
            var current = await ApiSession.GetFromJsonAsync<CurrentShiftDto>("api/pos/shifts/current");
            if (current is not null && !current.Ready)
            {
                ShowStatus(current.Message ?? "خدمة الورديات غير مفعّلة. شغّل ملف الترحيل في قاعدة البيانات أولًا.");
                SetShift(null);
            }
            else
            {
                HideStatus();
                SetShift(current?.Shift);
            }
        }
        catch (Exception ex)
        {
            ShowStatus("تعذر تحميل الوردية الحالية: " + ex.Message);
            SetShift(null);
        }

        try
        {
            var list = await ApiSession.GetFromJsonAsync<ShiftListDto>("api/pos/shifts");
            var rows = (list?.Shifts ?? []).Select(s => new ShiftRow
            {
                OpenedAt = s.OpenedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm"),
                ClosedAt = s.ClosedAt is null ? "—" : s.ClosedAt.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm"),
                OpeningFloat = s.OpeningFloat.ToString("N2"),
                Sales = s.TotalSales.ToString("N2"),
                Expected = (s.ExpectedCash ?? 0).ToString("N2"),
                Counted = s.CountedCash is null ? "—" : s.CountedCash.Value.ToString("N2"),
                Difference = s.Difference is null ? "—" : s.Difference.Value.ToString("N2"),
                Status = s.Status == "open" ? "مفتوحة" : "مغلقة"
            }).ToList();

            ShiftsGrid.ItemsSource = rows;
            ShiftsEmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            ShiftsEmptyText.Visibility = Visibility.Visible;
            ShiftsEmptyText.Text = "تعذر تحميل سجل الورديات: " + ex.Message;
        }
    }

    private void SetShift(ShiftDto? shift)
    {
        _current = shift;
        bool open = shift is not null && shift.Status == "open";

        ShiftStatusPill.Style = (Style)FindResource(open ? "PillSuccess" : "PillWarning");
        ShiftStatusText.Style = (Style)FindResource(open ? "PillSuccessText" : "PillWarningText");
        ShiftStatusText.Text = open ? "مفتوحة" : "مغلقة";

        if (shift is null)
        {
            ShiftOpenedAt.Text = "لا توجد وردية مفتوحة";
            OpeningFloatValue.Text = "0.00 ج.م";
            SalesTotalValue.Text = "0.00 ج.م";
            CashSalesValue.Text = "0.00 ج.م";
            OtherSalesValue.Text = "0.00 ج.م";
            RefundsValue.Text = "0.00 ج.م";
            ExpectedCashValue.Text = "0.00 ج.م";
            OrdersCountText.Text = "عدد الطلبات في الوردية: 0";
            _expectedCash = 0;
        }
        else
        {
            ShiftOpenedAt.Text = $"فُتحت {shift.OpenedAt.ToLocalTime():dd/MM/yyyy hh:mm tt}"
                + (string.IsNullOrWhiteSpace(shift.OpenedBy) ? string.Empty : $" — {shift.OpenedBy}");
            OpeningFloatValue.Text = $"{shift.OpeningFloat:N2} ج.م";
            SalesTotalValue.Text = $"{shift.TotalSales:N2} ج.م";
            CashSalesValue.Text = $"{shift.CashSales:N2} ج.م";
            OtherSalesValue.Text = $"{shift.OtherSales:N2} ج.م";
            RefundsValue.Text = $"{shift.Refunds:N2} ج.م";
            ExpectedCashValue.Text = $"{(shift.ExpectedCash ?? 0):N2} ج.م";
            OrdersCountText.Text = $"عدد الطلبات في الوردية: {shift.Orders}";
            _expectedCash = shift.ExpectedCash ?? 0;
        }

        ClosePanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        OpenPanel.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        OpenBlockedPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;

        if (open)
        {
            CountedCashBox.Text = _expectedCash.ToString("0.##", CultureInfo.CurrentCulture);
            UpdateDifference();
        }
    }

    private void CountedCash_TextChanged(object sender, TextChangedEventArgs e) => UpdateDifference();

    private void UpdateDifference()
    {
        if (DifferenceText is null) return;
        var counted = ReadMoney(CountedCashBox?.Text);
        var difference = counted - _expectedCash;
        DifferenceText.Text = $"{difference:N2} ج.م";
        DifferenceText.Foreground = difference == 0
            ? Palette.TextPrimary
            : difference > 0 ? Palette.Success : Palette.Danger;
    }

    private async void OpenShift_Click(object sender, RoutedEventArgs e)
    {
        var openingFloat = ReadMoney(OpeningFloatBox.Text);
        if (openingFloat < 0)
        {
            MessageBox.Show("الرصيد الافتتاحي لا يكون سالبًا.", "فتح وردية", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        OpenButton.IsEnabled = false;
        try
        {
            using var response = await ApiSession.Client.PostAsJsonAsync("api/pos/shifts/open", new
            {
                openingFloat,
                openedByName = OpenedByBox.Text.Trim(),
                notes = OpenNotesBox.Text.Trim()
            });

            if (!response.IsSuccessStatusCode)
            {
                MessageBox.Show("تعذر فتح الوردية.\n" + await response.Content.ReadAsStringAsync(), "فتح وردية",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            OpenNotesBox.Text = string.Empty;
            await LoadAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show("تعذر فتح الوردية: " + ex.Message, "فتح وردية", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            OpenButton.IsEnabled = true;
        }
    }

    private async void CloseShift_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null)
        {
            MessageBox.Show("لا توجد وردية مفتوحة.", "إغلاق وردية", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var counted = ReadMoney(CountedCashBox.Text);
        if (counted < 0)
        {
            MessageBox.Show("النقدية المعدودة لا تكون سالبة.", "إغلاق وردية", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var difference = counted - _expectedCash;
        var confirm = MessageBox.Show(
            $"المتوقع في الدرج {_expectedCash:N2} ج.م والمعدود {counted:N2} ج.م، الفرق {difference:N2} ج.م.\nهل تريد إغلاق الوردية؟",
            "تأكيد إغلاق الوردية", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        CloseButton.IsEnabled = false;
        try
        {
            using var response = await ApiSession.Client.PostAsJsonAsync("api/pos/shifts/close", new
            {
                countedCash = counted,
                notes = CloseNotesBox.Text.Trim()
            });

            if (!response.IsSuccessStatusCode)
            {
                MessageBox.Show("تعذر إغلاق الوردية.\n" + await response.Content.ReadAsStringAsync(), "إغلاق وردية",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            CloseNotesBox.Text = string.Empty;
            await LoadAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show("تعذر إغلاق الوردية: " + ex.Message, "إغلاق وردية", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            CloseButton.IsEnabled = true;
        }
    }

    private static decimal ReadMoney(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out var value)) return value;
        if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out value)) return value;
        return 0;
    }

    private void ShowStatus(string message)
    {
        StatusBanner.Visibility = Visibility.Visible;
        MessageText.Text = message;
    }

    private void HideStatus() => StatusBanner.Visibility = Visibility.Collapsed;
}
