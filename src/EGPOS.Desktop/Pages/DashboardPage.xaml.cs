using System.Net.Http;
using System.Windows.Controls;

namespace EGPOS.Desktop.Pages;

public partial class DashboardPage : Page
{
    private sealed class DashboardSummaryDto
    {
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
        catch (HttpRequestException) { ResetSummary(); }
        catch (TaskCanceledException) { ResetSummary(); }
    }

    private void ResetSummary()
    {
        SalesTodayValue.Text = InvoiceCountValue.Text = AverageInvoiceValue.Text = ActiveProductsValue.Text = "—";
    }

    private void SalesModule_Click(object sender, System.Windows.RoutedEventArgs e) => NavigationService?.Navigate(new SalesPage());
    private void TablesModule_Click(object sender, System.Windows.RoutedEventArgs e) => NavigationService?.Navigate(new DiningManagementPage());
    private void InventoryModule_Click(object sender, System.Windows.RoutedEventArgs e) => NavigationService?.Navigate(new InventoryPage());
    private void PurchasesModule_Click(object sender, System.Windows.RoutedEventArgs e) => NavigationService?.Navigate(new PurchasesPage());
    private void InvoicesModule_Click(object sender, System.Windows.RoutedEventArgs e) => NavigationService?.Navigate(new InvoicesPage());
    private void ExpensesModule_Click(object sender, System.Windows.RoutedEventArgs e) => NavigationService?.Navigate(new ExpensesPage());
    private void MenuModule_Click(object sender, System.Windows.RoutedEventArgs e) => NavigationService?.Navigate(new MenuManagementPage());
    private void KitchenModule_Click(object sender, System.Windows.RoutedEventArgs e) => NavigationService?.Navigate(new KitchenPage());
    private void ReportsModule_Click(object sender, System.Windows.RoutedEventArgs e) => NavigationService?.Navigate(new ReportsPage());
}