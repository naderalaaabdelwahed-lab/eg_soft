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

public partial class SalesPage : Page
{
    private sealed class CartItem(Guid productId, string name, decimal price)
    {
        public Guid ProductId { get; } = productId;
        public string Name { get; } = name;
        public decimal Price { get; } = price;
        public int Quantity { get; set; } = 1;
        public string Note { get; set; } = string.Empty;
    }

    private sealed record PosOrderRequest(string OrderType, Guid? TableId, decimal Discount, decimal DeliveryFee, string? Notes, List<PosOrderItemRequest> Items);
    private sealed record PosOrderItemRequest(Guid ProductId, int Quantity, string? Note = null);
    private sealed class DbOrderDto { public Guid Id {get;set;} public Guid? TableId {get;set;} public long Number {get;set;} public string OrderType {get;set;}=""; public string Status {get;set;}=""; public string? Notes {get;set;} public decimal Total {get;set;} public decimal Subtotal {get;set;} public decimal Discount {get;set;} public decimal ReceivedAmount {get;set;} public decimal ChangeAmount {get;set;} public DateTime CreatedAt {get;set;} public string TableNumber {get;set;}=""; public decimal DeliveryFee {get;set;} public List<DbOrderItemDto> Items {get;set;}=[]; }
    private sealed class DbOrderItemDto { public Guid ProductId {get;set;} public string Name {get;set;}=""; public decimal Quantity {get;set;} public decimal Price {get;set;} public string? Note {get;set;} }
    private sealed class SalesSummaryDto { public decimal Total {get;set;} public long Orders {get;set;} public decimal DeliveryFees {get;set;} public long Cancelled {get;set;} }

    private sealed class ProductDto
    {
        public ProductDto() { }
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public decimal SalePrice { get; set; }
        public Guid? CategoryId { get; set; }
        public string? CategoryName { get; set; }
    }

    private sealed class CategoryDto
    {
        public CategoryDto() { }
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public int SortOrder { get; set; }
    }

    private sealed class TableSummaryDto
    {
        public TableSummaryDto() { }
        public Guid Id { get; set; }
        public string TableNumber { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public short Capacity { get; set; }
        public Guid AreaId { get; set; }
        public string AreaName { get; set; } = string.Empty;
    }

    private readonly List<CartItem> _cart = [];
    private readonly Dictionary<Guid, List<CartItem>> _tableCarts = [];
    private readonly List<TableSummaryDto> _diningTables = [];
    private TableSummaryDto? _selectedHallTable;
    private bool _hallOrderEntry;
    private readonly ObservableCollection<OrderListRow> _orders = [];
    private string? _categoryId; 
    private readonly List<ProductDto> _products = [];
    private readonly List<CategoryDto> _categories = [];
    private string _orderMode = "الصالة";
    private string _paymentMode = "نقدي";
    private decimal _discountAmount;
    private string _discountMode = "مبلغ";
    private decimal _discountInputValue;
    private decimal _deliveryFee;
    private int _nextOrderNumber = 1;
    private Guid? _editingOrderId;
    private string? _editingOrderNumber;
    private bool _remoteOrderEntry;
    private OrderListRow? _selectedRemoteOrder;
    private int _tableSaveVersion;
    private bool _tableSaveWorkerRunning;
    private int _lastTableSavedVersion;

