using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EGPOS.Desktop.Theme;

namespace EGPOS.Desktop.Pages;

/// <summary>
/// Moves items from one table's order to a free table. The cashier picks the items
/// and quantities first, presses نقل, and only then chooses the destination table.
/// </summary>
public partial class TransferPage : Page
{
    private sealed class OrderItemDto
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public decimal Quantity { get; set; }
        public decimal Price { get; set; }
    }

    private sealed class OrderDto
    {
        public Guid Id { get; set; }
        public long Number { get; set; }
        public string OrderType { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string TableNumber { get; set; } = string.Empty;
        public decimal Total { get; set; }
        public List<OrderItemDto> Items { get; set; } = [];
    }

    private sealed class TableDto
    {
        public Guid Id { get; set; }
        public string TableNumber { get; set; } = string.Empty;
        public short Capacity { get; set; }
        public string Status { get; set; } = string.Empty;
        public string AreaName { get; set; } = string.Empty;
    }

    private readonly string? _sourceTableNumber;
    private readonly List<TableDto> _tables = [];
    private readonly List<string> _openTableNumbers = [];
    private readonly Dictionary<Guid, decimal> _moved = [];
    private readonly Dictionary<Guid, decimal> _picked = [];
    private OrderDto? _order;
    private bool _busy;

    public TransferPage() : this(null) { }

    public TransferPage(string? sourceTableNumber)
    {
        InitializeComponent();
        _sourceTableNumber = sourceTableNumber;
        Loaded += (_, _) => _ = LoadAsync();
    }

    // ------------------------------------------------------------------
    // Loading
    // ------------------------------------------------------------------
    private async Task LoadAsync()
    {
        if (string.IsNullOrWhiteSpace(_sourceTableNumber))
        {
            SourceTitle.Text = "مفيش طاولة محددة";
            SourceSubtitle.Text = "ارجع للصالة، اختار طاولة فيها طلب، وبعدين اضغط «نقل صنف».";
            SetTransferEnabled(false);
            return;
        }

        try
        {
            var ordersTask = ApiSession.GetFromJsonAsync<List<OrderDto>>("api/pos/orders");
            var tablesTask = ApiSession.GetFromJsonAsync<List<TableDto>>("api/dining/tables");
            await Task.WhenAll(ordersTask, tablesTask);

            _tables.Clear();
            _tables.AddRange(tablesTask.Result ?? []);
            _openTableNumbers.Clear();

            var orders = ordersTask.Result ?? [];
            foreach (var order in orders.Where(o => IsOpen(o.Status) && !string.IsNullOrWhiteSpace(o.TableNumber)))
                _openTableNumbers.Add(order.TableNumber);

            _order = orders.FirstOrDefault(o =>
                IsOpen(o.Status) &&
                string.Equals(o.TableNumber, _sourceTableNumber, StringComparison.OrdinalIgnoreCase));

            if (_order is null)
            {
                SourceTitle.Text = $"طلب الطاولة {_sourceTableNumber}";
                SourceSubtitle.Text = "مفيش طلب مفتوح على الطاولة دي.";
                SourceItemsPanel.Children.Add(new TextBlock
                {
                    Text = "الطاولة مفيهاش طلب مفتوح، فمفيش حاجة تتنقل منها.",
                    Foreground = Palette.TextMuted,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(6, 18, 6, 18)
                });
                SetTransferEnabled(false);
                return;
            }

            OrderNumberText.Text = $"#{_order.Number:0000}";
            HeaderSubText.Text = $"من الطاولة {_order.TableNumber} — {_order.Items.Count} أصناف";
            RenderSource();
            RenderTray();
            UpdateSummary();
            SetStep(1);
        }
        catch (HttpRequestException)
        {
            ShowLoadError("تعذر تحميل الطلب. تأكد إن الخادم شغال.");
        }
        catch (TaskCanceledException)
        {
            ShowLoadError("انتهت مهلة تحميل الطلب.");
        }
        catch (JsonException)
        {
            ShowLoadError("استجابة الطلب من الخادم غير صحيحة.");
        }
    }

    private void ShowLoadError(string message)
    {
        SourceItemsPanel.Children.Clear();
        SourceItemsPanel.Children.Add(new TextBlock
        {
            Text = message,
            Foreground = Palette.Danger,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(6, 18, 6, 18)
        });
        SetTransferEnabled(false);
    }

    // ------------------------------------------------------------------
    // Source order
    // ------------------------------------------------------------------
    private void RenderSource()
    {
        SourceItemsPanel.Children.Clear();
        if (_order is null) return;

        SourceTitle.Text = $"طلب الطاولة {_order.TableNumber}";
        SourceSubtitle.Text = $"{(_order.OrderType == "dine_in" ? "صالة" : _order.OrderType)} — {_order.Items.Count} أصناف في الطلب";
        SourceStatusText.Text = "مفتوح";

        if (_order.Items.Count == 0)
        {
            SourceItemsPanel.Children.Add(new TextBlock
            {
                Text = "كل الأصناف اتنقلت من الطاولة دي.",
                Foreground = Palette.TextMuted,
                Margin = new Thickness(6, 18, 6, 18)
            });
            return;
        }

        foreach (var item in _order.Items)
            SourceItemsPanel.Children.Add(BuildItemRow(item));
    }

    private Border BuildItemRow(OrderItemDto item)
    {
        var movedQty = _moved.GetValueOrDefault(item.Id);
        var remaining = Math.Max(0m, item.Quantity - movedQty);

        var row = new Border
        {
            Background = remaining > 0 ? Palette.SurfaceAlt : Brushes.Transparent,
            BorderBrush = Palette.BorderSoft,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(10, 9, 10, 9),
            Margin = new Thickness(0, 0, 0, 6),
            Opacity = remaining > 0 ? 1 : 0.6
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });

        // name + transfer badge
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal };
        nameRow.Children.Add(new TextBlock
        {
            Text = item.Name,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = remaining > 0 ? Palette.TextPrimary : Palette.TextMuted,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (movedQty > 0)
        {
            var badge = new Border
            {
                CornerRadius = new CornerRadius(20),
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                BorderThickness = new Thickness(1),
                Background = remaining > 0 ? Palette.AccentSoft : Brushes.Transparent,
                BorderBrush = remaining > 0 ? new SolidColorBrush(Color.FromRgb(0x1E, 0x5A, 0x47)) : Palette.BorderStrong
            };
            badge.Child = new TextBlock
            {
                Text = remaining > 0 ? $"اتنقل {movedQty:0.##}" : "اتنقل بالكامل",
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = remaining > 0 ? Palette.Accent : Palette.TextMuted
            };
            nameRow.Children.Add(badge);
        }
        info.Children.Add(nameRow);
        if (movedQty > 0)
            info.Children.Add(new TextBlock
            {
                Text = $"من {item.Quantity:0.##} في الطلب الأصلي",
                FontSize = 10.5,
                Foreground = Palette.TextMuted,
                Margin = new Thickness(0, 3, 0, 0)
            });
        Grid.SetColumn(info, 0);
        grid.Children.Add(info);

        // unit price
        var price = new TextBlock
        {
            Text = item.Price.ToString("N2"),
            FontSize = 12,
            Foreground = Palette.TextSecondary,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(price, 1);
        grid.Children.Add(price);

        // quantity stepper
        if (remaining > 0)
        {
            var pick = Math.Clamp(_picked.GetValueOrDefault(item.Id, 1m), 1m, remaining);
            _picked[item.Id] = pick;

            var stepper = new Border
            {
                Background = Palette.InputBg,
                BorderBrush = Palette.BorderStrong,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Height = 32,
                Width = 104,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var inner = new Grid();
            inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });

            var minus = new Button
            {
                Content = "−",
                Style = (Style)FindResource("CounterButton"),
                Width = 24,
                Height = 24,
                FontSize = 14,
                Margin = new Thickness(2)
            };
            minus.Click += (_, _) => ChangePick(item, -1);

            var quantityText = new TextBlock
            {
                Text = pick.ToString("0.##"),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = Palette.TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var plus = new Button
            {
                Content = "+",
                Style = (Style)FindResource("CounterButton"),
                Width = 24,
                Height = 24,
                FontSize = 14,
                Margin = new Thickness(2)
            };
            plus.Click += (_, _) => ChangePick(item, 1);

            Grid.SetColumn(minus, 0);
            Grid.SetColumn(quantityText, 1);
            Grid.SetColumn(plus, 2);
            inner.Children.Add(minus);
            inner.Children.Add(quantityText);
            inner.Children.Add(plus);
            stepper.Child = inner;

            Grid.SetColumn(stepper, 2);
            grid.Children.Add(stepper);
        }
        else
        {
            var zero = new TextBlock
            {
                Text = "0",
                FontSize = 13,
                Foreground = Palette.TextMuted,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(zero, 2);
            grid.Children.Add(zero);
        }

        // line total
        var line = new TextBlock
        {
            Text = (remaining * item.Price).ToString("N2"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = remaining > 0 ? Palette.TextPrimary : Palette.TextMuted,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(line, 3);
        grid.Children.Add(line);

        // move / undo
        var action = new Button
        {
            Content = remaining > 0 ? "نقل" : "تراجع",
            Style = (Style)FindResource("GhostButton"),
            Height = 32,
            FontSize = 11.5,
            Padding = new Thickness(0),
            Foreground = remaining > 0 ? Palette.Accent : Palette.TextMuted,
            BorderBrush = remaining > 0 ? new SolidColorBrush(Color.FromRgb(0x1E, 0x5A, 0x47)) : Palette.BorderStrong
        };
        action.Click += (_, _) =>
        {
            if (remaining > 0) MoveToTray(item);
            else UndoMove(item);
        };
        Grid.SetColumn(action, 4);
        grid.Children.Add(action);

        row.Child = grid;
        return row;
    }

    private void ChangePick(OrderItemDto item, int delta)
    {
        var remaining = Math.Max(1m, item.Quantity - _moved.GetValueOrDefault(item.Id));
        var next = Math.Clamp(_picked.GetValueOrDefault(item.Id, 1m) + delta, 1m, remaining);
        _picked[item.Id] = next;
        RenderSource();
    }

    private void MoveToTray(OrderItemDto item)
    {
        var movedQty = _moved.GetValueOrDefault(item.Id);
        var remaining = Math.Max(0m, item.Quantity - movedQty);
        if (remaining <= 0) return;

        var pick = Math.Clamp(_picked.GetValueOrDefault(item.Id, 1m), 1m, remaining);
        _moved[item.Id] = movedQty + pick;
        _picked.Remove(item.Id);

        RenderSource();
        RenderTray();
        UpdateSummary();
        SetStep(2);
    }

    private void UndoMove(OrderItemDto item)
    {
        _moved.Remove(item.Id);
        _picked.Remove(item.Id);
        RenderSource();
        RenderTray();
        UpdateSummary();
        SetStep(_moved.Count > 0 ? 2 : 1);
    }

    // ------------------------------------------------------------------
    // Transferred area
    // ------------------------------------------------------------------
    private void RenderTray()
    {
        TransferItemsPanel.Children.Clear();
        var moved = _moved.Where(pair => pair.Value > 0).ToList();

        TrayStateText.Text = moved.Count == 0 ? "فاضية" : "جاهزة للنقل";
        TrayStateText.Foreground = moved.Count == 0 ? Palette.TextMuted : Palette.Accent;
        TrayStatePill.Background = moved.Count == 0 ? Palette.SurfaceAlt : Palette.AccentSoft;
        TrayStatePill.BorderBrush = moved.Count == 0 ? Palette.BorderSoft : new SolidColorBrush(Color.FromRgb(0x1E, 0x5A, 0x47));

        TrayCountText.Text = $"{moved.Count} أصناف — {moved.Sum(pair => pair.Value):0.##} وحدات";

        if (moved.Count == 0)
        {
            TransferItemsPanel.Children.Add(new Border
            {
                Background = Palette.SurfaceAlt,
                BorderBrush = Palette.BorderStrong,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14),
                Child = new TextBlock
                {
                    Text = "لسه مفيش أصناف مختارة — دوس «نقل» على أي صنف في الطلب، وظبط العدد من − و + قبل ما تنقل.",
                    FontSize = 11,
                    Foreground = Palette.TextMuted,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center
                }
            });
            return;
        }

        foreach (var (itemId, quantity) in moved)
        {
            var item = _order?.Items.FirstOrDefault(i => i.Id == itemId);
            if (item is null) continue;
            TransferItemsPanel.Children.Add(BuildTrayRow(item, quantity));
        }
    }

    private Border BuildTrayRow(OrderItemDto item, decimal quantity)
    {
        var row = new Border
        {
            Background = Palette.SurfaceAlt,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x1E, 0x5A, 0x47)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(11, 9, 11, 9),
            Margin = new Thickness(0, 0, 0, 6)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock
        {
            Text = item.Name,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Palette.TextPrimary
        });
        info.Children.Add(new TextBlock
        {
            Text = $"{quantity:0.##} × {item.Price:N2}",
            FontSize = 10.5,
            Foreground = Palette.Accent,
            Margin = new Thickness(0, 3, 0, 0)
        });
        grid.Children.Add(info);

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(new TextBlock
        {
            Text = (quantity * item.Price).ToString("N2"),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Palette.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        });
        var remove = new Button
        {
            Content = "×",
            Style = (Style)FindResource("CounterButton"),
            Width = 22,
            Height = 22,
            FontSize = 12,
            Foreground = Palette.TextMuted
        };
        remove.Click += (_, _) => UndoMove(item);
        right.Children.Add(remove);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);

        row.Child = grid;
        return row;
    }

    private void UpdateSummary()
    {
        var movedValue = _moved.Sum(pair => pair.Value * PriceOf(pair.Key));
        var original = _order?.Total ?? 0m;
        var remaining = Math.Max(0m, original - movedValue);
        var remainingItems = _order?.Items.Count(item => item.Quantity - _moved.GetValueOrDefault(item.Id) > 0) ?? 0;

        MovedValueText.Text = $"{movedValue:N2} ج.م";
        RemainingTotalText.Text = $"{remaining:N2} ج.م";
        RemainingCountText.Text = remainingItems.ToString();
        OriginalTotalText.Text = $"{original:N2} ج.م";
        TrayRemainingText.Text = $"{remaining:N2} ج.م";
        TrayRemainingLabel.Text = _order is null ? "اللي هيفضل على الطاولة" : $"اللي هيفضل على الطاولة {_order.TableNumber}";

        if (_order is not null)
            MetaText.Text = $"الطلب: #{_order.Number:0000}\nالطاولة: {_order.TableNumber}\nالأصناف في الطلب: {_order.Items.Count}";

        SetTransferEnabled(_moved.Any(pair => pair.Value > 0) && _order is not null);
    }

    private decimal PriceOf(Guid itemId) => _order?.Items.FirstOrDefault(i => i.Id == itemId)?.Price ?? 0m;

    // ------------------------------------------------------------------
    // Destination picker
    // ------------------------------------------------------------------
    private void Transfer_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _order is null) return;
        if (!_moved.Any(pair => pair.Value > 0))
        {
            MessageBox.Show("اختار صنف وعدد الأول، وبعدين اضغط نقل.", "نقل الطلب", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        ShowPicker();
    }

    private void ShowPicker()
    {
        if (_order is null) return;

        var sourceTable = _order.TableNumber;
        var available = _tables
            .Where(table => table.Status.Equals("available", StringComparison.OrdinalIgnoreCase))
            .Where(table => !string.Equals(table.TableNumber, sourceTable, StringComparison.OrdinalIgnoreCase))
            .Where(table => !_openTableNumbers.Contains(table.TableNumber, StringComparer.OrdinalIgnoreCase))
            .ToList();

        TargetTablesPanel.Children.Clear();
        if (available.Count == 0)
        {
            TargetTablesPanel.Children.Add(new TextBlock
            {
                Text = "مفيش طاولات متاحة دلوقتي. اقفل طاولة فاضية أو ضيف طاولة من إدارة الصالة.",
                Foreground = Palette.Warning,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(6, 12, 6, 12)
            });
        }
        else
        {
            foreach (var table in available)
                TargetTablesPanel.Children.Add(BuildTargetCard(table));
        }

        PickerSourceText.Text = $"من الطاولة {sourceTable}";
        var movedCount = _moved.Count(pair => pair.Value > 0);
        var movedUnits = _moved.Sum(pair => pair.Value);
        var movedValue = _moved.Sum(pair => pair.Value * PriceOf(pair.Key));
        PickerSummaryText.Text = $"{movedCount} أصناف — {movedUnits:0.##} وحدات — {movedValue:N2} ج.م";

        TablePickerLayer.Visibility = Visibility.Visible;
        SetStep(3);
    }

    private Button BuildTargetCard(TableDto table)
    {
        var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(new TextBlock
        {
            Text = $"طاولة {table.TableNumber}",
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = Palette.TextPrimary,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        content.Children.Add(new TextBlock
        {
            Text = "متاحة",
            FontSize = 11,
            Foreground = Palette.Success,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0)
        });
        content.Children.Add(new TextBlock
        {
            Text = $"{table.Capacity} أفراد",
            FontSize = 10,
            Foreground = Palette.TextMuted,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0)
        });

        var card = new Button
        {
            Style = (Style)FindResource("TableTile"),
            Content = content,
            Tag = table,
            MinHeight = 92
        };
        card.Click += (_, _) => _ = ExecuteTransferAsync(table);
        return card;
    }

    private void ClosePicker_Click(object sender, RoutedEventArgs e)
    {
        TablePickerLayer.Visibility = Visibility.Collapsed;
        SetStep(2);
    }

    private async Task ExecuteTransferAsync(TableDto table)
    {
        if (_busy || _order is null) return;

        var items = _moved
            .Where(pair => pair.Value > 0)
            .Select(pair => new { orderItemId = pair.Key, quantity = pair.Value })
            .ToList();
        if (items.Count == 0) return;

        _busy = true;
        SetTransferEnabled(false);
        try
        {
            using var response = await ApiSession.Client.PostAsJsonAsync(
                $"api/pos/orders/{_order.Id}/transfer",
                new { targetTableId = table.Id, items });

            if (!response.IsSuccessStatusCode)
            {
                MessageBox.Show(await ReadMessageAsync(response), "نقل الطلب", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            TablePickerLayer.Visibility = Visibility.Collapsed;
            MessageBox.Show($"اتنقلت {items.Count} أصناف للطاولة {table.TableNumber}.", "تم النقل",
                MessageBoxButton.OK, MessageBoxImage.Information);
            GoBack();
        }
        catch (HttpRequestException)
        {
            MessageBox.Show("تعذر الاتصال بالخادم. النقل لم يتم.", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (TaskCanceledException)
        {
            MessageBox.Show("انتهت مهلة الاتصال بالخادم. النقل لم يتم.", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _busy = false;
            SetTransferEnabled(_moved.Any(pair => pair.Value > 0));
        }
    }

    private static async Task<string> ReadMessageAsync(HttpResponseMessage response)
    {
        try
        {
            var body = await response.Content.ReadAsStringAsync();
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.TryGetProperty("message", out var message) &&
                message.GetString() is { Length: > 0 } text)
                return text;
        }
        catch (JsonException)
        {
            // The body was not JSON; fall back to the generic message below.
        }
        return "فشل النقل. حاول تاني.";
    }

    // ------------------------------------------------------------------
    // Small helpers
    // ------------------------------------------------------------------
    private void ClearTray_Click(object sender, RoutedEventArgs e)
    {
        _moved.Clear();
        _picked.Clear();
        RenderSource();
        RenderTray();
        UpdateSummary();
        SetStep(1);
    }

    private void Back_Click(object sender, RoutedEventArgs e) => GoBack();

    private void GoBack()
    {
        if (NavigationService?.CanGoBack == true) NavigationService.GoBack();
        else NavigationService?.Navigate(new SalesPage());
    }

    private void SetTransferEnabled(bool enabled)
    {
        if (TransferButton is null) return;
        TransferButton.IsEnabled = enabled;
        TransferButton.Opacity = enabled ? 1 : 0.45;
    }

    private void SetStep(int step)
    {
        ApplyStep(StepOnePill, StepOneText, step == 1, "1  اختار الأصناف والكميات");
        ApplyStep(StepTwoPill, StepTwoText, step == 2, "2  اضغط نقل");
        ApplyStep(StepThreePill, StepThreeText, step == 3, "3  اختار الطاولة");
    }

    private void ApplyStep(Border pill, TextBlock text, bool active, string label)
    {
        pill.Style = (Style)FindResource(active ? "PillAccent" : "Pill");
        text.Text = label;
        text.Foreground = active ? Palette.Accent : Palette.TextMuted;
        text.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private static bool IsOpen(string status) =>
        status is "open" or "held" or "sent" or "preparing" or "ready";
}
