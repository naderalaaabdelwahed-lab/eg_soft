using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace EGPOS.Desktop.Pages;

public partial class TablesPage : Page
{
    private sealed class TableDto
    {
        public TableDto() { }
        public Guid Id { get; set; }
        public string TableNumber { get; set; } = string.Empty;
        public short Capacity { get; set; }
        public string Status { get; set; } = string.Empty;
        public Guid AreaId { get; set; }
        public string AreaName { get; set; } = string.Empty;
    }

    private readonly List<TableDto> _tables = [];

    public TablesPage()
    {
        InitializeComponent();
        _ = LoadTablesAsync();
    }

    private async Task LoadTablesAsync()
    {
        try
        {
            var result = await ApiSession.GetFromJsonAsync<List<TableDto>>("api/dining/tables");
            _tables.Clear();
            if (result is not null) _tables.AddRange(result);
            RenderTables();
        }
        catch (HttpRequestException)
        {
            ShowLoadError("تعذر تحميل الطاولات. تحقق من اتصال الخادم وصلاحية إدارة الصالة.");
        }
        catch (TaskCanceledException)
        {
            ShowLoadError("انتهت مهلة تحميل الطاولات.");
        }
        catch (System.Text.Json.JsonException)
        {
            ShowLoadError("استجابة الطاولات من الخادم غير صحيحة.");
        }
    }

    private void ShowLoadError(string message)
    {
        TablesGrid.Children.Clear();
        TablesGrid.Children.Add(new TextBlock
        {
            Text = message,
            Foreground = new SolidColorBrush(Color.FromRgb(195, 68, 68)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(16),
            VerticalAlignment = VerticalAlignment.Center
        });
        SummaryTablesCount.Text = "—";
        AvailableTablesText.Text = "متاحة: —";
        OccupiedTablesText.Text = "مشغولة: —";
    }

    private void RenderTables()
    {
        SummaryTablesCount.Text = _tables.Count.ToString();
        var available = _tables.Count(t => string.Equals(t.Status, "available", StringComparison.OrdinalIgnoreCase));
        var occupied = _tables.Count(t => string.Equals(t.Status, "occupied", StringComparison.OrdinalIgnoreCase));
        AvailableTablesText.Text = $"متاحة: {available}";
        OccupiedTablesText.Text = $"مشغولة: {occupied}";

        TablesGrid.Children.Clear();
        TablesGrid.Columns = Math.Clamp((int)Math.Ceiling(Math.Sqrt(Math.Max(1, _tables.Count) * 1.45)), 3, 8);
        if (_tables.Count == 0)
        {
            TablesGrid.Children.Add(new TextBlock
            {
                Text = "لا توجد طاولات نشطة في الفرع المحدد.",
                Foreground = new SolidColorBrush(Color.FromRgb(123, 135, 155)),
                Margin = new Thickness(16),
                VerticalAlignment = VerticalAlignment.Center
            });
            return;
        }

        foreach (var table in _tables)
        {
            var statusText = table.Status switch
            {
                "available" => "متاحة",
                "occupied" => "مشغولة",
                "reserved" => "محجوزة",
                _ => table.Status
            };
            var statusColor = table.Status switch
            {
                "available" => Color.FromRgb(22, 163, 106),
                "occupied" => Color.FromRgb(217, 119, 6),
                "reserved" => Color.FromRgb(36, 87, 197),
                _ => Color.FromRgb(123, 135, 155)
            };

            var content = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            content.Children.Add(new TextBlock
            {
                Text = $"طاولة {table.TableNumber}",
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(23, 36, 59)),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            content.Children.Add(new TextBlock
            {
                Text = statusText,
                FontSize = 11,
                Foreground = new SolidColorBrush(statusColor),
                Margin = new Thickness(0, 6, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            });

            var card = new Button
            {
                Style = (Style)FindResource("TableCard"),
                Content = content,
                Tag = table
            };
            card.Click += Table_Click;
            TablesGrid.Children.Add(card);
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = LoadTablesAsync();\n\n    private void Table_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: TableDto table }) return;
        var statusText = table.Status switch
        {
            "available" => "متاحة",
            "occupied" => "مشغولة",
            "reserved" => "محجوزة",
            _ => table.Status
        };
        SelectedTableTitle.Text =
            $"الطاولة {table.TableNumber} — {statusText}\nالمنطقة: {table.AreaName}\nالسعة: {table.Capacity} أفراد";
    }
}
