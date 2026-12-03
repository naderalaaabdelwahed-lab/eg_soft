using System.Collections.ObjectModel;
using System.Net.Http;
using System.Windows.Controls;
using System.Windows.Threading;

namespace EGPOS.Desktop.Pages;

public partial class KitchenPage : Page
{
    private sealed class TicketRow
    {
        public TicketRow() { }
        public Guid Id { get; set; }
        public long TicketNumber { get; set; }
        public long OrderNumber { get; set; }
        public string StationName { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public DateTimeOffset SentAt { get; set; }
        public string SentAtLocal => SentAt.ToLocalTime().ToString("g");
        public string StatusText => Status switch
        {
            "new" => "جديد",
            "preparing" => "قيد التحضير",
            "ready" => "جاهز",
            "completed" => "مكتمل",
            "cancelled" => "ملغي",
            _ => Status
        };
        public string? Notes { get; set; }
        public string ItemSummary { get; set; } = string.Empty;
    }

    private readonly ObservableCollection<TicketRow> _tickets = [];
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(15) };

    public KitchenPage()
    {
        InitializeComponent();
        TicketsGrid.ItemsSource = _tickets;
        _refreshTimer.Tick += RefreshTimer_Tick;
        Loaded += async (_, _) =>
        {
            await LoadTicketsAsync();
            _refreshTimer.Start();
        };
        Unloaded += (_, _) => _refreshTimer.Stop();
    }

    private async void RefreshTimer_Tick(object? sender, EventArgs e) => await LoadTicketsAsync();
    private async void Refresh_Click(object sender, System.Windows.RoutedEventArgs e) => await LoadTicketsAsync();

    private async Task LoadTicketsAsync()
    {
        try
        {
            var rows = await ApiSession.GetFromJsonAsync<List<TicketRow>>("api/kitchen/tickets");
            _tickets.Clear();
            if (rows is not null)
                foreach (var row in rows)
                    _tickets.Add(row);
            StatusText.Text = _tickets.Count == 0
                ? "لا توجد تذاكر تحضير مفتوحة حاليًا."
                : $"عدد التذاكر المفتوحة: {_tickets.Count} — تحديث تلقائي كل 15 ثانية.";
        }
        catch (HttpRequestException)
        {
            StatusText.Text = "تعذر تحميل التذاكر. تحقق من الاتصال وصلاحية عرض الطلبات.";
        }
        catch (TaskCanceledException)
        {
            StatusText.Text = "انتهت مهلة تحميل تذاكر المطبخ.";
        }
        catch (System.Text.Json.JsonException)
        {
            StatusText.Text = "استجابة تذاكر المطبخ من الخادم غير صحيحة.";
        }
    }
}