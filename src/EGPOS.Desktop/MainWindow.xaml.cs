using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Navigation;

namespace EGPOS.Desktop;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        MainFrame.Navigated += MainFrame_Navigated;
        ShowLogin();
        Loaded += MainWindow_Loaded;
    }

    private void MainFrame_Navigated(object sender, NavigationEventArgs e)
    {
        bool hideSidebar = e.Content is Pages.SalesPage or Pages.LoginPage;
        MainSidebar.Visibility = hideSidebar ? Visibility.Collapsed : Visibility.Visible;
        SidebarColumn.Width = hideSidebar ? new GridLength(0) : new GridLength(250);
        MainFrame.Margin = hideSidebar ? new Thickness(0) : new Thickness(22);
    }

    private void ShowLogin()
    {
        var loginPage = new Pages.LoginPage();
        loginPage.LoginSucceeded += (_, _) =>
        {
            MainFrame.Navigate(new Pages.DashboardPage());
            _ = RefreshApiConnectionAsync();
        };
        MainFrame.Navigate(loginPage);
    }

    private async void Logout_Click(object sender, RoutedEventArgs e)
    {
        await ApiSession.LogoutAsync();
        ShowLogin();
        SetConnectionStatus("تم تسجيل الخروج", Color.FromRgb(123, 135, 155));
    }

    private void Dashboard_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.DashboardPage());
    private void Sales_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.SalesPage());
    private void Tables_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.TablesPage());
    private void Kitchen_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.KitchenPage());
    private void Bar_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.ModulePage("شاشة البار", "طلبات ومتابعة تجهيز المشروبات ومحطة البار."));
    private void Reservations_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.ModulePage("الحجوزات الداخلية", "إدارة حجوزات المطعم ومتابعة حالة الحجز."));
    private void Recipes_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.ModulePage("الوصفات والتجهيز", "وصفات الأصناف ومكونات التحضير وربطها بالمخزون."));
    private void StockMovement_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.ModulePage("حركة المخزون", "متابعة عمليات الإضافة والصرف والتحويل والتسوية."));
    private void DailyClosing_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.ModulePage("الإغلاق اليومي", "مراجعة مبيعات اليوم والمدفوعات والمصروفات وإغلاق اليوم."));
    private void Employees_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.ModulePage("الموظفون", "ملفات الموظفين وبياناتهم ومتابعة حالة الحساب."));
    private void HR_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.ModulePage("الموارد البشرية", "الحضور والانصراف والرواتب والإجازات."));
    private void Permissions_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.ModulePage("الصلاحيات", "إدارة المستخدمين والأدوار والصلاحيات."));
    private void Printers_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.ModulePage("الطابعات", "إعداد طابعات الفواتير ومحطات تجهيز الطلبات."));
    private void MenuManagement_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.MenuManagementPage());
    private void Products_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.ProductsPage());
    private void Inventory_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.InventoryPage());
    private void Purchases_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.PurchasesPage());
    private void Invoices_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.InvoicesPage());
    private void Customers_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.CustomersPage());
    private void Expenses_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.ExpensesPage());
    private void CashManagement_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.CashManagementPage());
    private void Reports_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.ReportsPage());
    private void Settings_Click(object sender, RoutedEventArgs e) => MainFrame.Navigate(new Pages.SettingsPage());

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e) => await RefreshApiConnectionAsync();

    private async Task RefreshApiConnectionAsync()
    {
        try
        {
            using var response = await ApiSession.Client.GetAsync("api/health/database");
            if (!response.IsSuccessStatusCode)
            {
                SetConnectionStatus("مشكلة في قاعدة البيانات", Color.FromRgb(217, 119, 6));
                return;
            }
            await using var stream = await response.Content.ReadAsStreamAsync();
            using var json = await JsonDocument.ParseAsync(stream);
            var status = json.RootElement.TryGetProperty("status", out var value) ? value.GetString() : null;
            if (string.Equals(status, "connected", StringComparison.OrdinalIgnoreCase))
                SetConnectionStatus("متصل بقاعدة البيانات", Color.FromRgb(34, 160, 107));
            else
                SetConnectionStatus("تعذر التحقق من قاعدة البيانات", Color.FromRgb(217, 119, 6));
        }
        catch (HttpRequestException) { SetConnectionStatus("الـ API غير متصل", Color.FromRgb(220, 70, 70)); }
        catch (TaskCanceledException) { SetConnectionStatus("انتهت مهلة الاتصال", Color.FromRgb(220, 70, 70)); }
        catch (JsonException) { SetConnectionStatus("استجابة غير صحيحة", Color.FromRgb(220, 70, 70)); }
    }

    private void SetConnectionStatus(string message, Color color)
    {
        ConnectionStatusText.Text = message;
        ConnectionStatusDot.Fill = new SolidColorBrush(color);
    }
}