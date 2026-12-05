using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using EGPOS.Desktop.Theme;

namespace EGPOS.Desktop.Pages;

public partial class ReportsPage : Page
{
    private sealed class MethodDto
    {
        public string Method { get; set; } = string.Empty;
        public int Count { get; set; }
        public decimal Amount { get; set; }
    }

    private sealed class DayDto
    {
        public int Orders { get; set; }
        public decimal Subtotal { get; set; }
        public decimal Discounts { get; set; }
        public decimal Tax { get; set; }
        public decimal Gross { get; set; }
        public int Returns { get; set; }
        public decimal ReturnsTotal { get; set; }
        public decimal ReturnsTax { get; set; }
        public List<MethodDto> Methods { get; set; } = [];
    }

    private sealed class ShiftReportDto
    {
        public Guid Id { get; set; }
        public DateTimeOffset? OpenedAt { get; set; }
        public DateTimeOffset? ClosedAt { get; set; }
        public decimal? OpeningFloat { get; set; }
        public decimal? CountedCash { get; set; }
        public decimal? ExpectedCash { get; set; }
        public decimal? Difference { get; set; }
        public string? Status { get; set; }
        public int Orders { get; set; }
        public decimal Gross { get; set; }
        public decimal Discounts { get; set; }
        public decimal Tax { get; set; }
        public int Returns { get; set; }
        public decimal ReturnsTotal { get; set; }
        public decimal Net { get; set; }
        public List<MethodDto> Methods { get; set; } = [];
    }

    private sealed class EndOfDayDto
    {
        public string Date { get; set; } = string.Empty;
        public DayDto? Day { get; set; }
        public ShiftReportDto? Shift { get; set; }
    }

    private sealed class MethodRow
    {
        public string Method { get; init; } = string.Empty;
        public string Count { get; init; } = string.Empty;
        public string Amount { get; init; } = string.Empty;
    }

    private EndOfDayDto? _report;

    public ReportsPage()
    {
        InitializeComponent();
        ReportDate.SelectedDate = DateTime.Today;
        Loaded += (_, _) => _ = LoadReportAsync();
    }

    private void LoadReport_Click(object sender, RoutedEventArgs e) => _ = LoadReportAsync();

    private async Task LoadReportAsync()
    {
        var date = (ReportDate.SelectedDate ?? DateTime.Today).ToString("yyyy-MM-dd");
        try
        {
            var report = await ApiSession.GetFromJsonAsync<EndOfDayDto>($"api/pos/end-of-day?date={date}");
            if (report is null) return;
            _report = report;
            HideBanner();

            var day = report.Day ?? new DayDto();
            DayCaption.Text = $"من 00:00 إلى 23:59 — {report.Date}";
            DayGross.Text = $"{day.Gross:N2} ج.م";
            DayOrders.Text = day.Orders.ToString();
            DayDiscounts.Text = $"{day.Discounts:N2} ج.م";
            DayTax.Text = $"{day.Tax:N2} ج.م";
            DayReturns.Text = $"{day.ReturnsTotal:N2} ج.م ({day.Returns})";
            DayNet.Text = $"{(day.Gross - day.ReturnsTotal):N2} ج.م";

            var shift = report.Shift;
            if (shift is null)
            {
                ShiftCaption.Text = "لا توجد وردية مفتوحة على هذا الفرع";
                ShiftGross.Text = "0.00 ج.م";
                ShiftOrders.Text = "0";
                ShiftDiscounts.Text = "0.00 ج.م";
                ShiftTax.Text = "0.00 ج.م";
                ShiftReturns.Text = "0.00 ج.م";
                ShiftNet.Text = "0.00 ج.م";
                ShiftDrawerText.Text = string.Empty;
            }
            else
            {
                ShiftCaption.Text = shift.OpenedAt is null
                    ? "وردية"
                    : $"فُتحت {shift.OpenedAt.Value.ToLocalTime():dd/MM/yyyy hh:mm tt}"
                      + (shift.ClosedAt is null ? " — مفتوحة الآن" : $" — أُغلقت {shift.ClosedAt.Value.ToLocalTime():hh:mm tt}");
                ShiftGross.Text = $"{shift.Gross:N2} ج.م";
                ShiftOrders.Text = shift.Orders.ToString();
                ShiftDiscounts.Text = $"{shift.Discounts:N2} ج.م";
                ShiftTax.Text = $"{shift.Tax:N2} ج.م";
                ShiftReturns.Text = $"{shift.ReturnsTotal:N2} ج.م ({shift.Returns})";
                ShiftNet.Text = $"{shift.Net:N2} ج.م";

                var drawer = $"رصيد افتتاحي {(shift.OpeningFloat ?? 0):N2} ج.م";
                if (shift.ExpectedCash is not null) drawer += $" — المتوقع في الدرج {shift.ExpectedCash.Value:N2} ج.م";
                if (shift.CountedCash is not null) drawer += $" — المعدود {shift.CountedCash.Value:N2} ج.م";
                if (shift.Difference is not null) drawer += $" — الفرق {shift.Difference.Value:N2} ج.م";
                ShiftDrawerText.Text = drawer;
            }

            var rows = day.Methods.Select(m => new MethodRow
            {
                Method = MethodLabel(m.Method),
                Count = m.Count.ToString(),
                Amount = $"{m.Amount:N2} ج.م"
            }).ToList();
            MethodsGrid.ItemsSource = rows;
            MethodsEmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            ShowBanner("تعذر تحميل تقرير نهاية اليوم: " + ex.Message);
        }
    }

