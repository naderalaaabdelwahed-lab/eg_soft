using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace EGPOS.Desktop;

public partial class MainWindow : Window
{
    private static readonly HttpClient ApiClient = new()
    {
        BaseAddress = new Uri("http://localhost:5097/"),
        Timeout = TimeSpan.FromSeconds(6)
    };

    public MainWindow()
    {
        InitializeComponent();
        MainFrame.Navigate(new Pages.DashboardPage());
        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await RefreshApiConnectionAsync();
    }

    private async Task RefreshApiConnectionAsync()
    {
        try
        {
            using var response = await ApiClient.GetAsync("api/health/database");
            if (!response.IsSuccessStatusCode)
            {
                SetConnectionStatus("الخادم يعمل وقاعدة البيانات بها مشكلة", Color.FromRgb(217, 119, 6));
                return;
            }

            await using var stream = await response.Content.ReadAsStreamAsync();
            using var json = await JsonDocument.ParseAsync(stream);
            var status = json.RootElement.TryGetProperty("status", out var value)
                ? value.GetString()
                : null;

            if (string.Equals(status, "connected", StringComparison.OrdinalIgnoreCase))
            {
                var tables = json.RootElement.TryGetProperty("tables", out var count)
                    ? count.GetInt32()
                    : 0;
                SetConnectionStatus($"متصل بقاعدة البيانات ({tables} جدول)", Color.FromRgb(34, 160, 107));
            }
            else
            {
                SetConnectionStatus("تعذر التحقق من قاعدة البيانات", Color.FromRgb(217, 119, 6));
            }
        }
        catch (HttpRequestException)
        {
            SetConnectionStatus("الـ API غير متصل - شغّل EGPOS.API", Color.FromRgb(220, 70, 70));
        }
        catch (TaskCanceledException)
        {
            SetConnectionStatus("انتهت مهلة الاتصال بالخادم", Color.FromRgb(220, 70, 70));
        }
        catch (JsonException)
        {
            SetConnectionStatus("استجابة غير صحيحة من الخادم", Color.FromRgb(220, 70, 70));
        }
    }

    private void SetConnectionStatus(string message, Color color)
    {
        ConnectionStatusText.Text = message;
        ConnectionStatusDot.Fill = new SolidColorBrush(color);
    }

    private void Navigate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string p) return;
        Page? page = p switch
        {
            "Dashboard" => new Pages.DashboardPage(), "Sales" => new Pages.SalesPage(),
            "MenuManagement" => new Pages.MenuManagementPage(), "Kitchen" => new Pages.KitchenPage(), "Tables" => new Pages.TablesPage(),
            "Purchases" => new Pages.PurchasesPage(), "CashManagement" => new Pages.CashManagementPage(),
            "Invoices" => new Pages.InvoicesPage(), "Products" => new Pages.ProductsPage(),
            "Inventory" => new Pages.InventoryPage(), "Customers" => new Pages.CustomersPage(),
            "Expenses" => new Pages.ExpensesPage(), "Reports" => new Pages.ReportsPage(),
            "Settings" => new Pages.SettingsPage(), _ => null
        };
        if (page != null) MainFrame.Navigate(page);
        foreach (var item in FindButtons(this))
        {
            item.Background = item == b
                ? new SolidColorBrush(Color.FromRgb(234, 240, 255))
                : Brushes.Transparent;
            item.Foreground = item == b
                ? new SolidColorBrush(Color.FromRgb(36, 87, 197))
                : new SolidColorBrush(Color.FromRgb(70, 83, 106));
        }
    }

    private static System.Collections.Generic.IEnumerable<Button> FindButtons(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Button b) yield return b;
            foreach (var x in FindButtons(child)) yield return x;
        }
    }
}
