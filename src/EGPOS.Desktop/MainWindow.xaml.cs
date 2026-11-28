using System.Net.Http;
using System.Text.Json;
using System.Windows;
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

    private void Dashboard_Click(object sender, RoutedEventArgs e)
    {
        MainFrame.Navigate(new Pages.DashboardPage());
    }

    private void Sales_Click(object sender, RoutedEventArgs e)
    {
        MainFrame.Navigate(new Pages.SalesPage());
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e) => await RefreshApiConnectionAsync();

    private async Task RefreshApiConnectionAsync()
    {
        try
        {
            using var response = await ApiClient.GetAsync("api/health/database");
            if (!response.IsSuccessStatusCode)
            {
                SetConnectionStatus("مشكلة في قاعدة البيانات", Color.FromRgb(217, 119, 6));
                return;
            }
            await using var stream = await response.Content.ReadAsStreamAsync();
            using var json = await JsonDocument.ParseAsync(stream);
            var status = json.RootElement.TryGetProperty("status", out var value) ? value.GetString() : null;
            if (string.Equals(status, "connected", StringComparison.OrdinalIgnoreCase))
            {
                SetConnectionStatus("متصل بقاعدة البيانات", Color.FromRgb(34, 160, 107));
            }
            else SetConnectionStatus("تعذر التحقق من قاعدة البيانات", Color.FromRgb(217, 119, 6));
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