    private static string MethodLabel(string method) => method switch
    {
        "cash" => "نقدي",
        "card" => "فيزا",
        "wallet" => "محفظة",
        _ => "غير محدد"
    };

    private void PrintReport_Click(object sender, RoutedEventArgs e)
    {
        if (_report is null)
        {
            ShowBanner("اعرض التقرير أولًا قبل الطباعة.");
            return;
        }

        var dlg = new PrintDialog();
        if (dlg.ShowDialog() != true) return;

        var day = _report.Day ?? new DayDto();
        var shift = _report.Shift;
        var doc = new StackPanel { Width = 380, FlowDirection = FlowDirection.RightToLeft, Margin = new Thickness(8) };

        doc.Children.Add(new TextBlock { Text = "تقرير نهاية اليوم", FontSize = 20, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center });
        doc.Children.Add(new TextBlock { Text = _report.Date, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 10) });

        doc.Children.Add(Section("اليوم"));
        doc.Children.Add(Line("عدد الطلبات", day.Orders.ToString()));
        doc.Children.Add(Line("إجمالي المبيعات", $"{day.Gross:N2} ج.م"));
        doc.Children.Add(Line("الخصومات", $"{day.Discounts:N2} ج.م"));
        doc.Children.Add(Line("الضريبة", $"{day.Tax:N2} ج.م"));
        doc.Children.Add(Line("المرتجعات", $"{day.ReturnsTotal:N2} ج.م ({day.Returns})"));
        doc.Children.Add(Line("الصافي", $"{day.Gross - day.ReturnsTotal:N2} ج.م", bold: true));

        doc.Children.Add(Section("حسب طريقة الدفع"));
        if (day.Methods.Count == 0)
            doc.Children.Add(Line("لا توجد مبيعات", string.Empty));
        foreach (var method in day.Methods)
            doc.Children.Add(Line(MethodLabel(method.Method), $"{method.Count} × {method.Amount:N2} ج.م"));

        if (shift is not null)
        {
            doc.Children.Add(Section("الوردية"));
            doc.Children.Add(Line("إجمالي المبيعات", $"{shift.Gross:N2} ج.م"));
            doc.Children.Add(Line("الخصومات", $"{shift.Discounts:N2} ج.م"));
            doc.Children.Add(Line("الضريبة", $"{shift.Tax:N2} ج.م"));
            doc.Children.Add(Line("المرتجعات", $"{shift.ReturnsTotal:N2} ج.م ({shift.Returns})"));
            doc.Children.Add(Line("الصافي", $"{shift.Net:N2} ج.م", bold: true));
            doc.Children.Add(Line("رصيد افتتاحي", $"{(shift.OpeningFloat ?? 0):N2} ج.م"));
            if (shift.ExpectedCash is not null) doc.Children.Add(Line("المتوقع في الدرج", $"{shift.ExpectedCash.Value:N2} ج.م"));
            if (shift.CountedCash is not null) doc.Children.Add(Line("المعدود", $"{shift.CountedCash.Value:N2} ج.م"));
            if (shift.Difference is not null) doc.Children.Add(Line("الفرق", $"{shift.Difference.Value:N2} ج.م", bold: true));
        }

        doc.Children.Add(new TextBlock { Text = $"طُبع {DateTime.Now:dd/MM/yyyy hh:mm tt}", FontSize = 9.5, Margin = new Thickness(0, 12, 0, 0) });
        dlg.PrintVisual(doc, "end of day");
    }

    private static TextBlock Section(string text) => new()
    {
        Text = text,
        FontSize = 13,
        FontWeight = FontWeights.Bold,
        Margin = new Thickness(0, 12, 0, 4)
    };

    private static Grid Line(string label, string value, bool bold = false)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new TextBlock { Text = label, FontSize = 11.5 };
        var right = new TextBlock { Text = value, FontSize = 11.5 };
        if (bold)
        {
            left.FontWeight = FontWeights.Bold;
            right.FontWeight = FontWeights.Bold;
        }
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    private void ShowBanner(string message)
    {
        ReportBanner.Visibility = Visibility.Visible;
        ReportBannerText.Text = message;
    }

    private void HideBanner() => ReportBanner.Visibility = Visibility.Collapsed;
}
