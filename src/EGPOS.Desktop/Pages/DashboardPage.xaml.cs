using System.Net.Http;
using System.Windows.Controls;

namespace EGPOS.Desktop.Pages;

public partial class DashboardPage : Page
{
    private sealed class DashboardSummaryDto
    {
        public DashboardSummaryDto() { }
        public decimal SalesToday { get; set; }
        public long InvoiceCount { get; set; }
        public decimal AverageInvoice { get; set; }
        public int ActiveProducts { get; set; }
    }

    public DashboardPage()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadSummaryAsync();
    }

    private async Task LoadSummaryAsync()
    {
        try
        {
            var summary = await ApiSession.GetFromJsonAsync<DashboardSummaryDto>("api/dashboard/summary");
            if (summary is null) return;
            SalesTodayValue.Text = $"{summary.SalesToday:N2} ج.م";
            InvoiceCountValue.Text = summary.InvoiceCount.ToString("N0");
            AverageInvoiceValue.Text = $"{summary.AverageInvoice:N2} ج.م";
            ActiveProductsValue.Text = summary.ActiveProducts.ToString("N0");
        }
        catch (HttpRequestException)
        {
            SalesTodayValue.Text = "—";
            InvoiceCountValue.Text = "—";
            AverageInvoiceValue.Text = "—";
            ActiveProductsValue.Text = "—";
        }
        catch (TaskCanceledException)
        {
            SalesTodayValue.Text = "—";
            InvoiceCountValue.Text = "—";
            AverageInvoiceValue.Text = "—";
            ActiveProductsValue.Text = "—";
        }
    }
}