    private sealed class OrderListRow
    {
        public string Number { get; init; } = string.Empty;
        public Guid? OrderId { get; init; }
        public Guid? TableId { get; init; }
        public string Type { get; init; } = string.Empty;
        public string Customer { get; init; } = string.Empty;
        public string Total { get; init; } = string.Empty;
        public decimal TotalAmount { get; init; }
        public decimal SubtotalAmount { get; init; }
        public decimal ReceivedAmount { get; init; }
        public decimal ChangeAmount { get; init; }
        public string Subtotal { get; init; } = string.Empty;
        public string DiscountText { get; init; } = string.Empty;
        public string ReceivedText { get; init; } = string.Empty;
        public string ChangeText { get; init; } = string.Empty;
        public string DateText { get; init; } = string.Empty;
        public string TimeText { get; init; } = string.Empty;
        public string Status { get; init; } = string.Empty;
        public decimal Discount { get; init; }
        public decimal DeliveryFee { get; init; }
        public string Payment { get; init; } = string.Empty;
        public List<(string Name,int Quantity,decimal Price,string? Note)> Items { get; init; } = [];
        public List<DbOrderItemDto> DatabaseItems { get; init; } = [];
        public string? Notes { get; init; }
        public string CreatedAt { get; init; } = string.Empty;
        public DateTime CreatedAtLocal { get; init; }
    }

    public SalesPage()
    {
        InitializeComponent();
        OrdersGrid.ItemsSource = _orders;
        SalesFromDate.SelectedDate = DateTime.Today;
        SalesToDate.SelectedDate = DateTime.Today;
        UpdateOrderMode();
        UpdateCart();
        _ = LoadMenuAsync();
        _ = RefreshTablesCountAsync();
        _ = LoadDatabaseOrdersAsync();
    }

    private void Management_Click(object sender, RoutedEventArgs e)
    {
        NavigationService?.Navigate(new DashboardPage());
    }

