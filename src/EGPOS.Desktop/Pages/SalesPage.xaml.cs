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

    private async Task LoadMenuAsync()
    {
        try
        {
            var products = await ApiSession.GetFromJsonAsync<List<ProductDto>>("api/menu/products");
            var categories = await ApiSession.GetFromJsonAsync<List<CategoryDto>>("api/menu/categories");
            _products.Clear();
            _categories.Clear();
            if (products is not null) _products.AddRange(products);
            if (categories is not null) _categories.AddRange(categories);
            RenderCategories();
            RenderProducts();
            MenuStatusText.Text = _products.Count == 0
                ? "لا توجد منتجات متاحة للبيع في المنيو."
                : $"تم تحميل {_products.Count} منتج من قاعدة البيانات.";
        }
        catch (HttpRequestException)
        {
            MenuStatusText.Text = "تعذر تحميل المنيو. تحقق من اتصال الخادم وصلاحية إدارة المنيو.";
        }
        catch (TaskCanceledException)
        {
            MenuStatusText.Text = "انتهت مهلة تحميل المنيو.";
        }
        catch (System.Text.Json.JsonException)
        {
            MenuStatusText.Text = "استجابة المنيو من الخادم غير صحيحة.";
        }
    }

    private void RenderCategories()
    {
        CategoryPanel.Children.Clear();
        AddCategoryButton("الكل", null);
        foreach (var category in _categories)
            AddCategoryButton(category.Name, category.Id.ToString());
    }

    private void AddCategoryButton(string name, string? categoryId)
    {
        var selected = _categoryId == categoryId;
        var button = new Button
        {
            Content = name,
            Tag = categoryId,
            Padding = new Thickness(14, 8, 14, 8),
            Margin = new Thickness(2),
            Background = selected ? new SolidColorBrush(Color.FromRgb(36, 87, 197)) : Brushes.WhiteSmoke,
            Foreground = selected ? Brushes.White : new SolidColorBrush(Color.FromRgb(82, 96, 120)),
            BorderThickness = new Thickness(0)
        };
        button.Click += Category_Click;
        CategoryPanel.Children.Add(button);
    }

    private void RenderProducts()
    {
        ProductsPanel.Children.Clear();
        foreach (var product in _products)
        {
            var card = new StackPanel { MinHeight = 105 };
            card.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(242, 246, 255)),
                CornerRadius = new CornerRadius(8),
                Height = 42,
                Child = new TextBlock
                {
                    Text = "🍽️",
                    FontSize = 22,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
            card.Children.Add(new TextBlock
            {
                Text = product.Name,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(38, 52, 75)),
                Margin = new Thickness(0, 4, 0, 3),
                TextWrapping = TextWrapping.Wrap
            });
            card.Children.Add(new TextBlock
            {
                Text = $"{product.SalePrice:N2} ج.م",
                Foreground = new SolidColorBrush(Color.FromRgb(36, 87, 197)),
                FontWeight = FontWeights.Bold
            });

            var button = new Button
            {
                Style = (Style)FindResource("ProductButton"),
                Tag = product,
                Content = card
            };
            button.Click += Product_Click;
            button.MinHeight = 105;
            button.MaxHeight = 125;
            ProductsPanel.Children.Add(button);
        }
        FilterProducts();
    }

    private void Product_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ProductDto product }) return;
        var separateLine = SeparateCartLinesCheck?.IsChecked == true;
        var existing = separateLine ? null : _cart.FirstOrDefault(x => x.ProductId == product.Id && string.IsNullOrWhiteSpace(x.Note));
        if (existing is null) _cart.Add(new CartItem(product.Id, product.Name, product.SalePrice));
        else existing.Quantity++;
        SaveSelectedTableCart();
        UpdateCart();
    }

    private void Category_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        _categoryId = button.Tag as string;
        foreach (var item in CategoryPanel.Children.OfType<Button>())
        {
            bool selected = Equals(item.Tag as string, _categoryId);
            item.Background = selected ? new SolidColorBrush(Color.FromRgb(36, 87, 197)) : Brushes.WhiteSmoke;
            item.Foreground = selected ? Brushes.White : new SolidColorBrush(Color.FromRgb(82, 96, 120));
        }
        FilterProducts();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => FilterProducts();

    private void FilterProducts()
    {
        if (SearchBox is null || ProductsPanel is null) return;
        var search = SearchBox.Text.Trim();
        foreach (var button in ProductsPanel.Children.OfType<Button>())
        {
            if (button.Tag is not ProductDto product) continue;
            bool categoryMatch = _categoryId is null || product.CategoryId?.ToString() == _categoryId;
            bool searchMatch = search.Length == 0 ||
                product.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase);
            button.Visibility = categoryMatch && searchMatch ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void Discount_Click(object sender, RoutedEventArgs e)
    {
        if (_cart.Count == 0)
        {
            MessageBox.Show("أضف أصنافًا للطلب قبل تطبيق الخصم.", "الخصم", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var mode = new ComboBox { ItemsSource = new[] { "مبلغ ثابت (ج.م)", "نسبة مئوية (%)" }, SelectedIndex = _discountMode == "نسبة" ? 1 : 0, Height = 36, Margin = new Thickness(0, 8, 0, 8) };
        var input = new TextBox { Text = _discountInputValue.ToString("0.##", CultureInfo.CurrentCulture), Padding = new Thickness(8), FontSize = 16 };
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = $"نوع الخصم — إجمالي الأصناف {_cart.Sum(i => i.Price*i.Quantity):N2} ج.م", FontSize = 14 });
        panel.Children.Add(mode); panel.Children.Add(input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var apply = CreateHallDialogButton("تطبيق");
        var cancel = CreateHallDialogButton("إلغاء", false);
        apply.MinWidth = 130; cancel.MinWidth = 110;
        buttons.HorizontalAlignment = HorizontalAlignment.Center;
        buttons.Children.Add(apply); buttons.Children.Add(cancel); panel.Children.Add(buttons);
        var dialog = CreateHallActionDialog("تحديد الخصم", panel, 460, 340);
        apply.Click += (_, _) =>
        {
            if (!decimal.TryParse(input.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var value) && !decimal.TryParse(input.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out value))
            { MessageBox.Show("اكتب قيمة صحيحة."); return; }
            var subtotal = _cart.Sum(i => i.Price * i.Quantity);
            var amount = mode.SelectedIndex == 1 ? subtotal * value / 100m : value;
            if (value < 0 || (mode.SelectedIndex == 1 && value > 100) || amount > subtotal)
            { MessageBox.Show("قيمة الخصم غير صحيحة أو تتجاوز إجمالي الفاتورة."); return; }
            _discountMode = mode.SelectedIndex == 1 ? "نسبة" : "مبلغ";
            _discountInputValue = value;
            _discountAmount = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
            dialog.DialogResult = true;
        };
        cancel.Click += (_, _) => dialog.DialogResult = false;
        if (dialog.ShowDialog() == true) UpdateCart();
    }

    private void EditItemNote(CartItem item)
    {
        var input = new TextBox { Text = item.Note, Margin = new Thickness(12), Padding = new Thickness(8), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 90 };
        var save = new Button { Content = "حفظ التعليق", Padding = new Thickness(10), Margin = new Thickness(12) };
        var panel = new StackPanel(); panel.Children.Add(input); panel.Children.Add(save);
        var dialog = new Window { Title = "تعليق على " + item.Name, Width = 340, Height = 220, Owner = Window.GetWindow(this), WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel };
        save.Click += (_, _) => { item.Note = input.Text.Trim(); dialog.DialogResult = true; };
        if (dialog.ShowDialog() == true) UpdateCart();
    }

    private void ClearOrder_Click(object sender, RoutedEventArgs e)
    {
        _cart.Clear();
        SaveSelectedTableCart();
        UpdateCart();
    }

    private void DeliveryFee_TextChanged(object sender, TextChangedEventArgs e)
    {
        if(decimal.TryParse(DeliveryFeeBox?.Text,NumberStyles.Number,CultureInfo.CurrentCulture,out var fee)&&fee>=0) _deliveryFee=fee;
        if(TotalText is not null) UpdateCart();
    }

    private void Payment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string method) return;
        _paymentMode = method;
        foreach (var item in ((Panel)button.Parent).Children.OfType<Button>())
        {
            bool selected = Equals(item.Tag, method);
            item.Background = selected ? new SolidColorBrush(Color.FromRgb(234, 240, 255)) : Brushes.WhiteSmoke;
            item.Foreground = selected ? new SolidColorBrush(Color.FromRgb(36, 87, 197)) : new SolidColorBrush(Color.FromRgb(82, 96, 120));
        }
    }

    private async void Checkout_Click(object sender, RoutedEventArgs e)
    {
        if (_cart.Count == 0) { MessageBox.Show("أضف صنفًا واحدًا على الأقل قبل حفظ الطلب."); return; }
        var orderType = _orderMode == "الصالة" ? "dine_in" : _orderMode == "الدليفري" ? "delivery" : "takeaway";
        var customerName = DeliveryCustomerBox?.Text?.Trim();
        var phone = DeliveryPhoneBox?.Text?.Trim();
        var address = DeliveryAddressBox?.Text?.Trim();
        if (_orderMode == "الدليفري" && (string.IsNullOrWhiteSpace(customerName) || string.IsNullOrWhiteSpace(phone) || string.IsNullOrWhiteSpace(address)))
        {
            MessageBox.Show("الدليفري يتطلب اسم العميل ورقم الهاتف والعنوان.");
            return;
        }

        var itemNotes = string.Join(" ", _cart.Where(i => !string.IsNullOrWhiteSpace(i.Note)).Select(i => $"[{i.Name}: {i.Note}]"));
        var orderNotes = _orderMode == "الصالة"
            ? itemNotes
            : string.Join(" | ", new[] { customerName, phone, address }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (!string.IsNullOrWhiteSpace(itemNotes) && _orderMode != "الصالة")
            orderNotes = string.IsNullOrWhiteSpace(orderNotes) ? itemNotes : orderNotes + " " + itemNotes;
        var payload = new PosOrderRequest(orderType, _orderMode == "الصالة" ? _selectedHallTable?.Id : null, _discountAmount,
            _orderMode == "الدليفري" ? _deliveryFee : 0, orderNotes,
            _cart.Select(i => new PosOrderItemRequest(i.ProductId, i.Quantity, i.Note)).ToList());

        try
        {
            HttpResponseMessage response;
            if (_editingOrderId.HasValue)
                response = await ApiSession.Client.PutAsJsonAsync($"api/pos/orders/{_editingOrderId.Value}", payload);
            else
                response = await ApiSession.Client.PostAsJsonAsync("api/pos/orders", payload);

            if (!response.IsSuccessStatusCode)
            {
                var detail = await response.Content.ReadAsStringAsync();
                MessageBox.Show($"فشل حفظ الطلب. ({(int)response.StatusCode})\n{detail}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show("فشل حفظ الطلب: " + ex.Message, "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var wasEditing = _editingOrderId.HasValue;
        var wasRemoteOrder = _remoteOrderEntry;
        var savedRemoteMode = _orderMode;
        var row = new OrderListRow
        {
            Number = _editingOrderNumber ?? $"#{_nextOrderNumber:0000}",
            Type = _orderMode,
            Customer = _orderMode is "الدليفري" or "التيك أواي" ? (customerName ?? "—") : _selectedHallTable is null ? "—" : $"طاولة {_selectedHallTable.TableNumber}",
            Total = GetTotal().ToString("N2") + " ج.م",
            TotalAmount = GetTotal(),
            Status = wasEditing ? "تم تحديث الطلب" : "مفتوح",
            CreatedAt = DateTime.Now.ToString("dd/MM/yyyy HH:mm"),
            CreatedAtLocal = DateTime.Now,
            Discount = _discountAmount,
            DeliveryFee = _orderMode == "الدليفري" ? _deliveryFee : 0,
            Payment = _paymentMode,
            Items = _cart.Select(i => (i.Name, i.Quantity, i.Price, i.Note)).ToList()
        };

        await LoadDatabaseOrdersAsync();
        if (wasEditing)
            MessageBox.Show("تم تحديث الطلب بنجاح. تم الاحتفاظ برقم الطلب والمدفوعات السابقة.", "تم الحفظ", MessageBoxButton.OK, MessageBoxImage.Information);
        else
        {
            var result = MessageBox.Show("تم حفظ الطلب في قاعدة البيانات. هل تريد طباعة الإيصال؟", "تم تسجيل الطلب", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (result == MessageBoxResult.Yes) PrintReceipt(row);
        }

        if (_selectedHallTable is not null) _tableCarts.Remove(_selectedHallTable.Id);
        ResetOrderEditing();
        _deliveryFee = 0;
        if (DeliveryFeeBox is not null) DeliveryFeeBox.Text = "0";
        if (DeliveryCustomerBox is not null) DeliveryCustomerBox.Clear();
        if (DeliveryPhoneBox is not null) DeliveryPhoneBox.Clear();
        if (DeliveryAddressBox is not null) DeliveryAddressBox.Clear();
        UpdateCart();
        await RefreshTablesCountAsync();
        if (_orderMode == "الصالة") BackToHall_Click(sender, e);
        else if (wasRemoteOrder)
        {
            _orderMode = savedRemoteMode;
            _remoteOrderEntry = false;
            UpdateOrderMode();
            await LoadDatabaseOrdersAsync();
            _selectedRemoteOrder = _orders.Where(o => o.Type == savedRemoteMode).OrderByDescending(o => o.CreatedAtLocal).FirstOrDefault();
            RenderRemoteOrders();
        }
        else
        {
            _orderMode = "الكل";
            UpdateOrderMode();
        }
        await LoadDatabaseOrdersAsync();
        await LoadSalesSummaryAsync();
    }

    private void RefreshOrders_Click(object sender, RoutedEventArgs e) => _ = LoadDatabaseOrdersAsync();
    private void OrdersSearch_TextChanged(object sender, TextChangedEventArgs e) => RefreshOrdersView();
    private void OrdersFilter_Changed(object sender, SelectionChangedEventArgs e) => RefreshOrdersView();
    private void OrdersDate_Changed(object sender, SelectionChangedEventArgs e) => RefreshOrdersView();

    private async Task LoadDatabaseOrdersAsync()
    {
        try {
            var saved=await ApiSession.GetFromJsonAsync<List<DbOrderDto>>("api/pos/orders");
            _orders.Clear();
            if(saved is not null) foreach(var o in saved) {
                var type=o.OrderType=="dine_in"?"الصالة":o.OrderType=="delivery"?"الدليفري":"التيك أواي";
                var customer=o.OrderType=="dine_in"&&!string.IsNullOrWhiteSpace(o.TableNumber)?$"طاولة {o.TableNumber}":o.Notes?.Split("|").FirstOrDefault()?.Trim()??"—";
                _orders.Add(new OrderListRow { Number=$"#{o.Number:0000}",OrderId=o.Id,TableId=o.TableId,Type=type,Customer=customer,Total=o.Total.ToString("N2")+" ج.م",TotalAmount=o.Total,SubtotalAmount=o.Subtotal,ReceivedAmount=o.ReceivedAmount,ChangeAmount=o.ChangeAmount,Subtotal=o.Subtotal.ToString("N2")+" ج.م",DiscountText=o.Discount.ToString("N2")+" ج.م",ReceivedText=o.ReceivedAmount.ToString("N2")+" ج.م",ChangeText=o.ChangeAmount.ToString("N2")+" ج.م",DateText=o.CreatedAt.ToLocalTime().ToString("dd/MM/yyyy"),TimeText=o.CreatedAt.ToLocalTime().ToString("hh:mm tt"),Status=o.Status,CreatedAt=o.CreatedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm"),CreatedAtLocal=o.CreatedAt.ToLocalTime(),Discount=o.Discount,DeliveryFee=o.DeliveryFee,Payment="—",Items=o.Items.Select(i=>(i.Name,Convert.ToInt32(i.Quantity),i.Price,i.Note)).ToList(),DatabaseItems=o.Items,Notes=o.Notes });
            }
            _nextOrderNumber=_orders.Count==0?1:_orders.Max(o=>int.TryParse(o.Number.TrimStart("#"),out var n)?n:0)+1;
            RefreshOrdersView();
            RenderRemoteOrders();
            UpdateOpenTablesAmount();
            if(_orderMode=="الصالة"&&!_hallOrderEntry)RenderHallTables();
        } catch(Exception ex) { MessageBox.Show("تعذر تحميل الطلبات من قاعدة البيانات: "+ex.Message); }
    }
    private void RenderRemoteOrders()
    {
        if (RemoteOrderCardsPanel is null) return;
        RemoteOrderCardsPanel.Children.Clear();
        var search = RemoteOrdersSearchBox?.Text?.Trim() ?? string.Empty;
        var rows = _orders.Where(o => o.Type == _orderMode &&
            (search.Length == 0 || o.Number.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
             o.Customer.Contains(search, StringComparison.CurrentCultureIgnoreCase)))
            .OrderByDescending(o => o.CreatedAtLocal).ToList();

        foreach (var row in rows)
        {
            var isSelected = _selectedRemoteOrder?.OrderId == row.OrderId;
            var content = new StackPanel { Width = 145, HorizontalAlignment = HorizontalAlignment.Center };
            content.Children.Add(new TextBlock { Text = row.Number, FontSize = 17, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(23, 43, 92)), HorizontalAlignment = HorizontalAlignment.Center });
            content.Children.Add(new TextBlock { Text = RemoteStatusLabel(row.Status), FontSize = 11, Foreground = row.Status == "cancelled" ? Brushes.Firebrick : new SolidColorBrush(Color.FromRgb(22, 134, 83)), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 7, 0, 3) });
            content.Children.Add(new TextBlock { Text = row.TimeText, FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(120, 133, 155)), HorizontalAlignment = HorizontalAlignment.Center });
            content.Children.Add(new TextBlock { Text = row.Total, FontSize = 14, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(23, 43, 92)), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 7, 0, 0) });
            var card = new Button
            {
                Content = content, Tag = row, Width = 165, MinHeight = 118, Margin = new Thickness(5), Padding = new Thickness(9),
                Background = new SolidColorBrush(isSelected ? Color.FromRgb(232, 240, 255) : Colors.White),
                BorderBrush = new SolidColorBrush(isSelected ? Color.FromRgb(36, 87, 197) : Color.FromRgb(224, 231, 242)),
                BorderThickness = new Thickness(isSelected ? 2 : 1), Cursor = Cursors.Hand
            };
            card.Click += RemoteOrderCard_Click;
            RemoteOrderCardsPanel.Children.Add(card);
        }

        if (_selectedRemoteOrder is not null && rows.All(o => o.OrderId != _selectedRemoteOrder.OrderId))
            _selectedRemoteOrder = null;
        if (_selectedRemoteOrder is null)
        {
            RemoteSelectedOrderTitle.Text = "تفاصيل الطلب";
            RemoteSelectedOrderMeta.Text = "اختر طلبًا من الكروت بالأعلى لعرض التفاصيل";
            RemoteSelectedOrderStatus.Text = "—";
            RemoteOrderItemsGrid.ItemsSource = null;
            RemoteOrderNumberText.Text = RemoteOrderDateText.Text = RemoteOrderCustomerText.Text = "—";
            RemoteOrderSubtotalText.Text = RemoteOrderDiscountText.Text = RemoteOrderDeliveryText.Text = RemoteOrderTotalText.Text = "—";
            return;
        }

        var selected = _selectedRemoteOrder;
        RemoteSelectedOrderTitle.Text = $"تفاصيل الطلب {selected.Number}";
        RemoteSelectedOrderMeta.Text = $"{selected.Type} • {selected.Customer}";
        RemoteSelectedOrderStatus.Text = RemoteStatusLabel(selected.Status);
        RemoteOrderNumberText.Text = selected.Number;
        RemoteOrderDateText.Text = $"{selected.DateText} - {selected.TimeText}";
        RemoteOrderCustomerText.Text = selected.Customer;
        RemoteOrderSubtotalText.Text = selected.Subtotal;
        RemoteOrderDiscountText.Text = selected.DiscountText;
        RemoteOrderDeliveryText.Text = selected.DeliveryFee.ToString("N2") + " ج.م";
        RemoteOrderTotalText.Text = selected.Total;
        RemoteOrderItemsGrid.ItemsSource = selected.Items.Select((item, index) => new
        {
            Index = index + 1, item.Name, item.Quantity,
            Price = item.Price.ToString("N2") + " ج.م",
            Total = (item.Price * item.Quantity).ToString("N2") + " ج.م",
            Note = string.IsNullOrWhiteSpace(item.Note) ? "—" : item.Note
        }).ToList();
    }

    private static string RemoteStatusLabel(string status) => status switch
    {
        "completed" => "مكتمل", "cancelled" => "ملغي", "open" => "مفتوح",
        "ready" => "جاهز", "preparing" => "قيد التحضير", "sent" => "مرسل",
        "held" => "معلق", _ => status
    };

    private void RemoteOrderCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: OrderListRow row })
        {
            _selectedRemoteOrder = row;
            RenderRemoteOrders();
        }
    }

    private void RemoteOrdersSearch_TextChanged(object sender, TextChangedEventArgs e) => RenderRemoteOrders();

    private async void NewRemoteOrder_Click(object sender, RoutedEventArgs e)
    {
        if (_orderMode == "الدليفري" && !await ShowDeliveryCustomerDialogAsync())
            return;

        _editingOrderId = null;
        _editingOrderNumber = null;
        _selectedRemoteOrder = null;
        _remoteOrderEntry = true;
        _cart.Clear();
        _discountAmount = 0;
        _discountInputValue = 0;
        _deliveryFee = 0;
        if (_orderMode != "الدليفري")
        {
            if (DeliveryCustomerBox is not null) DeliveryCustomerBox.Clear();
            if (DeliveryPhoneBox is not null) DeliveryPhoneBox.Clear();
            if (DeliveryAddressBox is not null) DeliveryAddressBox.Clear();
        }
        if (DeliveryFeeBox is not null) DeliveryFeeBox.Text = "0";
        CheckoutButton.Content = "تسجيل الطلب";
        OrderNumberText.Text = $"#{_nextOrderNumber:0000}";
        UpdateOrderMode();
        UpdateCart();
    }

    private sealed class DeliveryCustomerSearchDto
    {
        public string Name { get; set; } = string.Empty;
        public string Phone { get; set; } = string.Empty;
        public string Display => $"{Name} — {Phone}";
    }

    private sealed class DeliveryCustomerDto
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Phone { get; set; } = string.Empty;
        public List<DeliveryAddressDto> Addresses { get; set; } = [];
    }

    private sealed class DeliveryAddressDto
    {
        public Guid Id { get; set; }
        public string Address { get; set; } = string.Empty;
    }

    private async Task<bool> ShowDeliveryCustomerDialogAsync()
    {
        var phoneBox = new TextBox { Height = 40, FontSize = 16, Padding = new Thickness(9), FlowDirection = FlowDirection.LeftToRight };
        var customerSuggestions = new ComboBox { Height = 38, FontSize = 14, IsEditable = false, DisplayMemberPath = "Display", Visibility = Visibility.Collapsed, MaxDropDownHeight = 190 };
        var nameBox = new TextBox { Height = 40, FontSize = 15, Padding = new Thickness(9) };
        var addressPicker = new ComboBox { Height = 40, FontSize = 14, IsEditable = false, DisplayMemberPath = "Address" };
        var addressBox = new TextBox { Height = 72, FontSize = 14, Padding = new Thickness(9), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
        var status = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)), Margin = new Thickness(0, 4, 0, 8), Text = "اكتب رقم الموبايل وستظهر اقتراحات العملاء أثناء الكتابة." };
        DeliveryCustomerDto? customer = null;
        CancellationTokenSource? searchCancellation = null;
        bool selectingSuggestion = false;
        var suggestionsLabel = new TextBlock { Text = "العملاء المطابقون", FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)), Margin = new Thickness(0, 3, 0, 2), Visibility = Visibility.Collapsed };

        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = "بيانات عميل الدليفري", FontSize = 21, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(23, 36, 59)), Margin = new Thickness(0, 0, 0, 14) });
        void AddField(string label, Control control)
        {
            panel.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(57, 70, 92)), Margin = new Thickness(0, 7, 0, 4) });
            panel.Children.Add(control);
        }
        AddField("رقم موبايل العميل *", phoneBox);
        panel.Children.Add(suggestionsLabel);
        panel.Children.Add(customerSuggestions);
        panel.Children.Add(status);
        AddField("اسم العميل *", nameBox);
        AddField("اختيار عنوان محفوظ", addressPicker);
        AddField("العنوان المختار / عنوان جديد *", addressBox);

        addressPicker.SelectionChanged += (_, _) =>
        {
            if (addressPicker.SelectedItem is DeliveryAddressDto selected)
                addressBox.Text = selected.Address;
        };

        async Task LookupCustomerAsync()
        {
            var phone = phoneBox.Text.Trim();
            if (phone.Length < 7) { customer = null; addressPicker.ItemsSource = null; status.Text = "أدخل رقم هاتف صحيحًا للبحث."; return; }
            try
            {
                using var response = await ApiSession.Client.GetAsync("api/pos/customers/by-phone/" + Uri.EscapeDataString(phone));
                if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    customer = null; addressPicker.ItemsSource = null; nameBox.Clear(); addressBox.Clear();
                    status.Text = "عميل جديد — أدخل الاسم والعنوان ثم اضغط حفظ بيانات العميل.";
                    return;
                }
                response.EnsureSuccessStatusCode();
                customer = await response.Content.ReadFromJsonAsync<DeliveryCustomerDto>();
                nameBox.Text = customer?.Name ?? string.Empty;
                addressPicker.ItemsSource = customer?.Addresses ?? [];
                if (customer?.Addresses.Count > 0)
                {
                    addressPicker.SelectedIndex = 0;
                    status.Text = $"تم العثور على العميل — لديه {customer.Addresses.Count} عنوان محفوظ.";
                }
                else status.Text = "تم العثور على العميل، أضف عنوان التوصيل.";
            }
            catch (Exception ex) { status.Text = "تعذر البحث عن العميل: " + ex.Message; }
        }
        async Task SearchCustomersAsync(string query, CancellationToken token)
        {
            try
            {
                await Task.Delay(250, token);
                using var response = await ApiSession.Client.GetAsync("api/pos/customers/search?phone=" + Uri.EscapeDataString(query), token);
                response.EnsureSuccessStatusCode();
                var matches = await response.Content.ReadFromJsonAsync<List<DeliveryCustomerSearchDto>>(cancellationToken: token) ?? [];
                if (token.IsCancellationRequested) return;
                customerSuggestions.ItemsSource = matches;
                customerSuggestions.Visibility = matches.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                suggestionsLabel.Visibility = matches.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                customerSuggestions.IsDropDownOpen = matches.Count > 0;
                if (matches.Count > 0) status.Text = "اختار العميل من القائمة أو أكمل كتابة الرقم.";
                else status.Text = query.Length >= 3 ? "لا توجد أرقام محفوظة مطابقة — يمكنك تسجيل عميل جديد." : "اكتب 3 أرقام على الأقل لعرض العملاء.";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!token.IsCancellationRequested) status.Text = "تعذر البحث: " + ex.Message; }
        }

        phoneBox.TextChanged += (_, _) =>
        {
            if (selectingSuggestion) return;
            searchCancellation?.Cancel();
            searchCancellation?.Dispose();
            searchCancellation = new CancellationTokenSource();
            var query = phoneBox.Text.Trim();
            customer = null;
            nameBox.Clear();
            addressBox.Clear();
            addressPicker.ItemsSource = null;
            customerSuggestions.ItemsSource = null;
            customerSuggestions.Visibility = Visibility.Collapsed;
            suggestionsLabel.Visibility = Visibility.Collapsed;
            if (query.Length >= 3) _ = SearchCustomersAsync(query, searchCancellation.Token);
            else status.Text = "اكتب 3 أرقام على الأقل لعرض العملاء.";
        };

        customerSuggestions.SelectionChanged += async (_, _) =>
        {
            if (customerSuggestions.SelectedItem is not DeliveryCustomerSearchDto selected) return;
            selectingSuggestion = true;
            phoneBox.Text = selected.Phone;
            selectingSuggestion = false;
            customerSuggestions.Visibility = Visibility.Collapsed;
            suggestionsLabel.Visibility = Visibility.Collapsed;
            await LookupCustomerAsync();
        };

        phoneBox.LostFocus += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(phoneBox.Text) && customer is null && phoneBox.Text.Trim().Length >= 7)
                await LookupCustomerAsync();
        };

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0) };
        var save = CreateHallDialogButton("حفظ بيانات العميل والعنوان");
        var continueButton = CreateHallDialogButton("متابعة للمنيو");
        var cancel = CreateHallDialogButton("إلغاء", false);
        save.MinWidth = 190; continueButton.MinWidth = 145; cancel.MinWidth = 90;
        footer.Children.Add(save); footer.Children.Add(continueButton); footer.Children.Add(cancel);
        panel.Children.Add(footer);

        var dialog = CreateHallActionDialog("عميل الدليفري", panel, 540, 650);
        save.Click += async (_, _) =>
        {
            var phone = phoneBox.Text.Trim();
            var name = nameBox.Text.Trim();
            var address = addressBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(phone) || phone.Length < 7 || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(address))
            {
                MessageBox.Show("رقم الهاتف والاسم والعنوان حقول إجبارية.", "بيانات العميل", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try
            {
                var response = await ApiSession.Client.PostAsJsonAsync("api/pos/customers",
                    new { name, phone, address });
                if (!response.IsSuccessStatusCode)
                {
                    MessageBox.Show("تعذر حفظ بيانات العميل: " + await response.Content.ReadAsStringAsync());
                    return;
                }
                customer = await response.Content.ReadFromJsonAsync<DeliveryCustomerDto>();
                addressPicker.ItemsSource = customer?.Addresses ?? [];
                if (customer?.Addresses.Count > 0)
                    addressPicker.SelectedItem = customer.Addresses.FirstOrDefault(a => a.Address == address);
                status.Text = "تم حفظ بيانات العميل والعنوان بنجاح.";
                MessageBox.Show("تم حفظ بيانات العميل والعنوان. يمكنك اختيار أي عنوان محفوظ عند الطلب القادم.");
            }
            catch (Exception ex) { MessageBox.Show("تعذر حفظ بيانات العميل: " + ex.Message); }
        };
        continueButton.Click += async (_, _) =>
        {
            if (customer is null && string.IsNullOrWhiteSpace(nameBox.Text) && string.IsNullOrWhiteSpace(addressBox.Text))
                await LookupCustomerAsync();

            var phone = phoneBox.Text.Trim();
            var name = nameBox.Text.Trim();
            var address = addressBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(phone) || phone.Length < 7 || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(address))
            {
                MessageBox.Show("لازم تدخل رقم الهاتف والاسم وتختار عنوانًا أو تكتبه.");
                return;
            }
            try
            {
                var saveResponse = await ApiSession.Client.PostAsJsonAsync("api/pos/customers", new { name, phone, address });
                if (!saveResponse.IsSuccessStatusCode)
                {
                    MessageBox.Show("تعذر حفظ بيانات العميل قبل فتح الطلب: " + await saveResponse.Content.ReadAsStringAsync());
                    return;
                }
                DeliveryCustomerBox.Text = name;
                DeliveryPhoneBox.Text = phone;
                DeliveryAddressBox.Text = address;
                dialog.DialogResult = true;
            }
            catch (Exception ex) { MessageBox.Show("تعذر حفظ بيانات العميل: " + ex.Message); }
        };
        cancel.Click += (_, _) => dialog.DialogResult = false;
        return dialog.ShowDialog() == true;
    }

    private void BackToRemoteOrders_Click(object sender, RoutedEventArgs e)
    {
        if (_cart.Count > 0)
        {
            var answer = MessageBox.Show("هل تريد الرجوع لقائمة الطلبات؟ سيتم تجاهل التعديلات غير المحفوظة.", "تأكيد الرجوع", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
        }
        ResetOrderEditing();
        _remoteOrderEntry = false;
        UpdateOrderMode();
        _ = LoadDatabaseOrdersAsync();
    }

    private async void RemoteEditOrder_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedRemoteOrder?.OrderId is not Guid selectedId) return;
        var previousMode = _orderMode;
        try
        {
            await LoadDatabaseOrdersAsync();
            var latest = _orders.FirstOrDefault(o => o.OrderId == selectedId);
            if (latest is null)
            {
                MessageBox.Show("لم نتمكن من العثور على الطلب. حدّث القائمة وحاول مرة أخرى.", "تعديل الطلب", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            _selectedRemoteOrder = latest;
            OpenOrderForEditing(latest);
        }
        catch (Exception ex)
        {
            MessageBox.Show("تعذر تحميل بيانات الطلب للتعديل: " + ex.Message, "تعديل الطلب", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RemotePrintOrder_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedRemoteOrder is not null) PrintReceipt(_selectedRemoteOrder);
    }

    private void RemoteClearSelection_Click(object sender, RoutedEventArgs e)
    {
        _selectedRemoteOrder = null;
        RenderRemoteOrders();
    }

    private void RefreshOrdersView()
    {
        if (OrdersGrid is null || OrdersSearchBox is null) return;
        OrdersGrid.ItemsSource = _orders.Where(order =>
            (string.IsNullOrWhiteSpace(OrdersSearchBox.Text) ||
             order.Number.Contains(OrdersSearchBox.Text, StringComparison.CurrentCultureIgnoreCase) ||
             order.Customer.Contains(OrdersSearchBox.Text, StringComparison.CurrentCultureIgnoreCase)) &&
            (OrdersTypeFilter.SelectedIndex == 0 ||
             (OrdersTypeFilter.SelectedIndex == 1 && order.Type == "صالة") ||
             (OrdersTypeFilter.SelectedIndex == 2 && order.Type == "تيك أواي") ||
             (OrdersTypeFilter.SelectedIndex == 3 && order.Type == "دليفري")) &&
            (OrdersStatusFilter.SelectedIndex == 0 ||
             (OrdersStatusFilter.SelectedItem is ComboBoxItem statusItem &&
              Equals(statusItem.Content?.ToString(), order.Status))) &&
            (OrdersFromDate.SelectedDate is null ||
             order.CreatedAtLocal.Date >= OrdersFromDate.SelectedDate.Value.Date)).ToList();
    }

    private void OrdersGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (OrdersGrid.SelectedItem is OrderListRow row)
            ShowOrderDetails(row);
    }

    private void OpenOrderForEditing(OrderListRow row)
    {
        if (row.OrderId is null)
        {
            MessageBox.Show("لا يمكن فتح الطلب للتعديل لعدم توفر معرفه.", "تعديل الطلب", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (row.DatabaseItems.Count == 0 || row.DatabaseItems.Any(i => i.ProductId == Guid.Empty))
        {
            MessageBox.Show("تعذر تحميل معرفات أصناف الطلب. حدّث قائمة الطلبات ثم حاول مرة أخرى.", "تعديل الطلب", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _editingOrderId = row.OrderId;
        _editingOrderNumber = row.Number;
        _cart.Clear();
        _cart.AddRange(row.DatabaseItems.Select(i => new CartItem(i.ProductId, i.Name, i.Price)
        {
            Quantity = Convert.ToInt32(i.Quantity),
            Note = i.Note ?? string.Empty
        }));
        _discountAmount = row.Discount;
        _discountInputValue = row.Discount;
        _discountMode = "مبلغ";
        _deliveryFee = row.DeliveryFee;

        var noteParts = (row.Notes ?? string.Empty).Split('|');
        if (DeliveryCustomerBox is not null) DeliveryCustomerBox.Text = noteParts.ElementAtOrDefault(0)?.Trim() ?? string.Empty;
        if (DeliveryPhoneBox is not null) DeliveryPhoneBox.Text = noteParts.ElementAtOrDefault(1)?.Trim() ?? string.Empty;
        if (DeliveryAddressBox is not null) DeliveryAddressBox.Text = noteParts.ElementAtOrDefault(2)?.Split('[')[0].Trim() ?? string.Empty;
        if (DeliveryFeeBox is not null) DeliveryFeeBox.Text = _deliveryFee.ToString("0.##", CultureInfo.CurrentCulture);

        if (row.Type == "صالة")
        {
            _selectedHallTable = _diningTables.FirstOrDefault(t => t.Id == row.TableId);
            if (_selectedHallTable is null || _selectedHallTable.Status.Equals("available", StringComparison.OrdinalIgnoreCase))
            {
                ResetOrderEditing();
                MessageBox.Show("الطاولة مغلقة بالفعل، لا يمكن تعديل طلب الصالة.", "تعديل الطلب", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            _hallOrderEntry = true;
            _orderMode = "الصالة";
        }
        else
        {
            _selectedHallTable = null;
            _hallOrderEntry = false;
            _orderMode = row.Type == "دليفري" ? "الدليفري" : "التيك أواي";
        }

        _remoteOrderEntry = row.Type is "تيك أواي" or "دليفري";
        UpdateOrderMode();
        OrderNumberText.Text = row.Number;
        CheckoutButton.Content = "حفظ التعديلات";
        UpdateCart();
    }

    private void ResetOrderEditing()
    {
        _editingOrderId = null;
        _editingOrderNumber = null;
        if (CheckoutButton is not null) CheckoutButton.Content = "إتمام البيع";
        if (OrderNumberText is not null) OrderNumberText.Text = $"#{_nextOrderNumber:0000}";
        _cart.Clear();
        _discountAmount = 0;
        _discountInputValue = 0;
        _deliveryFee = 0;
    }

    private void ShowOrderDetails(OrderListRow row)
    {
        var window = new Window
        {
            Title = $"تفاصيل الطلب {row.Number}",
            Width = 820,
            Height = 700,
            MinWidth = 720,
            MinHeight = 620,
            Owner = Window.GetWindow(this),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            WindowStyle = WindowStyle.SingleBorderWindow,
            ResizeMode = ResizeMode.CanResize,
            Background = new SolidColorBrush(Color.FromRgb(244, 247, 252)),
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI")
        };

        var root = new Grid { Margin = new Thickness(22) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(18),
            Margin = new Thickness(0, 0, 0, 14),
            BorderBrush = new SolidColorBrush(Color.FromRgb(229, 234, 243)),
            BorderThickness = new Thickness(1)
        };
        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titleStack = new StackPanel();
        titleStack.Children.Add(new TextBlock
        {
            Text = "تفاصيل الطلب",
            FontSize = 21,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(24, 36, 58))
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = $"{row.Type}  •  {row.Customer}",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(111, 125, 148)),
            Margin = new Thickness(0, 5, 0, 0)
        });
        headerGrid.Children.Add(titleStack);
        var numberBadge = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(234, 240, 255)),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 8, 14, 8),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = row.Number,
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(36, 87, 197))
            }
        };
        Grid.SetColumn(numberBadge, 1);
        headerGrid.Children.Add(numberBadge);
        header.Child = headerGrid;
        root.Children.Add(header);

        var detailsCard = new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14),
            Margin = new Thickness(0, 0, 0, 14),
            BorderBrush = new SolidColorBrush(Color.FromRgb(229, 234, 243)),
            BorderThickness = new Thickness(1)
        };
        var detailsGrid = new Grid();
        for (var i = 0; i < 4; i++)
            detailsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        detailsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        detailsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        UIElement InfoCell(string caption, string value, int column, int rowIndex)
        {
            var cell = new StackPanel { Margin = new Thickness(8, 7, 8, 7) };
            cell.Children.Add(new TextBlock
            {
                Text = caption,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(128, 140, 160))
            });
            cell.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(value) ? "—" : value,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(39, 52, 74)),
                Margin = new Thickness(0, 4, 0, 0)
            });
            Grid.SetColumn(cell, column);
            Grid.SetRow(cell, rowIndex);
            return cell;
        }

        detailsGrid.Children.Add(InfoCell("التاريخ", row.DateText, 0, 0));
        detailsGrid.Children.Add(InfoCell("الوقت", row.TimeText, 1, 0));
        detailsGrid.Children.Add(InfoCell("الحالة", row.Status, 2, 0));
        detailsGrid.Children.Add(InfoCell("طريقة الدفع", row.Payment == "—" ? "غير محدد" : row.Payment, 3, 0));
        detailsGrid.Children.Add(InfoCell("المبلغ قبل الخصم", row.SubtotalAmount.ToString("N2") + " ج.م", 0, 1));
        detailsGrid.Children.Add(InfoCell("الخصم", row.Discount.ToString("N2") + " ج.م", 1, 1));
        detailsGrid.Children.Add(InfoCell("رسوم التوصيل", row.DeliveryFee.ToString("N2") + " ج.م", 2, 1));
        detailsGrid.Children.Add(InfoCell("المبلغ المدفوع", row.ReceivedAmount.ToString("N2") + " ج.م", 3, 1));
        detailsCard.Child = detailsGrid;
        Grid.SetRow(detailsCard, 1);
        root.Children.Add(detailsCard);

        var itemsCard = new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 14),
            BorderBrush = new SolidColorBrush(Color.FromRgb(229, 234, 243)),
            BorderThickness = new Thickness(1)
        };
        var itemsLayout = new Grid();
        itemsLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        itemsLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        itemsLayout.Children.Add(new TextBlock
        {
            Text = "الأصناف",
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(24, 36, 58)),
            Margin = new Thickness(4, 0, 4, 10)
        });

        var grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            CanUserResizeRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            HorizontalGridLinesBrush = new SolidColorBrush(Color.FromRgb(235, 239, 245)),
            Background = Brushes.White,
            RowBackground = Brushes.White,
            AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(248, 250, 253)),
            BorderThickness = new Thickness(0),
            RowHeight = 42,
            ColumnHeaderHeight = 40,
            FontSize = 12,
            FlowDirection = FlowDirection.RightToLeft,
            ItemsSource = row.Items.Select(i => new
            {
                i.Name,
                Note = string.IsNullOrWhiteSpace(i.Note) ? "—" : i.Note,
                i.Quantity,
                Price = i.Price.ToString("N2") + " ج.م",
                Total = (i.Price * i.Quantity).ToString("N2") + " ج.م"
            }).ToList()
        };
        grid.ColumnHeaderStyle = new Style(typeof(DataGridColumnHeader))
        {
            Setters =
            {
                new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(242, 246, 252))),
                new Setter(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(76, 91, 115))),
                new Setter(Control.FontWeightProperty, FontWeights.SemiBold),
                new Setter(Control.BorderThicknessProperty, new Thickness(0)),
                new Setter(Control.PaddingProperty, new Thickness(8, 6, 8, 6)),
                new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Center)
            }
        };
        grid.Columns.Add(new DataGridTextColumn { Header = "الصنف", Binding = new System.Windows.Data.Binding("Name"), Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "ملاحظات", Binding = new System.Windows.Data.Binding("Note"), Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "الكمية", Binding = new System.Windows.Data.Binding("Quantity"), Width = new DataGridLength(0.8, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "سعر الوحدة", Binding = new System.Windows.Data.Binding("Price"), Width = new DataGridLength(1.2, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "الإجمالي", Binding = new System.Windows.Data.Binding("Total"), Width = new DataGridLength(1.2, DataGridLengthUnitType.Star) });
        Grid.SetRow(grid, 1);
        itemsLayout.Children.Add(grid);
        itemsCard.Child = itemsLayout;
        Grid.SetRow(itemsCard, 2);
        root.Children.Add(itemsCard);

        var footer = new Grid();
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var totals = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Border TotalCell(string caption, string value, bool emphasize = false)
        {
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = caption,
                FontSize = 10,
                Foreground = new SolidColorBrush(Color.FromRgb(125, 137, 157))
            });
            stack.Children.Add(new TextBlock
            {
                Text = value,
                FontSize = emphasize ? 19 : 14,
                FontWeight = FontWeights.Bold,
                Foreground = emphasize
                    ? new SolidColorBrush(Color.FromRgb(36, 87, 197))
                    : new SolidColorBrush(Color.FromRgb(39, 52, 74)),
                Margin = new Thickness(0, 4, 0, 0)
            });
            return new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(248, 250, 253)),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 8, 0),
                Child = stack
            };
        }

        totals.Children.Add(TotalCell("الباقي", row.ChangeAmount.ToString("N2") + " ج.م"));
        totals.Children.Add(TotalCell("الإجمالي النهائي", row.TotalAmount.ToString("N2") + " ج.م", true));
        footer.Children.Add(totals);

        var footerActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        var canEdit = row.Type is "تيك أواي" or "دليفري";
        if (row.Type == "صالة" && row.TableId.HasValue &&
            row.Status is not ("completed" or "cancelled"))
        {
            var table = _diningTables.FirstOrDefault(t => t.Id == row.TableId.Value);
            canEdit = table is not null &&
                      !table.Status.Equals("available", StringComparison.OrdinalIgnoreCase);
        }
        else if (row.Type == "صالة")
        {
            canEdit = false;
        }

        if (canEdit)
        {
            var edit = new Button
            {
                Content = "تعديل الطلب",
                MinWidth = 140,
                Height = 44,
                Padding = new Thickness(18, 8, 18, 8),
                Background = new SolidColorBrush(Color.FromRgb(22, 134, 83)),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Cursor = System.Windows.Input.Cursors.Hand,
                Margin = new Thickness(12, 0, 0, 0)
            };
            edit.Click += (_, _) =>
            {
                window.Close();
                OpenOrderForEditing(row);
            };
            footerActions.Children.Add(edit);
        }

        var print = new Button
        {
            Content = "طباعة الإيصال",
            MinWidth = 150,
            Height = 44,
            Padding = new Thickness(18, 8, 18, 8),
            Background = new SolidColorBrush(Color.FromRgb(36, 87, 197)),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Cursor = System.Windows.Input.Cursors.Hand,
            Margin = new Thickness(12, 0, 0, 0)
        };
        print.Click += (_, _) => PrintReceipt(row);
        footerActions.Children.Add(print);
        Grid.SetColumn(footerActions, 1);
        footer.Children.Add(footerActions);
        Grid.SetRow(footer, 3);
        root.Children.Add(footer);

        window.Content = root;
        window.ShowDialog();
    }

    private void PrintReceipt(OrderListRow row)
    {
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true) return;

        var pageWidth = dialog.PrintableAreaWidth;
        var pageHeight = dialog.PrintableAreaHeight;
        if (pageWidth <= 0 || pageHeight <= 0)
        {
            MessageBox.Show("تعذر قراءة مساحة الطباعة من الطابعة المحددة.", "الطباعة", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var receiptWidth = Math.Min(300d, pageWidth * 0.92d);
        var receipt = new StackPanel
        {
            Width = receiptWidth,
            FlowDirection = FlowDirection.RightToLeft,
            Background = Brushes.White,
            Margin = new Thickness(8)
        };
        TextBlock Line(string value, double size = 12, bool bold = false) => new TextBlock
        {
            Text = value,
            FontSize = size,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Right,
            Margin = new Thickness(2, 3, 2, 3),
            Foreground = Brushes.Black
        };
        receipt.Children.Add(new TextBlock { Text = "EG SOFT", FontSize = 22, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center, Margin = new Thickness(2, 4, 2, 8), Foreground = Brushes.Black });
        receipt.Children.Add(Line($"رقم الطلب: {row.Number}", 14, true));
        receipt.Children.Add(Line($"التاريخ: {row.DateText}    الوقت: {row.TimeText}"));
        receipt.Children.Add(Line($"النوع: {row.Type}"));
        receipt.Children.Add(Line($"العميل: {row.Customer}"));
        receipt.Children.Add(Line(new string('—', 30)));
        foreach (var item in row.Items)
        {
            receipt.Children.Add(Line(item.Name, 12, true));
            receipt.Children.Add(Line($"{item.Quantity} × {item.Price:N2} = {(item.Quantity * item.Price):N2} ج.م"));
            if (!string.IsNullOrWhiteSpace(item.Note))
                receipt.Children.Add(Line("ملاحظة: " + item.Note, 10));
        }
        receipt.Children.Add(Line(new string('—', 30)));
        receipt.Children.Add(Line($"قبل الخصم: {row.SubtotalAmount:N2} ج.م"));
        receipt.Children.Add(Line($"الخصم: {row.Discount:N2} ج.م"));
        receipt.Children.Add(Line($"رسوم التوصيل: {row.DeliveryFee:N2} ج.م"));
        receipt.Children.Add(Line($"المدفوع: {row.ReceivedAmount:N2} ج.م"));
        receipt.Children.Add(Line($"الباقي: {row.ChangeAmount:N2} ج.م"));
        receipt.Children.Add(Line($"الإجمالي: {row.TotalAmount:N2} ج.م", 16, true));
        receipt.Children.Add(Line("شكرًا لزيارتكم", 11, true));

        receipt.Measure(new Size(receiptWidth, double.PositiveInfinity));
        var desired = receipt.DesiredSize;
        var scale = Math.Min(1d, Math.Min((pageWidth - 12d) / Math.Max(1d, desired.Width), (pageHeight - 12d) / Math.Max(1d, desired.Height)));
        var visual = new Viewbox
        {
            Width = desired.Width * scale,
            Height = desired.Height * scale,
            Stretch = Stretch.Fill,
            Child = receipt
        };
        visual.Measure(new Size(visual.Width, visual.Height));
        visual.Arrange(new Rect(0, 0, visual.Width, visual.Height));
        dialog.PrintVisual(visual, $"EG SOFT - {row.Number}");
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

    private async Task RefreshActiveHallOrderAsync(TableSummaryDto table)
    {
        try
        {
            using var response = await ApiSession.Client.GetAsync($"api/pos/tables/{table.Id}/active-order");
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                _orders.Remove(_orders.FirstOrDefault(o => o.TableId == table.Id && o.Type == "صالة")!);
                return;
            }
            response.EnsureSuccessStatusCode();
            var order = await response.Content.ReadFromJsonAsync<DbOrderDto>();
            if (order is null) return;
            _orders.Remove(_orders.FirstOrDefault(o => o.TableId == table.Id && o.Type == "صالة")!);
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
        }
        catch (Exception ex)
        {
            MessageBox.Show("تعذر تحميل طلب الطاولة مباشرة من قاعدة البيانات: " + ex.Message, "الصالة", MessageBoxButton.OK, MessageBoxImage.Error);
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