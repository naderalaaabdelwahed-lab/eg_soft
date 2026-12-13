using System.Globalization;
using System.Net.Http;
using System.Net.Http.Json;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;

namespace EGPOS.Desktop.Pages;

public partial class SalesPage
{
    private void RenderHallTables()
    {
        if (HallTablesGrid is null) return;
        HallTablesGrid.Children.Clear();
        HallStatusSummary.Text = $"الإجمالي {_diningTables.Count} | ضغطة واحدة للعرض، ضغطتان لفتح الطلب";
        HallTablesGrid.Columns = Math.Clamp((int)Math.Ceiling(Math.Sqrt(Math.Max(1, _diningTables.Count) * 1.25)), 3, 8);
        foreach (var table in _diningTables)
        {
            // A table is occupied only when an active order exists. The table.status
            // column can lag behind payment/closing, so it must not override order state.
            bool localOrder = GetActiveOrderForTable(table) is not null ||
                              (_selectedHallTable?.Id == table.Id && _cart.Count > 0);
            bool reserved = !localOrder && table.Status.Equals("reserved", StringComparison.OrdinalIgnoreCase);
            var status = localOrder ? "مشغولة" : reserved ? "محجوزة" : "متاحة";
            var bg = localOrder
                ? Color.FromRgb(255, 215, 220)
                : reserved ? Color.FromRgb(255, 239, 184) : Color.FromRgb(207, 244, 211);
            var cardContent = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            cardContent.Children.Add(new TextBlock { Text = "♧", FontSize = 24, HorizontalAlignment = HorizontalAlignment.Center });
            cardContent.Children.Add(new TextBlock { Text = $"طاولة {table.TableNumber}", FontSize = 16, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center });
            cardContent.Children.Add(new TextBlock
            {
                Text = table.AreaName,
                FontSize = 10,
                Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 180,
                Margin = new Thickness(0, 2, 0, 0)
            });
            cardContent.Children.Add(new TextBlock { Text = status, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0,3,0,0) });
            var card = new Button { Content = cardContent, Tag = table, Margin = new Thickness(5), Padding = new Thickness(8), MinHeight = 70, Background = new SolidColorBrush(bg), BorderBrush = _selectedHallTable?.Id == table.Id ? new SolidColorBrush(Color.FromRgb(36,87,197)) : new SolidColorBrush(Color.FromRgb(120,190,130)), BorderThickness = _selectedHallTable?.Id == table.Id ? new Thickness(3) : new Thickness(1), FontWeight = FontWeights.SemiBold };
            card.Click += HallTable_Click;
            card.PreviewMouseLeftButtonDown += HallTable_PreviewMouseLeftButtonDown;
            HallTablesGrid.Children.Add(card);
        }
        if (_selectedHallTable is null) { SelectedHallTableNumber.Text = "—"; HallOrderTitle.Text = "طلب الطاولة"; HallOrderHint.Text = "اختار طاولة لعرض الطلب"; HallPreviewPanel.Children.Clear(); HallPreviewTotal.Text = "إجمالي الطلب: 0.00 ج.م"; }
        else RenderHallPreview();
    }

    private List<CartItem> GetSavedHallOrderCart(TableSummaryDto table)
    {
        var order = GetActiveOrderForTable(table);
        if (order is null) return [];
        // Use the persisted product ID from order_items. Matching by display name can
        // silently produce Guid.Empty when a product was renamed or the menu is stale.
        return order.DatabaseItems.Select(item =>
            new CartItem(item.ProductId, item.Name, item.Price)
            {
                Quantity = Convert.ToInt32(item.Quantity),
                Note = item.Note ?? string.Empty
            }).ToList();
    }
    private void HallTable_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: TableSummaryDto table }) return;
        SaveSelectedTableCart();
        _selectedHallTable = table;
        _cart.Clear();
        if (_tableCarts.TryGetValue(table.Id, out var saved) && saved.Count > 0)
            _cart.AddRange(saved.Select(x => new CartItem(x.ProductId, x.Name, x.Price) { Quantity = x.Quantity, Note = x.Note }));
        else _cart.AddRange(GetSavedHallOrderCart(table));
        RenderHallTables();
    }

    private void HallTable_PreviewMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && sender is Button { Tag: TableSummaryDto table })
        {
            _selectedHallTable = table;
            OpenHallTableForOrder();
        }
    }

    private void OpenHallOrder_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedHallTable is null) { MessageBox.Show("اختار طاولة أولًا.", "الصالة", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        OpenHallTableForOrder();
    }

    private async void OpenHallTableForOrder()
    {
        if (_selectedHallTable is null) return;
        await LoadDatabaseOrdersAsync();
        // Fetch this table's active order directly from the API, independent of the general orders cache.
        await RefreshActiveHallOrderAsync(_selectedHallTable);
        var table = _diningTables.FirstOrDefault(t => t.Id == _selectedHallTable.Id) ?? _selectedHallTable;
        _selectedHallTable = table;
        _hallOrderEntry = true;
        _orderMode = "الصالة";
        _cart.Clear();
        if (_tableCarts.TryGetValue(table.Id, out var saved) && saved.Count > 0)
            _cart.AddRange(saved.Select(x => new CartItem(x.ProductId, x.Name, x.Price) { Quantity = x.Quantity, Note = x.Note }));
        else
            _cart.AddRange(GetSavedHallOrderCart(table));
        UpdateCart();
        UpdateOrderMode();
    }

    private void RenderHallPreview()
    {
        if (HallPreviewPanel is null) return;
        SelectedHallTableNumber.Text = _selectedHallTable?.TableNumber ?? "—";
        HallOrderTitle.Text = _selectedHallTable is null ? "طلب الطاولة" : $"طلب الطاولة رقم {_selectedHallTable.TableNumber}";
        HallOrderHint.Text = _selectedHallTable is null ? "اختار طاولة لعرض الطلب" : $"المنطقة: {_selectedHallTable.AreaName} — السعة: {_selectedHallTable.Capacity}";
        HallPreviewPanel.Children.Clear();
        List<CartItem> items = _selectedHallTable is null ? new List<CartItem>() :
            _tableCarts.TryGetValue(_selectedHallTable.Id, out var cart) && cart.Count > 0 ? cart : GetSavedHallOrderCart(_selectedHallTable);
        if (items.Count == 0)
        {
            HallPreviewPanel.Children.Add(new TextBlock { Text = "لا يوجد طلب محلي على هذه الطاولة. ضغطتان على الطاولة لبدء الطلب.", Foreground = new SolidColorBrush(Color.FromRgb(135,146,165)), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(12,25,12,25), TextWrapping = TextWrapping.Wrap });
        }
        else
        {
            var grid = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column, FlowDirection = FlowDirection.RightToLeft, Margin = new Thickness(0,4,0,0) };
            grid.Columns.Add(new DataGridTextColumn { Header = "الصنف", Binding = new System.Windows.Data.Binding("Name"), Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
            grid.Columns.Add(new DataGridTextColumn { Header = "الكمية", Binding = new System.Windows.Data.Binding("Quantity"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            grid.Columns.Add(new DataGridTextColumn { Header = "السعر", Binding = new System.Windows.Data.Binding("Price"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            grid.Columns.Add(new DataGridTextColumn { Header = "الإجمالي", Binding = new System.Windows.Data.Binding("LineTotal"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            grid.ItemsSource = items.Select(i => new { i.Name, i.Quantity, Price = i.Price.ToString("N2"), LineTotal = (i.Price * i.Quantity).ToString("N2") }).ToList();
            HallPreviewPanel.Children.Add(grid);
        }
        var total = items.Sum(i => i.Price * i.Quantity);
        HallPreviewTotal.Text = $"إجمالي الطلب: {total:N2} ج.م";
    }

    private void BackToHall_Click(object sender, RoutedEventArgs e)
    {
        SaveSelectedTableCart();
        _hallOrderEntry = false;
        UpdateOrderMode();
    }

    private void HallCash_Click(object sender, RoutedEventArgs e) => HallAction_Click(sender, e);

    private async Task<bool> RefreshActiveHallOrderAsync(TableSummaryDto table)
    {
        try
        {
            using var response = await ApiSession.Client.GetAsync($"api/pos/tables/{table.Id}/active-order");
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                var staleOrder = _orders.FirstOrDefault(o => o.TableId == table.Id && o.Type == "صالة");
                if (staleOrder is not null) _orders.Remove(staleOrder);
                UpdateOpenTablesAmount();
                return false;
            }
            response.EnsureSuccessStatusCode();
            var order = await response.Content.ReadFromJsonAsync<DbOrderDto>();
            if (order is null) return false;
            var staleOrder = _orders.FirstOrDefault(o => o.TableId == table.Id && o.Type == "صالة");
            if (staleOrder is not null) _orders.Remove(staleOrder);
            _orders.Add(new OrderListRow
            {
                Number = $"#{order.Number:0000}", OrderId = order.Id, TableId = order.TableId, Type = "صالة",
                Customer = $"طاولة {order.TableNumber}", Total = order.Total.ToString("N2") + " ج.م",
                TotalAmount = order.Total, SubtotalAmount = order.Subtotal, ReceivedAmount = order.ReceivedAmount,
                ChangeAmount = order.ChangeAmount, Subtotal = order.Subtotal.ToString("N2") + " ج.م",
                DiscountText = order.Discount.ToString("N2") + " ج.م", ReceivedText = order.ReceivedAmount.ToString("N2") + " ج.م",
                ChangeText = order.ChangeAmount.ToString("N2") + " ج.م", DateText = order.CreatedAt.ToLocalTime().ToString("dd/MM/yyyy"),
                TimeText = order.CreatedAt.ToLocalTime().ToString("hh:mm tt"), Status = order.Status, Discount = order.Discount,
                DeliveryFee = order.DeliveryFee, Payment = "—",
                Items = order.Items.Select(i => (i.Name, Convert.ToInt32(i.Quantity), i.Price, i.Note)).ToList(),
                DatabaseItems = order.Items, Notes = order.Notes, CreatedAt = order.CreatedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm"),
                CreatedAtLocal = order.CreatedAt.ToLocalTime()
            });
            UpdateOpenTablesAmount();
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show("تعذر تحميل طلب الطاولة مباشرة من قاعدة البيانات: " + ex.Message, "الصالة", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private OrderListRow? GetActiveOrderForTable(TableSummaryDto table) =>
        _orders.FirstOrDefault(o => o.TableId == table.Id && o.Type == "صالة" &&
            (o.Status == "open" || o.Status == "held" || o.Status == "sent" || o.Status == "preparing" || o.Status == "ready"));

    private List<CartItem> GetCurrentTableItems(TableSummaryDto table)
    {
        if (_tableCarts.TryGetValue(table.Id, out var local) && local.Count > 0)
            return local.Select(x => new CartItem(x.ProductId, x.Name, x.Price) { Quantity = x.Quantity }).ToList();
        return GetSavedHallOrderCart(table);
    }

    private async Task<bool> CloseTableOrderAsync(bool assumePaid, decimal received)
    {
        if (_selectedHallTable is null) return false;
        try
        {
            // Re-fetch immediately before closing as well; the order may have been
            // saved or updated after the page last refreshed its order collection.
            await RefreshActiveHallOrderAsync(_selectedHallTable);
            var order = GetActiveOrderForTable(_selectedHallTable);
            if (order?.OrderId is null)
            {
                MessageBox.Show("لم يتم العثور على طلب مفتوح محفوظ لهذه الطاولة. لم يتم تنفيذ السداد.", "السداد", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            var response = await ApiSession.Client.PostAsJsonAsync($"api/pos/orders/{order.OrderId}/close",
                new { assumePaid, receivedAmount = received, paymentMethod = "cash" });
            if (!response.IsSuccessStatusCode)
            {
                var message = await response.Content.ReadAsStringAsync();
                MessageBox.Show("تعذر إغلاق الطلب: " + message);
                return false;
            }
            _tableCarts.Remove(_selectedHallTable.Id);
            _cart.Clear(); _discountAmount = 0; _discountInputValue = 0;
            await LoadDatabaseOrdersAsync(); await RefreshTablesCountAsync(); RenderHallTables();
            return true;
        }
        catch (Exception ex) { MessageBox.Show("تعذر الاتصال بالخادم: " + ex.Message); return false; }
    }

    private Window CreateHallActionDialog(string title, UIElement content, double width, double height)
    {
        var workAreaHeight = SystemParameters.WorkArea.Height;
        var maxDialogHeight = Math.Max(360, workAreaHeight * 0.88);
        var card = new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(22),
            Child = content,
            BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
            BorderThickness = new Thickness(1)
        };
        var scroll = new ScrollViewer
        {
            Content = card,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = maxDialogHeight - 55
        };
        return new Window
        {
            Title = title,
            Width = width,
            MinWidth = Math.Min(width, SystemParameters.WorkArea.Width * 0.85),
            MaxWidth = Math.Min(width, SystemParameters.WorkArea.Width * 0.92),
            SizeToContent = SizeToContent.Height,
            MaxHeight = maxDialogHeight,
            Owner = Window.GetWindow(this),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            WindowStyle = WindowStyle.SingleBorderWindow,
            ResizeMode = ResizeMode.CanResize,
            ShowInTaskbar = false,
            Background = new SolidColorBrush(Color.FromRgb(242, 245, 250)),
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 14,
            Content = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(242, 245, 250)),
                Padding = new Thickness(14),
                Child = scroll
            }
        };
    }

    private Button CreateHallDialogButton(string text, bool primary = true)
    {
        var button = new Button
        {
            Content = text,
            MinWidth = 112,
            MinHeight = 40,
            Padding = new Thickness(18, 8, 18, 8),
            Margin = new Thickness(6, 12, 0, 0),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Cursor = System.Windows.Input.Cursors.Hand,
            Background = primary ? new SolidColorBrush(Color.FromRgb(36, 87, 197)) : new SolidColorBrush(Color.FromRgb(241, 245, 249)),
            Foreground = primary ? Brushes.White : new SolidColorBrush(Color.FromRgb(51, 65, 85)),
            BorderBrush = primary ? new SolidColorBrush(Color.FromRgb(36, 87, 197)) : new SolidColorBrush(Color.FromRgb(203, 213, 225)),
            BorderThickness = new Thickness(1)
        };
        button.Template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
            "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type Button}'><Border x:Name='Bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='8' Padding='{TemplateBinding Padding}'><ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' RecognizesAccessKey='True' TextElement.Foreground='{TemplateBinding Foreground}' TextElement.FontWeight='{TemplateBinding FontWeight}'/></Border><ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Opacity' Value='0.9'/></Trigger><Trigger Property='IsPressed' Value='True'><Setter TargetName='Bd' Property='Opacity' Value='0.78'/></Trigger><Trigger Property='IsEnabled' Value='False'><Setter TargetName='Bd' Property='Opacity' Value='0.45'/></Trigger></ControlTemplate.Triggers></ControlTemplate>");
        return button;
    }

    private TableSummaryDto? SelectHallTableDialog(string title, string instruction, IEnumerable<TableSummaryDto> sourceTables, Func<TableSummaryDto, bool>? canSelect = null)
    {
        var tables = sourceTables.ToList();
        if (tables.Count == 0) return null;

        TableSummaryDto? selected = null;
        var cards = new List<(Button Button, TableSummaryDto Table)>();
        var grid = new UniformGrid { Columns = 4, Margin = new Thickness(2) };
        foreach (var table in tables)
        {
            var active = GetActiveOrderForTable(table) is not null;
            var selectable = canSelect?.Invoke(table) ?? true;
            var statusText = active ? "مشغولة" : table.Status == "reserved" ? "محجوزة" : "متاحة";
            var background = !selectable
                ? Color.FromRgb(241, 243, 246)
                : active
                    ? Color.FromRgb(255, 231, 233)
                    : table.Status == "reserved" ? Color.FromRgb(255, 246, 218) : Color.FromRgb(225, 244, 231);
            var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(new TextBlock { Text = "♧", FontSize = 25, HorizontalAlignment = HorizontalAlignment.Center });
            content.Children.Add(new TextBlock { Text = $"طاولة {table.TableNumber}", FontSize = 16, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center });
            content.Children.Add(new TextBlock { Text = table.AreaName, FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)), HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            content.Children.Add(new TextBlock { Text = statusText, FontSize = 12, Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Center });
            var card = new Button
            {
                Content = content,
                Margin = new Thickness(7),
                Padding = new Thickness(10),
                MinHeight = 118,
                Background = new SolidColorBrush(background),
                BorderBrush = new SolidColorBrush(selectable ? Color.FromRgb(203, 213, 225) : Color.FromRgb(226, 232, 240)),
                BorderThickness = new Thickness(1),
                Cursor = selectable ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.No,
                IsEnabled = selectable,
                Opacity = selectable ? 1.0 : 0.72,
                FontWeight = FontWeights.Normal
            };
            card.Click += (_, _) =>
            {
                if (!selectable) return;
                selected = table;
                foreach (var entry in cards)
                    entry.Button.BorderThickness = new Thickness(1);
                card.BorderBrush = new SolidColorBrush(Color.FromRgb(36, 87, 197));
                card.BorderThickness = new Thickness(3);
            };
            cards.Add((card, table));
            grid.Children.Add(card);
        }

        var host = new StackPanel();
        host.Children.Add(new TextBlock { Text = instruction, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)), Margin = new Thickness(4, 0, 4, 14), TextWrapping = TextWrapping.Wrap });
        host.Children.Add(new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 430 });
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        var confirm = CreateHallDialogButton("تأكيد الاختيار");
        var cancel = CreateHallDialogButton("إلغاء", false);
        confirm.IsEnabled = false;
        footer.Children.Add(confirm);
        footer.Children.Add(cancel);
        host.Children.Add(footer);
        var dialog = CreateHallActionDialog(title, host, 720, 650);
        foreach (var entry in cards)
            entry.Button.Click += (_, _) => confirm.IsEnabled = true;
        confirm.Click += (_, _) => { if (selected is not null) dialog.DialogResult = true; };
        cancel.Click += (_, _) => dialog.DialogResult = false;
        return dialog.ShowDialog() == true ? selected : null;
    }

    private async Task TransferSelectedItemsAsync()
    {
        if (_selectedHallTable is null) return;
        var sourceOrder = GetActiveOrderForTable(_selectedHallTable);
        if (sourceOrder?.OrderId is null) { MessageBox.Show("لا يوجد طلب مفتوح على الطاولة الحالية."); return; }
        var items = GetCurrentTableItems(_selectedHallTable);
        if (items.Count == 0) { MessageBox.Show("الفاتورة لا تحتوي أصنافًا."); return; }

        var quantities = items.ToDictionary(item => item, _ => 0);
        var summaryPanel = new StackPanel();
        var totalSelected = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(36,87,197)), Margin = new Thickness(4,8,4,8) };
        void RefreshSummary()
        {
            summaryPanel.Children.Clear();
            var chosen = quantities.Where(x => x.Value > 0).ToList();
            totalSelected.Text = chosen.Count == 0 ? "لم يتم اختيار أصناف للنقل بعد" : $"الأصناف المختارة: {chosen.Count} — إجمالي الكمية: {chosen.Sum(x => x.Value)}";
            if (chosen.Count == 0)
            {
                summaryPanel.Children.Add(new TextBlock { Text = "الأصناف التي تختارها ستظهر هنا. الطاولات لن تظهر إلا بعد الضغط على «نقل».", Foreground = new SolidColorBrush(Color.FromRgb(100,116,139)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8) });
                return;
            }
            foreach (var pair in chosen)
            {
                var row = new Grid { Margin = new Thickness(4,3,4,3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1,GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var label = new TextBlock { Text = $"{pair.Value} × {pair.Key.Name}", FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
                var remove = CreateHallDialogButton("إزالة", false); remove.MinWidth = 72; remove.MinHeight = 30; remove.Margin = new Thickness(8,0,0,0);
                remove.Click += (_,_) => { quantities[pair.Key] = 0; RefreshSummary(); };
                Grid.SetColumn(label,0); Grid.SetColumn(remove,1); row.Children.Add(label); row.Children.Add(remove); summaryPanel.Children.Add(row);
            }
        }

        var list = new StackPanel();
        foreach (var item in items)
        {
            var row = new Grid { Margin = new Thickness(4,5,4,5), Background = new SolidColorBrush(Color.FromRgb(248,250,253)) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1,GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12,8,8,8) };
            details.Children.Add(new TextBlock { Text = item.Name, FontSize = 16, FontWeight = FontWeights.SemiBold });
            details.Children.Add(new TextBlock { Text = $"الموجود: {item.Quantity} | سعر الوحدة: {item.Price:N2} ج.م", FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(100,116,139)) });
            var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8) };
            var minus = CreateHallDialogButton("−", false); minus.MinWidth = 42; minus.Margin = new Thickness(3); minus.FontSize = 19;
            var amount = new TextBlock { Text = "0", Width = 34, FontSize = 18, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var plus = CreateHallDialogButton("+"); plus.MinWidth = 42; plus.Margin = new Thickness(3); plus.FontSize = 19;
            minus.Click += (_,_) => { if (quantities[item] > 0) quantities[item]--; amount.Text = quantities[item].ToString(); RefreshSummary(); };
            plus.Click += (_,_) => { if (quantities[item] < item.Quantity) quantities[item]++; amount.Text = quantities[item].ToString(); RefreshSummary(); };
            controls.Children.Add(minus); controls.Children.Add(amount); controls.Children.Add(plus);
            Grid.SetColumn(details,0); Grid.SetColumn(controls,1); row.Children.Add(details); row.Children.Add(controls); list.Children.Add(row);
        }

        var content = new StackPanel { Margin = new Thickness(4) };
        content.Children.Add(new TextBlock { Text = $"الطلب الحالي — طاولة {_selectedHallTable.TableNumber} ({_selectedHallTable.AreaName})", FontSize = 18, FontWeight = FontWeights.Bold, Margin = new Thickness(4,0,4,12) });
        content.Children.Add(new TextBlock { Text = "حدد الكمية المطلوب نقلها من كل صنف. الكمية المتبقية ستظل في الطلب الحالي.", FontSize = 13, Foreground = new SolidColorBrush(Color.FromRgb(100,116,139)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4,0,4,8) });
        content.Children.Add(new ScrollViewer { Content = list, MaxHeight = 250, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        content.Children.Add(new TextBlock { Text = "الأصناف المختارة للنقل", FontSize = 16, FontWeight = FontWeights.Bold, Margin = new Thickness(4,12,4,4) });
        content.Children.Add(totalSelected);
        content.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(248,250,253)), BorderBrush = new SolidColorBrush(Color.FromRgb(226,232,240)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(8), Child = summaryPanel });
        RefreshSummary();

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        var move = CreateHallDialogButton("نقل"); var cancel = CreateHallDialogButton("إلغاء", false);
        move.MinWidth = 130; cancel.MinWidth = 100; footer.Children.Add(move); footer.Children.Add(cancel); content.Children.Add(footer);
        var selectionDialog = CreateHallActionDialog("نقل أصناف من الطلب", content, 760, 700);
        move.Click += (_,_) => { if (quantities.Values.All(q => q == 0)) { MessageBox.Show("اختار كمية صنف واحد على الأقل."); return; } selectionDialog.DialogResult = true; };
        cancel.Click += (_,_) => selectionDialog.DialogResult = false;
        if (selectionDialog.ShowDialog() != true) return;

        // Destination tables are intentionally shown only after pressing the Move button.
        var target = SelectHallTableDialog("اختيار الطاولة المستقبلة", "اختار الطاولة التي ستُنقل إليها الأصناف المحددة ثم اضغط تأكيد الاختيار.", _diningTables.Where(t => t.Id != _selectedHallTable.Id));
        if (target is null) return;
        var chosenForTransfer = quantities.Where(x => x.Value > 0).ToList();
        var selectedItems = chosenForTransfer.Select(x => new { productId = x.Key.ProductId, quantity = x.Value }).ToList();

        // Transfer confirmation uses an itemized table, matching the delete confirmation layout.
        var review = new StackPanel { Margin = new Thickness(6) };
        review.Children.Add(new TextBlock
        {
            Text = $"مراجعة نقل الأصناف — من طاولة {_selectedHallTable.TableNumber} إلى طاولة {target.TableNumber}",
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
            Margin = new Thickness(4, 0, 4, 12)
        });
        review.Children.Add(new TextBlock
        {
            Text = $"المنطقة المستقبلة: {target.AreaName}",
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
            Margin = new Thickness(4, 0, 4, 10)
        });
        var transferGrid = new Grid();
        transferGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        transferGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.8, GridUnitType.Star) });
        transferGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
        transferGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
        var headers = new[] { "الصنف", "الكمية", "سعر الوحدة", "الإجمالي" };
        transferGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var col = 0; col < headers.Length; col++)
        {
            var cell = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(235, 242, 255)),
                Padding = new Thickness(9),
                Child = new TextBlock { Text = headers[col], FontWeight = FontWeights.Bold, FontSize = 13, Foreground = new SolidColorBrush(Color.FromRgb(36, 87, 197)), TextAlignment = TextAlignment.Center }
            };
            Grid.SetRow(cell, 0); Grid.SetColumn(cell, col); transferGrid.Children.Add(cell);
        }
        decimal transferTotal = 0m;
        for (var index = 0; index < chosenForTransfer.Count; index++)
        {
            var pair = chosenForTransfer[index];
            var lineTotal = pair.Key.Price * pair.Value;
            transferTotal += lineTotal;
            transferGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var values = new[] { pair.Key.Name, pair.Value.ToString(), pair.Key.Price.ToString("N2") + " ج.م", lineTotal.ToString("N2") + " ج.م" };
            for (var col = 0; col < values.Length; col++)
            {
                var cell = new Border
                {
                    BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                    BorderThickness = new Thickness(0, 0, 1, 1),
                    Background = index % 2 == 0 ? Brushes.White : new SolidColorBrush(Color.FromRgb(248, 250, 253)),
                    Padding = new Thickness(9),
                    Child = new TextBlock { Text = values[col], FontSize = 13, Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)), TextAlignment = col == 0 ? TextAlignment.Right : TextAlignment.Center, TextWrapping = TextWrapping.Wrap }
                };
                Grid.SetRow(cell, index + 1); Grid.SetColumn(cell, col); transferGrid.Children.Add(cell);
            }
        }
        review.Children.Add(new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = new ScrollViewer { Content = transferGrid, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }
        });
        review.Children.Add(new TextBlock
        {
            Text = $"إجمالي قيمة الأصناف المنقولة: {transferTotal:N2} ج.م",
            FontSize = 16,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(36, 87, 197)),
            Margin = new Thickness(4, 12, 4, 8)
        });
        var transferFooter = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var confirmTransfer = CreateHallDialogButton("تأكيد النقل");
        var backTransfer = CreateHallDialogButton("رجوع", false);
        confirmTransfer.MinWidth = 155; confirmTransfer.MinHeight = 48;
        backTransfer.MinWidth = 120; backTransfer.MinHeight = 48;
        transferFooter.Children.Add(confirmTransfer); transferFooter.Children.Add(backTransfer);
        review.Children.Add(transferFooter);
        var transferReviewDialog = CreateHallActionDialog("تأكيد نقل الأصناف", review, 700, 520);
        confirmTransfer.Click += (_, _) => transferReviewDialog.DialogResult = true;
        backTransfer.Click += (_, _) => transferReviewDialog.DialogResult = false;
        if (transferReviewDialog.ShowDialog() != true) return;
        try
        {
            var response = await ApiSession.Client.PostAsJsonAsync($"api/pos/orders/{sourceOrder.OrderId}/items/move-batch", new { targetTableId = target.Id, items = selectedItems });
            if (!response.IsSuccessStatusCode) { MessageBox.Show("تعذر نقل الأصناف: " + await response.Content.ReadAsStringAsync()); return; }
            _tableCarts.Remove(_selectedHallTable.Id); await LoadDatabaseOrdersAsync(); await RefreshTablesCountAsync(); RenderHallTables();
            MessageBox.Show($"تم نقل الأصناف بنجاح إلى طاولة {target.TableNumber}.", "نقل الأصناف", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { MessageBox.Show("تعذر الاتصال بالخادم: " + ex.Message); }
    }

    private async Task CashPaymentAsync()
    {
        if (_selectedHallTable is null) return;

        // Never decide whether a table has an order from the possibly stale in-memory
        // list. Resolve the selected table's active order directly from the API first.
        await RefreshActiveHallOrderAsync(_selectedHallTable);
        var order = GetActiveOrderForTable(_selectedHallTable);
        if (order?.OrderId is null)
        {
            MessageBox.Show("لم يتم العثور على طلب مفتوح محفوظ لهذه الطاولة. حدّث بيانات الطاولة وحاول مرة أخرى.", "السداد", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var total = order.TotalAmount;

        var panel = new StackPanel { Margin = new Thickness(8) };
        panel.Children.Add(new TextBlock
        {
            Text = $"سداد فاتورة طاولة {_selectedHallTable.TableNumber}",
            FontSize = 19,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
            Margin = new Thickness(2, 0, 2, 16)
        });

        Border MakeAmountCard(string caption, string value, Color background, Color foreground)
        {
            var cardContent = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            cardContent.Children.Add(new TextBlock
            {
                Text = caption,
                FontSize = 14,
                Foreground = new SolidColorBrush(foreground),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            cardContent.Children.Add(new TextBlock
            {
                Text = value,
                FontSize = 25,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(foreground),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 0)
            });
            return new Border
            {
                Background = new SolidColorBrush(background),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14),
                Margin = new Thickness(0, 0, 0, 12),
                Child = cardContent
            };
        }

        panel.Children.Add(MakeAmountCard(
            "المبلغ المطلوب",
            $"{total:N2} ج.م",
            Color.FromRgb(235, 242, 255),
            Color.FromRgb(36, 87, 197)));

        panel.Children.Add(new TextBlock
        {
            Text = "المبلغ الذي دفعه العميل",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
            Margin = new Thickness(2, 2, 2, 6)
        });

        var amount = new TextBox
        {
            Text = "",
            Padding = new Thickness(12),
            FontSize = 22,
            Height = 54,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            FlowDirection = FlowDirection.LeftToRight
        };
        panel.Children.Add(amount);
        panel.Children.Add(new TextBlock
        {
            Text = "اترك الحقل فارغًا إذا دفع العميل المبلغ بالضبط.",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
            Margin = new Thickness(2, 5, 2, 14)
        });

        var changeCard = MakeAmountCard("الباقي للعميل", "0.00 ج.م",
            Color.FromRgb(232, 247, 238), Color.FromRgb(22, 115, 72));
        var changeValue = ((StackPanel)changeCard.Child).Children.OfType<TextBlock>().Last();
        void UpdateChange()
        {
            if (string.IsNullOrWhiteSpace(amount.Text))
            {
                changeValue.Text = "0.00 ج.م";
                changeValue.Foreground = new SolidColorBrush(Color.FromRgb(22, 115, 72));
                return;
            }
            if (decimal.TryParse(amount.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var paid) ||
                decimal.TryParse(amount.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out paid))
            {
                if (paid >= total)
                {
                    changeValue.Text = $"{(paid - total):N2} ج.م";
                    changeValue.Foreground = new SolidColorBrush(Color.FromRgb(22, 115, 72));
                }
                else
                {
                    changeValue.Text = $"المتبقي {total - paid:N2} ج.م";
                    changeValue.Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28));
                }
            }
            else
            {
                changeValue.Text = "أدخل مبلغًا صحيحًا";
                changeValue.Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28));
            }
        }
        amount.TextChanged += (_, _) => UpdateChange();
        panel.Children.Add(changeCard);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        var ok = CreateHallDialogButton("تأكيد السداد");
        var cancel = CreateHallDialogButton("إلغاء", false);
        ok.MinWidth = 175;
        ok.MinHeight = 48;
        cancel.MinWidth = 125;
        cancel.MinHeight = 48;
        footer.Children.Add(ok);
        footer.Children.Add(cancel);
        panel.Children.Add(footer);

        var dialog = CreateHallActionDialog("سداد نقدي", panel, 500, 610);
        ok.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(amount.Text))
            {
                dialog.DialogResult = true;
                return;
            }
            if ((!decimal.TryParse(amount.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var paid) &&
                 !decimal.TryParse(amount.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out paid)) || paid < total)
            {
                MessageBox.Show("المبلغ المستلم يجب أن يساوي المبلغ المطلوب أو يزيد عنه.");
                return;
            }
            dialog.DialogResult = true;
        };
        cancel.Click += (_, _) => dialog.DialogResult = false;

        if (dialog.ShowDialog() == true)
        {
            var received = total;
            if (!string.IsNullOrWhiteSpace(amount.Text))
            {
                if (!decimal.TryParse(amount.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out received) &&
                    !decimal.TryParse(amount.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out received))
                    return;
            }
            await CloseTableOrderAsync(false, received);
        }
    }

    private bool ShowHallConfirmation(string title, string message, string confirmText, bool danger = false)
    {
        var panel = new StackPanel { Margin = new Thickness(8) };
        panel.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 16,
            Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, 8, 4, 18)
        });
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var confirm = CreateHallDialogButton(confirmText);
        var cancel = CreateHallDialogButton("رجوع", false);
        if (danger)
        {
            confirm.Background = new SolidColorBrush(Color.FromRgb(185, 28, 28));
            confirm.BorderBrush = new SolidColorBrush(Color.FromRgb(185, 28, 28));
        }
        confirm.MinWidth = 140; confirm.MinHeight = 46;
        cancel.MinWidth = 110; cancel.MinHeight = 46;
        footer.Children.Add(confirm); footer.Children.Add(cancel);
        panel.Children.Add(footer);
        var dialog = CreateHallActionDialog(title, panel, 540, 320);
        confirm.Click += (_, _) => dialog.DialogResult = true;
        cancel.Click += (_, _) => dialog.DialogResult = false;
        return dialog.ShowDialog() == true;
    }

    private async void HallAction_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedHallTable is null) { MessageBox.Show("اختار طاولة أولًا.", "الصالة", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        var action = (sender as Button)?.Tag?.ToString() ?? "";
        if (action == "discount")
        {
            _cart.Clear(); _cart.AddRange(GetCurrentTableItems(_selectedHallTable));
            if (_cart.Count == 0) { MessageBox.Show("الطاولة لا تحتوي طلبًا."); return; }
            Discount_Click(sender, e);
            return;
        }
        if (action == "cash") { await CashPaymentAsync(); return; }
        if (action is "clear" or "finish")
        {
            var title = action == "clear" ? "إفراغ الطاولة" : "إنهاء الطاولة";
            var message = action == "clear"
                ? "سيتم إغلاق الطلب الحالي واعتباره مدفوعًا بالكامل، ثم تحرير الطاولة. هل تريد المتابعة؟"
                : "سيتم إنهاء الطلب وتحرير الطاولة باعتباره مدفوعًا بالكامل. هل تريد المتابعة؟";
            if (ShowHallConfirmation(title, message, "تأكيد الإنهاء", true))
                await CloseTableOrderAsync(true, 0);
            return;
        }
        if (action == "print")
        {
            // Always refresh persisted orders before printing; the table card can show
            // an occupied state from its table record while the local order cache is stale.
            await LoadDatabaseOrdersAsync();
            await RefreshActiveHallOrderAsync(_selectedHallTable);
            var row = GetActiveOrderForTable(_selectedHallTable);
            if (row is null)
            {
                await RefreshTablesCountAsync();
                RenderHallTables();
                MessageBox.Show("لم يتم العثور على طلب مفتوح محفوظ لهذه الطاولة. تم تحديث حالة الطاولة من قاعدة البيانات؛ راجع الطلبات بعد التحديث.", "الطباعة", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            PrintReceipt(row);
            return;
        }
        if (action == "move-table")
        {
            var order = GetActiveOrderForTable(_selectedHallTable);
            var free = _diningTables.Where(t => t.Id != _selectedHallTable.Id && t.Status == "available" && GetActiveOrderForTable(t) is null).ToList();
            if (order?.OrderId is null || free.Count == 0) { MessageBox.Show("يلزم وجود طلب على الطاولة الحالية وطاولة أخرى فارغة."); return; }
            var target = SelectHallTableDialog("نقل الطلب لطاولة أخرى", "اختار الطاولة الفارغة التي سيتم نقل الطلب إليها", free);
            if (target is not null)
            {
                if (!ShowHallConfirmation("تأكيد نقل الطلب",
                    $"سيتم نقل الطلب بالكامل من طاولة {_selectedHallTable.TableNumber} إلى طاولة {target.TableNumber} ({target.AreaName}). هل تريد المتابعة؟",
                    "تأكيد النقل")) return;
                var response = await ApiSession.Client.PostAsJsonAsync($"api/pos/orders/{order.OrderId}/move-table", new { targetTableId = target.Id });
                if (response.IsSuccessStatusCode) { await LoadDatabaseOrdersAsync(); await RefreshTablesCountAsync(); }
                else MessageBox.Show("تعذر نقل الطلب؛ تأكد أن الطاولة المستقبلة فارغة.");
            }
            return;
        }
        if (action == "merge")
        {
            var targetOrder = GetActiveOrderForTable(_selectedHallTable);
            if (targetOrder?.OrderId is null) { MessageBox.Show("لا يمكن الدمج إلا إذا كان على الطاولة الحالية طلب مفتوح."); return; }
            var mergeTables = _diningTables.Where(t => t.Id != _selectedHallTable.Id).ToList();
            var source = SelectHallTableDialog(
                "دمج الطاولات",
                "كل الطاولات ظاهرة. الطاولات المشغولة بلونها الطبيعي هي المتاحة للدمج، أما الطاولات غير المؤهلة فتظهر باهتة ولا يمكن اختيارها.",
                mergeTables,
                table => GetActiveOrderForTable(table) is not null);
            if (source is not null)
            {
                if (!ShowHallConfirmation("تأكيد دمج الطاولات",
                    $"سيتم دمج طلب طاولة {source.TableNumber} من منطقة {source.AreaName} في الطاولة الحالية. هل تريد المتابعة؟",
                    "تأكيد الدمج")) return;
                var response = await ApiSession.Client.PostAsJsonAsync("api/pos/orders/merge", new { targetTableId = _selectedHallTable.Id, sourceTableId = source.Id });
                if (response.IsSuccessStatusCode) { await LoadDatabaseOrdersAsync(); await RefreshTablesCountAsync(); }
                else MessageBox.Show("تعذر الدمج. يجب أن يكون على الطاولتين طلب مفتوح.");
            }
            return;
        }
        if (action == "move-item")
        {
            await TransferSelectedItemsAsync();
            return;
        }
        if (action == "delete-item")
        {
            var sourceOrder = GetActiveOrderForTable(_selectedHallTable);
            if (sourceOrder?.OrderId is null) { MessageBox.Show("لا يوجد طلب مفتوح على الطاولة الحالية."); return; }
            var items = GetCurrentTableItems(_selectedHallTable);
            if (items.Count == 0) { MessageBox.Show("الفاتورة لا تحتوي أصنافًا."); return; }

            var quantities = items.ToDictionary(item => item, _ => 0);
            var selectedPanel = new StackPanel();
            var selectedCount = new TextBlock
            {
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28)),
                Margin = new Thickness(4, 8, 4, 8)
            };
            void RefreshDeleteSelection()
            {
                selectedPanel.Children.Clear();
                var chosen = quantities.Where(x => x.Value > 0).ToList();
                selectedCount.Text = chosen.Count == 0
                    ? "لم يتم تحديد أصناف للحذف"
                    : $"الأصناف المحددة: {chosen.Count} — إجمالي الكمية: {chosen.Sum(x => x.Value)}";
                if (chosen.Count == 0)
                {
                    selectedPanel.Children.Add(new TextBlock
                    {
                        Text = "حدد الأصناف والكميات المطلوب حذفها، وستظهر هنا قبل التأكيد.",
                        FontSize = 13,
                        Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(8)
                    });
                    return;
                }
                foreach (var pair in chosen)
                {
                    var row = new Grid { Margin = new Thickness(4, 3, 4, 3) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var label = new TextBlock { Text = $"{pair.Value} × {pair.Key.Name}", FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
                    var remove = CreateHallDialogButton("إزالة", false);
                    remove.MinWidth = 76; remove.MinHeight = 34; remove.Margin = new Thickness(8, 0, 0, 0);
                    remove.Click += (_, _) => { quantities[pair.Key] = 0; RefreshDeleteSelection(); };
                    Grid.SetColumn(label, 0); Grid.SetColumn(remove, 1);
                    row.Children.Add(label); row.Children.Add(remove); selectedPanel.Children.Add(row);
                }
            }

            var itemRows = new StackPanel();
            foreach (var item in items)
            {
                var row = new Grid
                {
                    Margin = new Thickness(4, 5, 4, 5),
                    Background = new SolidColorBrush(Color.FromRgb(248, 250, 253))
                };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 8, 8, 8) };
                details.Children.Add(new TextBlock { Text = item.Name, FontSize = 16, FontWeight = FontWeights.SemiBold });
                details.Children.Add(new TextBlock
                {
                    Text = $"المتاح: {item.Quantity} | سعر الوحدة: {item.Price:N2} ج.م",
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139))
                });
                var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8) };
                var minus = CreateHallDialogButton("−", false); minus.MinWidth = 42; minus.MinHeight = 40; minus.Margin = new Thickness(3); minus.FontSize = 19;
                var amount = new TextBlock { Text = "0", Width = 34, FontSize = 18, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                var plus = CreateHallDialogButton("+"); plus.MinWidth = 42; plus.MinHeight = 40; plus.Margin = new Thickness(3); plus.FontSize = 19;
                minus.Click += (_, _) => { if (quantities[item] > 0) quantities[item]--; amount.Text = quantities[item].ToString(); RefreshDeleteSelection(); };
                plus.Click += (_, _) => { if (quantities[item] < item.Quantity) quantities[item]++; amount.Text = quantities[item].ToString(); RefreshDeleteSelection(); };
                controls.Children.Add(minus); controls.Children.Add(amount); controls.Children.Add(plus);
                Grid.SetColumn(details, 0); Grid.SetColumn(controls, 1);
                row.Children.Add(details); row.Children.Add(controls); itemRows.Children.Add(row);
            }

            var content = new StackPanel { Margin = new Thickness(4) };
            content.Children.Add(new TextBlock
            {
                Text = $"حذف أصناف من فاتورة طاولة {_selectedHallTable.TableNumber} — {_selectedHallTable.AreaName}",
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
                Margin = new Thickness(4, 0, 4, 12)
            });
            content.Children.Add(new TextBlock
            {
                Text = "حدد صنفًا واحدًا أو أكثر والكمية المطلوب حذفها. لن يتم الحذف قبل مراجعة الاختيارات والضغط على تأكيد الحذف.",
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 0, 4, 8)
            });
            content.Children.Add(new ScrollViewer { Content = itemRows, MaxHeight = 245, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            content.Children.Add(new TextBlock { Text = "مراجعة الأصناف المحددة للحذف", FontSize = 16, FontWeight = FontWeights.Bold, Margin = new Thickness(4, 12, 4, 4) });
            content.Children.Add(selectedCount);
            content.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(255, 247, 247)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(254, 205, 211)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8),
                Child = selectedPanel
            });
            RefreshDeleteSelection();

            var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            var delete = CreateHallDialogButton("مراجعة الحذف");
            var cancel = CreateHallDialogButton("إلغاء", false);
            delete.MinWidth = 150; delete.MinHeight = 46;
            cancel.MinWidth = 110; cancel.MinHeight = 46;
            footer.Children.Add(delete); footer.Children.Add(cancel); content.Children.Add(footer);
            var dialog = CreateHallActionDialog("حذف عناصر من الفاتورة", content, 760, 700);
            delete.Click += (_, _) =>
            {
                if (quantities.Values.All(q => q == 0))
                {
                    MessageBox.Show("حدد صنفًا واحدًا على الأقل للحذف.");
                    return;
                }
                dialog.DialogResult = true;
            };
            cancel.Click += (_, _) => dialog.DialogResult = false;
            if (dialog.ShowDialog() != true) return;

            var chosenItems = quantities.Where(x => x.Value > 0).ToList();

            // Final review: show the exact items and quantities in a clear table before deletion.
            var reviewContent = new StackPanel { Margin = new Thickness(6) };
            reviewContent.Children.Add(new TextBlock
            {
                Text = $"مراجعة الحذف — طاولة {_selectedHallTable.TableNumber} ({_selectedHallTable.AreaName})",
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
                Margin = new Thickness(4, 0, 4, 12)
            });
            var reviewGrid = new Grid();
            reviewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            reviewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.8, GridUnitType.Star) });
            reviewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
            reviewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
            reviewGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var headers = new[] { "الصنف", "الكمية", "سعر الوحدة", "الإجمالي" };
            for (var col = 0; col < headers.Length; col++)
            {
                var header = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(235, 242, 255)),
                    Padding = new Thickness(9),
                    Child = new TextBlock { Text = headers[col], FontWeight = FontWeights.Bold, FontSize = 13, Foreground = new SolidColorBrush(Color.FromRgb(36, 87, 197)), TextAlignment = TextAlignment.Center }
                };
                Grid.SetRow(header, 0); Grid.SetColumn(header, col); reviewGrid.Children.Add(header);
            }
            decimal deletionTotal = 0m;
            for (var index = 0; index < chosenItems.Count; index++)
            {
                var pair = chosenItems[index];
                var lineTotal = pair.Key.Price * pair.Value;
                deletionTotal += lineTotal;
                reviewGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var values = new[] { pair.Key.Name, pair.Value.ToString(), pair.Key.Price.ToString("N2") + " ج.م", lineTotal.ToString("N2") + " ج.م" };
                for (var col = 0; col < values.Length; col++)
                {
                    var cell = new Border
                    {
                        BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                        BorderThickness = new Thickness(0, 0, 1, 1),
                        Background = index % 2 == 0 ? Brushes.White : new SolidColorBrush(Color.FromRgb(248, 250, 253)),
                        Padding = new Thickness(9),
                        Child = new TextBlock { Text = values[col], FontSize = 13, Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)), TextAlignment = col == 0 ? TextAlignment.Right : TextAlignment.Center, TextWrapping = TextWrapping.Wrap }
                    };
                    Grid.SetRow(cell, index + 1); Grid.SetColumn(cell, col); reviewGrid.Children.Add(cell);
                }
            }
            reviewContent.Children.Add(new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Child = new ScrollViewer { Content = reviewGrid, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }
            });
            reviewContent.Children.Add(new TextBlock
            {
                Text = $"إجمالي قيمة الأصناف المحددة للحذف: {deletionTotal:N2} ج.م",
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28)),
                Margin = new Thickness(4, 12, 4, 8)
            });
            reviewContent.Children.Add(new TextBlock
            {
                Text = "لا يمكن التراجع عن الحذف. هل تريد تأكيد حذف الأصناف الموضحة بالجدول؟",
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 0, 4, 8)
            });
            var reviewFooter = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            var confirmDelete = CreateHallDialogButton("تأكيد الحذف");
            var backDelete = CreateHallDialogButton("رجوع", false);
            confirmDelete.Background = new SolidColorBrush(Color.FromRgb(185, 28, 28));
            confirmDelete.BorderBrush = new SolidColorBrush(Color.FromRgb(185, 28, 28));
            confirmDelete.MinWidth = 155; confirmDelete.MinHeight = 48;
            backDelete.MinWidth = 120; backDelete.MinHeight = 48;
            reviewFooter.Children.Add(confirmDelete); reviewFooter.Children.Add(backDelete);
            reviewContent.Children.Add(reviewFooter);
            var reviewDialog = CreateHallActionDialog("تأكيد حذف الأصناف", reviewContent, 700, 520);
            confirmDelete.Click += (_, _) => reviewDialog.DialogResult = true;
            backDelete.Click += (_, _) => reviewDialog.DialogResult = false;
            if (reviewDialog.ShowDialog() != true) return;

            try
            {
                foreach (var pair in chosenItems)
                {
                    var response = await ApiSession.Client.PostAsJsonAsync(
                        $"api/pos/orders/{sourceOrder.OrderId}/items/remove",
                        new { productId = pair.Key.ProductId, quantity = pair.Value });
                    if (!response.IsSuccessStatusCode)
                    {
                        MessageBox.Show("تعذر حذف الأصناف: " + await response.Content.ReadAsStringAsync());
                        await LoadDatabaseOrdersAsync();
                        return;
                    }
                }
                _tableCarts.Remove(_selectedHallTable.Id);
                await LoadDatabaseOrdersAsync();
                await RefreshTablesCountAsync();
                RenderHallTables();
            }
            catch (Exception ex) { MessageBox.Show("تعذر الاتصال بالخادم: " + ex.Message); }
            return;
        }
    }


}