    private async void RefreshTablesTotal_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button)
        {
            button.IsEnabled = false;
            button.Content = "جارٍ التحديث...";
        }
        try
        {
            // Refresh saved orders first, then refresh table status and redraw the hall.
            await LoadDatabaseOrdersAsync();
            await RefreshTablesCountAsync();
            UpdateOpenTablesAmount();
            if (_orderMode == "الصالة" && !_hallOrderEntry)
                RenderHallTables();
        }
        finally
        {
            if (sender is Button refreshButton)
            {
                refreshButton.IsEnabled = true;
                refreshButton.Content = "تحديث البيانات";
            }
        }
    }

    private void UpdateOpenTablesAmount()
    {
        var activeStatuses = new[] { "open", "held", "sent", "preparing", "ready" };
        decimal total = 0m;

        // The sidebar is the combined outstanding value of every open dine-in
        // order, not the value of the selected table. Start from persisted orders
        // so stale table-cart snapshots cannot double-count or revive paid bills.
        var activeOrders = _orders
            .Where(order => order.Type == "صالة" &&
                            order.TableId.HasValue &&
                            activeStatuses.Contains(order.Status, StringComparer.OrdinalIgnoreCase))
            .GroupBy(order => order.TableId!.Value)
            .ToDictionary(group => group.Key,
                group => group.OrderByDescending(order => order.CreatedAtLocal).First());

        foreach (var table in _diningTables)
        {
            if (activeOrders.TryGetValue(table.Id, out var savedOrder))
            {
                total += savedOrder.TotalAmount;

                // Reflect unsaved edits on the currently selected table immediately.
                if (_tableSaveWorkerRunning && _selectedHallTable?.Id == table.Id && _orderMode == "الصالة")
                {
                    var liveItems = _hallOrderEntry ? _cart : GetCurrentTableItems(table);
                    if (liveItems.Count > 0)
                    {
                        var liveTotal = Math.Max(0m, liveItems.Sum(item => item.Price * item.Quantity) - _discountAmount);
                        total += liveTotal - savedOrder.TotalAmount;
                    }
                }
                continue;
            }

            // A new order may be visible in the live cart before its first API save.
            if (_tableSaveWorkerRunning && _selectedHallTable?.Id == table.Id && _orderMode == "الصالة")
            {
                var liveItems = _hallOrderEntry ? _cart : GetCurrentTableItems(table);
                if (liveItems.Count > 0)
                    total += Math.Max(0m, liveItems.Sum(item => item.Price * item.Quantity) - _discountAmount);
            }
        }

        if (OpenTablesAmountText is not null)
            OpenTablesAmountText.Text = $"{total:N2} ج.م";
    }

    private async Task RefreshTablesCountAsync()
    {
        try
        {
            var tables = await ApiSession.GetFromJsonAsync<List<TableSummaryDto>>("api/dining/tables");
            _diningTables.Clear();
            if (tables is not null) _diningTables.AddRange(tables);
            TablesTotalText.Text = _diningTables.Count.ToString();
            TablesRefreshText.Text = $"آخر تحديث: {DateTime.Now:hh:mm tt}";
            UpdateOpenTablesAmount();
            if (HallWorkspace is not null && _orderMode == "الصالة" && !_hallOrderEntry) RenderHallTables();
        }
        catch (HttpRequestException)
        {
            TablesTotalText.Text = "—";
            TablesRefreshText.Text = "تعذر تحميل الطاولات.";
        }
        catch (TaskCanceledException)
        {
            TablesTotalText.Text = "—";
            TablesRefreshText.Text = "انتهت مهلة تحميل الطاولات.";
        }
    }

    private void OrderMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string mode) return;
        if (_editingOrderId.HasValue)
        {
            var answer = MessageBox.Show("هناك تعديلات غير محفوظة على الطلب. هل تريد إلغاء وضع التعديل؟", "تأكيد", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
            ResetOrderEditing();
        }
        _orderMode = mode;
        _remoteOrderEntry = false;
        _selectedRemoteOrder = null;
        _hallOrderEntry = false;
        if (mode != "الصالة") _selectedHallTable = null;
        UpdateOrderMode();
    }

    private void UpdateOrderMode()
    {
        OrderModeText.Text = _orderMode == "الكل" ? "عرض كل أنواع الطلبات" : $"طلب {_orderMode}";
        foreach (var button in new[] { HallButton, TakeawayButton, DeliveryButton, AllButton, SalesButton })
        {
            bool selected = Equals(button.Tag, _orderMode);
            button.Background = selected ? new SolidColorBrush(Color.FromRgb(36, 87, 197)) : new SolidColorBrush(Color.FromRgb(241, 244, 249));
            button.Foreground = selected ? Brushes.White : new SolidColorBrush(Color.FromRgb(82, 96, 120));
        }

        bool remoteMode = _orderMode is "التيك أواي" or "الدليفري";
        bool remoteOverview = remoteMode && !_remoteOrderEntry;
        if (DeliveryDetailsPanel is not null) DeliveryDetailsPanel.Visibility = remoteMode && _remoteOrderEntry ? Visibility.Visible : Visibility.Collapsed;
        if (DeliveryFeeBox is not null) DeliveryFeeBox.Visibility = _orderMode == "الدليفري" && _remoteOrderEntry ? Visibility.Visible : Visibility.Collapsed;
        if (DeliveryAddressBox is not null) DeliveryAddressBox.Visibility = _orderMode == "الدليفري" && _remoteOrderEntry ? Visibility.Visible : Visibility.Collapsed;
        if (BackToRemoteOrdersButton is not null) BackToRemoteOrdersButton.Visibility = remoteMode && _remoteOrderEntry ? Visibility.Visible : Visibility.Collapsed;
        if (BackToHallButton is not null) BackToHallButton.Visibility = remoteMode && _remoteOrderEntry ? Visibility.Collapsed : Visibility.Visible;
        bool hallOverview = _orderMode == "الصالة" && !_hallOrderEntry;
        HallWorkspace.Visibility = hallOverview ? Visibility.Visible : Visibility.Collapsed;
        RemoteOrdersWorkspace.Visibility = remoteOverview ? Visibility.Visible : Visibility.Collapsed;
        PosWorkspace.Visibility = remoteOverview || _orderMode == "الكل" || _orderMode == "المبيعات" || hallOverview ? Visibility.Collapsed : Visibility.Visible;
        AllOrdersWorkspace.Visibility = _orderMode == "الكل" ? Visibility.Visible : Visibility.Collapsed;
        SalesWorkspace.Visibility = _orderMode == "المبيعات" ? Visibility.Visible : Visibility.Collapsed;
        if (remoteOverview)
        {
            RemoteOrdersTitle.Text = _orderMode == "الدليفري" ? "طلبات الدليفري" : "طلبات التيك أواي";
            RenderRemoteOrders();
        }
        if (_orderMode == "الصالة") { if (hallOverview) RenderHallTables(); else OrderModeText.Text = $"طلب صالة — طاولة {_selectedHallTable?.TableNumber ?? "—"}"; }
        if (_orderMode == "الكل" || remoteOverview) _ = LoadDatabaseOrdersAsync();
        if (_orderMode == "المبيعات") _ = LoadSalesSummaryAsync();
    }

    private void LoadSales_Click(object sender, RoutedEventArgs e) => LoadSalesSummary();

    private async Task LoadSalesSummaryAsync()
    {
        try {
            var from=SalesFromDate.SelectedDate?.ToString("yyyy-MM-dd")??DateTime.Today.ToString("yyyy-MM-dd");
            var to=SalesToDate.SelectedDate?.ToString("yyyy-MM-dd")??DateTime.Today.ToString("yyyy-MM-dd");
            var summary=await ApiSession.GetFromJsonAsync<SalesSummaryDto>($"api/pos/sales-summary?from={from}&to={to}");
            if(summary is null)return;
            SalesTotalValue.Text=summary.Total.ToString("N2")+" ج.م";SalesOrdersValue.Text=summary.Orders.ToString();DeliveryFeesValue.Text=summary.DeliveryFees.ToString("N2")+" ج.م";CancelledOrdersValue.Text=summary.Cancelled.ToString();
            SalesBreakdownText.Text="إجمالي الطلبات المسجلة غير الملغاة، بغض النظر عن طريقة الدفع أو حالة السداد.";
        } catch(Exception ex) { SalesBreakdownText.Text="تعذر تحميل تقرير المبيعات: "+ex.Message; }
    }
    private void LoadSalesSummary() => _ = LoadSalesSummaryAsync();

    private decimal GetSubtotal() => _cart.Sum(x => x.Price * x.Quantity);
    private decimal GetTotal() => Math.Max(0, GetSubtotal() - _discountAmount + (_orderMode == "الدليفري" ? _deliveryFee : 0));

    private void UpdateCart()
    {
        CartPanel.Children.Clear();
        if (_cart.Count == 0)
        {
            CartPanel.Children.Add(new TextBlock { Text = "السلة فارغة — اختار منتجات من المنيو", Foreground = new SolidColorBrush(Color.FromRgb(154, 164, 181)), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 35, 0, 0) });
        }
        foreach (var item in _cart)
        {
            var row = new Grid { Margin = new Thickness(0, 7, 0, 7) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var details = new StackPanel();
            details.Children.Add(new TextBlock { Text = item.Name, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(38, 52, 75)) });
            details.Children.Add(new TextBlock { Text = $"{item.Price:N2} × {item.Quantity} = {item.Price * item.Quantity:N2} ج.م", FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(135, 146, 165)), Margin = new Thickness(0, 3, 0, 0) });
            if (!string.IsNullOrWhiteSpace(item.Note)) details.Children.Add(new TextBlock { Text = "ملاحظة: " + item.Note, Foreground = Brushes.DarkOrange, FontSize = 11 });
            details.MouseLeftButtonDown += (_, ev) => { if (ev.ClickCount == 2) EditItemNote(item); };
            details.ToolTip = "اضغط مرتين لإضافة تعليق";
            Grid.SetColumn(details, 0);
            row.Children.Add(details);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var qtyBox = new TextBox { Text = item.Quantity.ToString(), Width = 42, Height = 30, TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(2), Tag = item };
            qtyBox.LostFocus += (_, _) => { if (int.TryParse(qtyBox.Text, out var q) && q > 0) item.Quantity = q; else qtyBox.Text = item.Quantity.ToString(); UpdateCart(); };
            var minus = new Button { Content = "−", Tag = item, Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(2), MinWidth = 30 };
            minus.Click += (_, _) => { if (item.Quantity > 1) item.Quantity--; else _cart.Remove(item); UpdateCart(); };
            var plus = new Button { Content = "+", Tag = item, Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(2), MinWidth = 30 };
            plus.Click += (_, _) => { item.Quantity++; UpdateCart(); };
            var remove = new Button { Content = "×", Tag = item, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(2), Foreground = Brushes.Firebrick };
            remove.Click += (_, _) => { _cart.Remove(item); UpdateCart(); };
            actions.Children.Add(minus); actions.Children.Add(qtyBox); actions.Children.Add(plus); actions.Children.Add(remove);
            Grid.SetColumn(actions, 1);
            row.Children.Add(actions);
            CartPanel.Children.Add(row);
            CartPanel.Children.Add(new Separator());
        }
        ItemsCountText.Text = _cart.Sum(x => x.Quantity).ToString();
        TotalText.Text = $"{GetTotal():N2} ج.م";
        
        DeliveryFeeText.Text = $"رسوم التوصيل: {(_orderMode=="الدليفري"?_deliveryFee:0):N2} ج.م";
        SaveSelectedTableCart();
        if (_orderMode == "الصالة" && _selectedHallTable is not null && _cart.Count > 0) QueueTableOrderSave();
        if (_orderMode == "الصالة" && !_hallOrderEntry && HallPreviewPanel is not null) RenderHallPreview();
    }

    private void SaveSelectedTableCart()
    {
        if (_orderMode == "الصالة" && _selectedHallTable is not null)
        {
            if (_cart.Count == 0) _tableCarts.Remove(_selectedHallTable.Id);
            else _tableCarts[_selectedHallTable.Id] = _cart.Select(x => new CartItem(x.ProductId, x.Name, x.Price) { Quantity = x.Quantity, Note = x.Note }).ToList();
        }
    }

    private void QueueTableOrderSave()
    {
        _tableSaveVersion++;
        if (_tableSaveWorkerRunning) return;
        _tableSaveWorkerRunning = true;
        _ = SaveTableOrderWorkerAsync();
    }

    private async Task SaveTableOrderWorkerAsync()
    {
        try
        {
            while (_selectedHallTable is not null && _cart.Count > 0)
            {
                // Capture the target table and cart snapshot together. Never read the
                // mutable selection again after awaiting the network request.
                var targetTableId = _selectedHallTable.Id;
                var version = _tableSaveVersion;
                var snapshot = _cart.Select(i => new PosOrderItemRequest(i.ProductId, i.Quantity, i.Note)).ToList();
                var payload = new PosOrderRequest("dine_in", targetTableId, _discountAmount, 0, null, snapshot);
                using var response = await ApiSession.Client.PostAsJsonAsync("api/pos/orders", payload);
                if (!response.IsSuccessStatusCode)
                {
                    var body = await response.Content.ReadAsStringAsync();
                    MessageBox.Show($"تعذر حفظ طلب الطاولة {targetTableId}. (HTTP {(int)response.StatusCode}) {body}", "حفظ الطلب", MessageBoxButton.OK, MessageBoxImage.Warning);
                    break;
                }

                _lastTableSavedVersion = version;
                if (version == _tableSaveVersion && _selectedHallTable?.Id == targetTableId) break;
                // If the user switched tables while the request was in flight, do not
                // send the previous cart under the newly selected table.
                if (_selectedHallTable?.Id != targetTableId) break;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show("تعذر حفظ طلب الطاولة في قاعدة البيانات: " + ex.Message, "حفظ الطلب", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _tableSaveWorkerRunning = false;
            if (_selectedHallTable is not null && _cart.Count > 0 && _tableSaveVersion > _lastTableSavedVersion)
                QueueTableOrderSave();
        }
    }


}