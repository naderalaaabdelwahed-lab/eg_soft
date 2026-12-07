using System.Globalization;
using System.Net.Http;
using System.Net.Http.Json;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EGPOS.Desktop.Theme;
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

    private sealed record PosOrderRequest(string OrderType, Guid? TableId, decimal Discount, decimal DeliveryFee, string? Notes, List<PosOrderItemRequest> Items, string? PaymentMethod = null, decimal AmountReceived = 0, bool Paid = false);
    private sealed record PosOrderItemRequest(Guid ProductId, int Quantity);
    private sealed class DbOrderDto { public Guid Id {get;set;} public long Number {get;set;} public string OrderType {get;set;}=""; public string Status {get;set;}=""; public string? Notes {get;set;} public decimal Subtotal {get;set;} public decimal Discount {get;set;} public decimal Tax {get;set;} public decimal Total {get;set;} public DateTime CreatedAt {get;set;} public string TableNumber {get;set;}=""; public decimal DeliveryFee {get;set;} public string PaymentMethod {get;set;}=""; public decimal ReturnedAmount {get;set;} public string ReturnStatus {get;set;}=""; public List<DbOrderItemDto> Items {get;set;}=[]; }
    private sealed class DbOrderItemDto { public Guid Id {get;set;} public string Name {get;set;}=""; public decimal Quantity {get;set;} public decimal Price {get;set;} }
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
    private decimal _taxRate;
    private string _shopName = "EG SOFT";
    private string _shopAddress = string.Empty;
    private string _shopPhone = string.Empty;
    private string _shopTaxNumber = string.Empty;
    private bool _shiftServiceReady = true;
    private Guid? _openShiftId;
    private string? _shiftMessage;
    private decimal _discountAmount;
    private decimal _deliveryFee;
    private int _nextOrderNumber = 1;
    private int _tableSaveVersion;
    private bool _tableSaveWorkerRunning;
    private int _lastTableSavedVersion;

    private sealed class OrderListRow
    {
        public Guid OrderId { get; init; }
        public string Number { get; init; } = string.Empty;
        public string Type { get; init; } = string.Empty;
        public string Customer { get; init; } = string.Empty;
        public string Total { get; init; } = string.Empty;
        public decimal TotalAmount { get; init; }
        public string Status { get; init; } = string.Empty;
        public decimal Discount { get; init; }
        public decimal Tax { get; init; }
        public decimal DeliveryFee { get; init; }
        public string ReturnStatus { get; init; } = string.Empty;
        public string Payment { get; init; } = string.Empty;
        public List<(string Name,int Quantity,decimal Price)> Items { get; init; } = [];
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
        _ = LoadShiftAsync();
    }

    private void Management_Click(object sender, RoutedEventArgs e)
    {
        NavigationService?.Navigate(new DashboardPage());
    }

    private async void RefreshTablesTotal_Click(object sender, RoutedEventArgs e) =>
        await RefreshTablesCountAsync();

    private async Task RefreshTablesCountAsync()
    {
        try
        {
            var tables = await ApiSession.GetFromJsonAsync<List<TableSummaryDto>>("api/dining/tables");
            _diningTables.Clear();
            if (tables is not null) _diningTables.AddRange(tables);
            TablesTotalText.Text = _diningTables.Count.ToString();
            TablesRefreshText.Text = $"آخر تحديث: {DateTime.Now:hh:mm tt}";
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
        _orderMode = mode;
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
            button.Background = selected ? Palette.Accent : Brushes.Transparent;
            button.Foreground = selected ? Palette.AppBg : Palette.TextSecondary;
        }

        if (DeliveryDetailsPanel is not null) DeliveryDetailsPanel.Visibility = (_orderMode == "الدليفري" || _orderMode == "التيك أواي") ? Visibility.Visible : Visibility.Collapsed;
        if (DeliveryFeeBox is not null) DeliveryFeeBox.Visibility = _orderMode == "الدليفري" ? Visibility.Visible : Visibility.Collapsed;
        if (DeliveryAddressBox is not null) DeliveryAddressBox.Visibility = _orderMode == "الدليفري" ? Visibility.Visible : Visibility.Collapsed;
        bool hallOverview = _orderMode == "الصالة" && !_hallOrderEntry;
        HallWorkspace.Visibility = hallOverview ? Visibility.Visible : Visibility.Collapsed;
        PosWorkspace.Visibility = (_orderMode == "الكل" || _orderMode == "المبيعات" || hallOverview) ? Visibility.Collapsed : Visibility.Visible;
        AllOrdersWorkspace.Visibility = _orderMode == "الكل" ? Visibility.Visible : Visibility.Collapsed;
        SalesWorkspace.Visibility = _orderMode == "المبيعات" ? Visibility.Visible : Visibility.Collapsed;
        if (_orderMode == "الصالة") { if (hallOverview) RenderHallTables(); else OrderModeText.Text = $"طلب صالة — طاولة {_selectedHallTable?.TableNumber ?? "—"}"; }
        if (_orderMode == "الكل") _ = LoadDatabaseOrdersAsync();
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
            Background = selected ? Palette.Accent : Palette.SurfaceAlt,
            Foreground = selected ? Palette.AppBg : Palette.TextSecondary,
            BorderThickness = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        button.Click += Category_Click;
        CategoryPanel.Children.Add(button);
    }

    private void RenderProducts()
    {
        ProductsPanel.Children.Clear();
        foreach (var product in _products)
        {
            var card = new StackPanel { MinHeight = 74 };
            card.Children.Add(new TextBlock
            {
                Text = product.Name,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Palette.TextPrimary,
                TextWrapping = TextWrapping.Wrap
            });
            card.Children.Add(new TextBlock
            {
                Text = $"{product.SalePrice:N2} ج.م",
                Foreground = Palette.Accent,
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 10, 0, 0)
            });

            var button = new Button
            {
                Style = (Style)FindResource("ProductTile"),
                Tag = product,
                Content = card,
                MinHeight = 86,
                MaxHeight = 120
            };
            button.Click += Product_Click;
            ProductsPanel.Children.Add(button);
        }
        FilterProducts();
    }

    private void Product_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ProductDto product }) return;
        var existing = _cart.FirstOrDefault(x => x.ProductId == product.Id);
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
            item.Background = selected ? Palette.Accent : Palette.SurfaceAlt;
            item.Foreground = selected ? Palette.AppBg : Palette.TextSecondary;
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

        var input = new TextBox { Text = _discountAmount.ToString("0.##", CultureInfo.CurrentCulture), Margin = new Thickness(0, 12, 0, 12), Padding = new Thickness(8), FontSize = 16 };
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = $"قيمة الخصم (الحد الأقصى {GetSubtotal():N2} ج.م):", FontSize = 14, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        var apply = new Button { Content = "تطبيق", Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(0, 0, 8, 0), Background = Palette.Accent, Foreground = Palette.AppBg, BorderThickness = new Thickness(0) };
        var cancel = new Button { Content = "إلغاء", Padding = new Thickness(16, 8, 16, 8) };
        buttons.Children.Add(apply); buttons.Children.Add(cancel); panel.Children.Add(buttons);
        var dialog = new Window { Title = "تحديد خصم", Width = 360, Height = 190, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = Window.GetWindow(this), Content = panel, ResizeMode = ResizeMode.NoResize };
        apply.Click += (_, _) =>
        {
            if (!decimal.TryParse(input.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var value) && !decimal.TryParse(input.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out value))
            { MessageBox.Show("اكتب قيمة خصم صحيحة."); return; }
            if (value < 0 || value > GetSubtotal())
            { MessageBox.Show("الخصم يجب أن يكون بين صفر وإجمالي الأصناف."); return; }
            _discountAmount = value; dialog.DialogResult = true;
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
            item.Background = selected ? Palette.AccentSoft : Palette.SurfaceAlt;
            item.Foreground = selected ? Palette.Accent : Palette.TextSecondary;
        }
    }

    private async void Checkout_Click(object sender, RoutedEventArgs e)
    {
        if (_cart.Count == 0) { MessageBox.Show("أضف صنفًا واحدًا على الأقل قبل إتمام البيع."); return; }
        if (_openShiftId is null)
        {
            var go = MessageBox.Show("لا توجد وردية مفتوحة. لازم تفتح وردية أولًا حتى يُحتسب البيع في درج النقدية.\nهل تريد الانتقال إلى شاشة الخزينة والورديات؟",
                "وردية غير مفتوحة", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (go == MessageBoxResult.Yes) NavigationService?.Navigate(new CashManagementPage());
            return;
        }
        var orderType = _orderMode == "الصالة" ? "dine_in" : _orderMode == "الدليفري" ? "delivery" : "takeaway";
        var customerName = DeliveryCustomerBox?.Text?.Trim();
        var phone = DeliveryPhoneBox?.Text?.Trim();
        var address = DeliveryAddressBox?.Text?.Trim();
        if (_orderMode == "الدليفري" && (string.IsNullOrWhiteSpace(customerName) || string.IsNullOrWhiteSpace(phone) || string.IsNullOrWhiteSpace(address))) { MessageBox.Show("الدليفري يتطلب اسم العميل ورقم الهاتف والعنوان."); return; }
        var orderNotes = string.Join(" | ", new[]{customerName,phone,address}.Where(s=>!string.IsNullOrWhiteSpace(s))) + string.Join(" ", _cart.Where(i=>!string.IsNullOrWhiteSpace(i.Note)).Select(i=>$"[{i.Name}: {i.Note}]"));
        var paymentKey = _paymentMode == "نقدي" ? "cash" : _paymentMode == "فيزا" ? "card" : "wallet";
        var payload = new PosOrderRequest(orderType, _orderMode == "الصالة" ? _selectedHallTable?.Id : null, _discountAmount, _orderMode == "الدليفري" ? _deliveryFee : 0, orderNotes, _cart.Select(i => new PosOrderItemRequest(i.ProductId,i.Quantity)).ToList(), paymentKey, GetTotal(), true);
        try { var response = await ApiSession.Client.PostAsJsonAsync("api/pos/orders",payload); if(!response.IsSuccessStatusCode){MessageBox.Show("فشل حفظ الطلب في قاعدة البيانات. لم يتم تسجيله.","خطأ",MessageBoxButton.OK,MessageBoxImage.Error);return;} }
        catch(Exception ex){MessageBox.Show("فشل حفظ الطلب: "+ex.Message,"خطأ",MessageBoxButton.OK,MessageBoxImage.Error);return;}
        var row = new OrderListRow { Number = $"#{_nextOrderNumber++:0000}", Type=_orderMode, Customer=_orderMode=="الدليفري"?(DeliveryCustomerBox?.Text??"عميل دليفري"):_selectedHallTable is null?"—":$"طاولة {_selectedHallTable.TableNumber}", Total=GetTotal().ToString("N2")+" ج.م", TotalAmount=GetTotal(), Status="مفتوح", CreatedAt=DateTime.Now.ToString("dd/MM/yyyy HH:mm"),CreatedAtLocal=DateTime.Now,Discount=_discountAmount,Tax=GetTax(),DeliveryFee=_orderMode=="الدليفري"?_deliveryFee:0,Payment=_paymentMode,Items=_cart.Select(i=>(i.Name,i.Quantity,i.Price)).ToList()};
        await LoadDatabaseOrdersAsync(); var result=MessageBox.Show("تم حفظ الطلب في قاعدة البيانات. هل تريد طباعة الإيصال؟","تم تسجيل الطلب",MessageBoxButton.YesNo,MessageBoxImage.Question);if(result==MessageBoxResult.Yes)PrintReceipt(row);
        _cart.Clear();if(_selectedHallTable is not null)_tableCarts.Remove(_selectedHallTable.Id);_discountAmount=0;_deliveryFee=0;if(DeliveryFeeBox is not null)DeliveryFeeBox.Text="0";UpdateCart();await RefreshTablesCountAsync();BackToHall_Click(sender,e);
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
                var type=o.OrderType=="dine_in"?"صالة":o.OrderType=="delivery"?"دليفري":"تيك أواي";
                var customer=o.OrderType=="dine_in"&&!string.IsNullOrWhiteSpace(o.TableNumber)?$"طاولة {o.TableNumber}":o.Notes?.Split("|").FirstOrDefault()?.Trim()??"—";
                _orders.Add(new OrderListRow { Number=$"#{o.Number:0000}",Type=type,Customer=customer,Total=o.Total.ToString("N2")+" ج.م",TotalAmount=o.Total,Status=o.Status,CreatedAt=o.CreatedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm"),CreatedAtLocal=o.CreatedAt.ToLocalTime(),Discount=o.Discount,DeliveryFee=o.DeliveryFee,Tax=o.Tax,Payment=string.IsNullOrWhiteSpace(o.PaymentMethod)?"—":(o.PaymentMethod=="cash"?"نقدي":o.PaymentMethod=="card"?"فيزا":"محفظة"),OrderId=o.Id,ReturnStatus=o.ReturnStatus,Items=o.Items.Select(i=>(i.Name,Convert.ToInt32(i.Quantity),i.Price)).ToList() });
            }
            _nextOrderNumber=_orders.Count==0?1:_orders.Max(o=>int.TryParse(o.Number.TrimStart("#"),out var n)?n:0)+1;
            RefreshOrdersView();
            if(_orderMode=="الصالة"&&!_hallOrderEntry)RenderHallTables();
        } catch(Exception ex) { MessageBox.Show("تعذر تحميل الطلبات من قاعدة البيانات: "+ex.Message); }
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
        if (OrdersGrid.SelectedItem is OrderListRow row) ShowOrderDetails(row);
    }

    private void ShowOrderDetails(OrderListRow row)
    {
        var panel = new StackPanel { Margin=new Thickness(16) };
        panel.Children.Add(new TextBlock { Text=$"تفاصيل الطلب {row.Number}", FontSize=20, FontWeight=FontWeights.Bold, Margin=new Thickness(0,0,0,10) });
        panel.Children.Add(new TextBlock { Text=$"النوع: {row.Type} | {row.Customer}\nالتاريخ: {row.CreatedAt}\nالحالة: {row.Status}\nالدفع: {row.Payment}\nالخصم: {row.Discount:N2} ج.م\nرسوم التوصيل: {row.DeliveryFee:N2} ج.م", TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,0,0,12) });
        var grid=new DataGrid { AutoGenerateColumns=false, IsReadOnly=true, Height=180, ItemsSource=row.Items.Select(i=>new {i.Name,i.Quantity,Price=i.Price.ToString("N2"),Total=(i.Price*i.Quantity).ToString("N2")}).ToList() };
        grid.Columns.Add(new DataGridTextColumn{Header="الصنف",Binding=new System.Windows.Data.Binding("Name"),Width=2});
        grid.Columns.Add(new DataGridTextColumn{Header="الكمية",Binding=new System.Windows.Data.Binding("Quantity"),Width=1});
        grid.Columns.Add(new DataGridTextColumn{Header="السعر",Binding=new System.Windows.Data.Binding("Price"),Width=1});
        grid.Columns.Add(new DataGridTextColumn{Header="الإجمالي",Binding=new System.Windows.Data.Binding("Total"),Width=1});
        panel.Children.Add(grid);
        panel.Children.Add(new TextBlock{Text=$"الإجمالي: {row.Total}",FontSize=18,FontWeight=FontWeights.Bold,Margin=new Thickness(0,12,0,8)});
        var print=new Button{Content="طباعة الإيصال",Padding=new Thickness(12),Background=Palette.Accent,Foreground=Palette.AppBg};
        print.Click+=(_,_)=>PrintReceipt(row);
        var buttonBar=new StackPanel{Orientation=Orientation.Horizontal};
        buttonBar.Children.Add(print);
        if (row.Status is "completed" or "served")
        {
            var ret=new Button{Content="إرجاع أصناف",Padding=new Thickness(12),Margin=new Thickness(8,0,0,0),Tag=row};
            ret.Click+=ReturnItems_Click;
            buttonBar.Children.Add(ret);
        }
        panel.Children.Add(buttonBar);
        new Window{Title="تفاصيل الطلب",Width=650,Height=520,Owner=Window.GetWindow(this),WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=panel}.ShowDialog();
    }

    private void PrintReceipt(OrderListRow row)
    {
        var dlg = new PrintDialog();
        if (dlg.ShowDialog() != true) return;

        var receipt = new StackPanel { Width = 300, FlowDirection = FlowDirection.RightToLeft, Margin = new Thickness(6) };
        var shop = string.IsNullOrWhiteSpace(_shopName) ? "EG SOFT" : _shopName;

        receipt.Children.Add(new TextBlock { Text = shop, FontSize = 20, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center });
        if (!string.IsNullOrWhiteSpace(_shopAddress))
            receipt.Children.Add(new TextBlock { Text = _shopAddress, FontSize = 11, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(_shopPhone))
            receipt.Children.Add(new TextBlock { Text = "هاتف: " + _shopPhone, FontSize = 11, TextAlignment = TextAlignment.Center });
        if (!string.IsNullOrWhiteSpace(_shopTaxNumber))
            receipt.Children.Add(new TextBlock { Text = "الرقم الضريبي: " + _shopTaxNumber, FontSize = 11, TextAlignment = TextAlignment.Center });
        receipt.Children.Add(new TextBlock { Text = "--------------------------------", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 6) });

        receipt.Children.Add(new TextBlock { Text = $"فاتورة {row.Number}\n{row.CreatedAt}\n{row.Type} - {row.Customer}", TextWrapping = TextWrapping.Wrap });
        receipt.Children.Add(new TextBlock { Text = "--------------------------------", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 6) });

        foreach (var i in row.Items)
            receipt.Children.Add(new TextBlock { Text = $"{i.Name}\n{i.Quantity} × {i.Price:N2} = {(i.Quantity * i.Price):N2} ج.م", FontSize = 12 });

        receipt.Children.Add(new TextBlock { Text = "--------------------------------", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 6) });
        receipt.Children.Add(new TextBlock
        {
            Text = $"المجموع: {row.TotalAmount - row.Tax - row.DeliveryFee + row.Discount:N2} ج.م\n"
                 + $"الخصم: {row.Discount:N2} ج.م\n"
                 + $"رسوم التوصيل: {row.DeliveryFee:N2} ج.م\n"
                 + $"الضريبة: {row.Tax:N2} ج.م\n"
                 + $"الإجمالي: {row.TotalAmount:N2} ج.م\n"
                 + $"طريقة الدفع: {row.Payment}",
            FontSize = 12
        });
        if (!string.IsNullOrEmpty(row.ReturnStatus))
            receipt.Children.Add(new TextBlock
            {
                Text = row.ReturnStatus == "full" ? "هذه الفاتورة مرتجعة بالكامل" : "هذه الفاتورة مرتجعة جزئيًا",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 4, 0, 0)
            });

        var qr = ReceiptQr.Create(ReceiptQr.BuildPayload(shop, row.Number, row.CreatedAtLocal, row.TotalAmount, row.Tax, _shopTaxNumber));
        if (qr is not null)
        {
            receipt.Children.Add(new System.Windows.Controls.Image
            {
                Source = qr,
                Width = 110,
                Height = 110,
                Margin = new Thickness(0, 10, 0, 4),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            receipt.Children.Add(new TextBlock { Text = "امسح الكود لمراجعة الفاتورة", FontSize = 9.5, TextAlignment = TextAlignment.Center, Foreground = Brushes.Gray });
        }

        dlg.PrintVisual(receipt, shop + " receipt");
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
            SalesBreakdownText.Text="التقرير مرتبط بالطلبات المكتملة/المقدمة المسجلة في قاعدة البيانات.";
        } catch(Exception ex) { SalesBreakdownText.Text="تعذر تحميل تقرير المبيعات: "+ex.Message; }
    }
    private void LoadSalesSummary() => _ = LoadSalesSummaryAsync();

    private decimal GetSubtotal() => _cart.Sum(x => x.Price * x.Quantity);
    private decimal GetTax() => Math.Round(Math.Max(0, GetSubtotal() - _discountAmount) * _taxRate / 100m, 2, MidpointRounding.AwayFromZero);
    private decimal GetTotal() => Math.Max(0, GetSubtotal() - _discountAmount + (_orderMode == "الدليفري" ? _deliveryFee : 0) + GetTax());

    private void UpdateCart()
    {
        CartPanel.Children.Clear();
        if (_cart.Count == 0)
        {
            CartPanel.Children.Add(new TextBlock { Text = "السلة فارغة — اختار منتجات من المنيو", Foreground = Palette.TextMuted, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 35, 0, 0) });
        }
        foreach (var item in _cart)
        {
            var row = new Grid { Margin = new Thickness(0, 7, 0, 7) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var details = new StackPanel();
            details.Children.Add(new TextBlock { Text = item.Name, FontWeight = FontWeights.SemiBold, Foreground = Palette.TextPrimary });
            details.Children.Add(new TextBlock { Text = $"{item.Price:N2} × {item.Quantity} = {item.Price * item.Quantity:N2} ج.م", FontSize = 11, Foreground = Palette.TextMuted, Margin = new Thickness(0, 3, 0, 0) });
            if (!string.IsNullOrWhiteSpace(item.Note)) details.Children.Add(new TextBlock { Text = "ملاحظة: " + item.Note, Foreground = Palette.Warning, FontSize = 11 });
            details.MouseLeftButtonDown += (_, ev) => { if (ev.ClickCount == 2) EditItemNote(item); };
            details.ToolTip = "اضغط مرتين لإضافة تعليق";
            Grid.SetColumn(details, 0);
            row.Children.Add(details);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var qtyBox = new TextBox { Text = item.Quantity.ToString(), Width = 44, Height = 30, TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(2), Tag = item };
            qtyBox.LostFocus += (_, _) => { if (int.TryParse(qtyBox.Text, out var q) && q > 0) item.Quantity = q; else qtyBox.Text = item.Quantity.ToString(); UpdateCart(); };
            var minus = new Button { Content = "−", Tag = item, Height = 30, Width = 30, Padding = new Thickness(0), Margin = new Thickness(2) };
            minus.Click += (_, _) => { if (item.Quantity > 1) item.Quantity--; else _cart.Remove(item); UpdateCart(); };
            var plus = new Button { Content = "+", Tag = item, Height = 30, Width = 30, Padding = new Thickness(0), Margin = new Thickness(2) };
            plus.Click += (_, _) => { item.Quantity++; UpdateCart(); };
            var remove = new Button { Content = "×", Tag = item, Height = 30, Width = 30, Padding = new Thickness(0), Margin = new Thickness(2), Foreground = Palette.Danger, Background = Palette.DangerSoft };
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
        if (TaxLineText is not null) TaxLineText.Text = _taxRate > 0 ? $"الضريبة ({_taxRate:0.##}%): {GetTax():N2} ج.م" : "الضريبة: غير مطبقة على هذا الفرع";
        SaveSelectedTableCart();
        if (_orderMode == "الصالة" && _selectedHallTable is not null && _cart.Count > 0) QueueTableOrderSave();
        if (_orderMode == "الصالة" && !_hallOrderEntry && HallPreviewPanel is not null) RenderHallPreview();
    }

    // Autosave for the table cart. The cart of the selected table is pushed to the
    // server shortly after it changes so a crash or a closed window does not lose the
    // order that is being taken. Only the newest version is written; older ones are
    // skipped while a save is already running.
    private void QueueTableOrderSave()
    {
        if (_selectedHallTable is null || _cart.Count == 0) return;
        _tableSaveVersion++;
        if (_tableSaveWorkerRunning) return;
        _tableSaveWorkerRunning = true;
        _ = RunTableSaveWorkerAsync();
    }

    private async Task RunTableSaveWorkerAsync()
    {
        try
        {
            while (_lastTableSavedVersion != _tableSaveVersion)
            {
                var version = _tableSaveVersion;
                var table = _selectedHallTable;
                if (table is null) break;
                var items = _cart.Select(i => new PosOrderItemRequest(i.ProductId, i.Quantity)).ToList();
                if (items.Count == 0) { _lastTableSavedVersion = version; break; }
                var payload = new PosOrderRequest("dine_in", table.Id, _discountAmount, 0, null, items, null, 0, false);
                try
                {
                    using var response = await ApiSession.Client.PostAsJsonAsync("api/pos/orders", payload);
                }
                catch (Exception)
                {
                    // The cashier keeps working; the next change retries.
                }
                _lastTableSavedVersion = version;
            }
        }
        finally
        {
            _tableSaveWorkerRunning = false;
        }
    }

    private void SaveSelectedTableCart()
    {
        if (_orderMode == "الصالة" && _selectedHallTable is not null)
            _tableCarts[_selectedHallTable.Id] = _cart.Select(x => new CartItem(x.ProductId, x.Name, x.Price) { Quantity = x.Quantity }).ToList();
    }

    private void RenderHallTables()
    {
        if (HallTablesGrid is null) return;
        HallTablesGrid.Children.Clear();
        HallStatusSummary.Text = $"الإجمالي {_diningTables.Count} | ضغطة واحدة للعرض، ضغطتان لفتح الطلب";
        HallTablesGrid.Columns = Math.Clamp((int)Math.Ceiling(Math.Sqrt(Math.Max(1, _diningTables.Count) * 1.25)), 3, 8);
        foreach (var table in _diningTables)
        {
            bool localOrder = (_tableCarts.TryGetValue(table.Id, out var items) && items.Count > 0) || GetSavedHallOrderCart(table).Count > 0;
            var status = localOrder ? "مشغولة (طلب محلي)" : table.Status switch
            {
                "available" => "متاحة",
                "occupied" => "مشغولة",
                "reserved" => "محجوزة",
                _ => table.Status
            };
            var occupied = localOrder || table.Status.Equals("occupied", StringComparison.OrdinalIgnoreCase);
            var reserved = table.Status.Equals("reserved", StringComparison.OrdinalIgnoreCase);
            var accent = occupied ? Palette.Danger : reserved ? Palette.Warning : Palette.Success;
            var surface = occupied ? Palette.DangerSoft : reserved ? Palette.WarningSoft : Palette.SuccessSoft;
            var selected = _selectedHallTable?.Id == table.Id;
            var cardContent = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            cardContent.Children.Add(new TextBlock { Text = table.TableNumber, FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Palette.TextPrimary, HorizontalAlignment = HorizontalAlignment.Center });
            cardContent.Children.Add(new TextBlock { Text = status, FontSize = 11, Foreground = accent, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) });
            var card = new Button
            {
                Content = cardContent,
                Tag = table,
                Style = (Style)FindResource("TableTile"),
                Background = surface,
                BorderBrush = selected ? Palette.Accent : Palette.BorderSoft,
                BorderThickness = selected ? new Thickness(2) : new Thickness(1)
            };
            card.Click += HallTable_Click;
            card.PreviewMouseLeftButtonDown += HallTable_PreviewMouseLeftButtonDown;
            HallTablesGrid.Children.Add(card);
        }
        if (_selectedHallTable is null) { SelectedHallTableNumber.Text = "—"; HallOrderTitle.Text = "طلب الطاولة"; HallOrderHint.Text = "اختار طاولة لعرض الطلب"; HallPreviewPanel.Children.Clear(); HallPreviewTotal.Text = "إجمالي الطلب: 0.00 ج.م"; }
        else RenderHallPreview();
    }

    private List<CartItem> GetSavedHallOrderCart(TableSummaryDto table)
    {
        var order=_orders.FirstOrDefault(o=>o.Type=="صالة"&&o.Customer==$"طاولة {table.TableNumber}"&&(o.Status=="open"||o.Status=="held"||o.Status=="sent"||o.Status=="preparing"||o.Status=="ready"));
        if(order is null)return [];
        return order.Items.Select(i=>{var product=_products.FirstOrDefault(p=>p.Name==i.Name);return new CartItem(product?.Id??Guid.Empty,i.Name,i.Price){Quantity=i.Quantity};}).ToList();
    }
    private void HallTable_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: TableSummaryDto table }) return;
        SaveSelectedTableCart();
        _selectedHallTable = table;
        _cart.Clear();
        if (_tableCarts.TryGetValue(table.Id, out var saved))
            _cart.AddRange(saved.Select(x => new CartItem(x.ProductId, x.Name, x.Price) { Quantity = x.Quantity }));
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

    private void OpenHallTableForOrder()
    {
        _hallOrderEntry = true;
        _orderMode = "الصالة";
        _cart.Clear();
        if (_tableCarts.TryGetValue(_selectedHallTable!.Id, out var saved))
            _cart.AddRange(saved.Select(x => new CartItem(x.ProductId, x.Name, x.Price) { Quantity = x.Quantity }));
        else _cart.AddRange(GetSavedHallOrderCart(_selectedHallTable));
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
        List<CartItem> items = _selectedHallTable is null ? new List<CartItem>() : _tableCarts.TryGetValue(_selectedHallTable.Id, out var cart) ? cart : GetSavedHallOrderCart(_selectedHallTable);
        if (items.Count == 0)
        {
            HallPreviewPanel.Children.Add(new TextBlock { Text = "لا يوجد طلب محلي على هذه الطاولة. ضغطتان على الطاولة لبدء الطلب.", Foreground = Palette.TextMuted, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(12,25,12,25), TextWrapping = TextWrapping.Wrap });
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

    private void HallAction_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedHallTable is null) { MessageBox.Show("اختار طاولة أولًا.", "الصالة", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        if (sender is Button button && button.Tag?.ToString() == "cash")
        {
            if (_cart.Count == 0)
            {
                if (_tableCarts.TryGetValue(_selectedHallTable.Id, out var local))
                    _cart.AddRange(local.Select(x=>new CartItem(x.ProductId,x.Name,x.Price){Quantity=x.Quantity}));
                else _cart.AddRange(GetSavedHallOrderCart(_selectedHallTable));
                UpdateCart();
            }
            if (_cart.Count == 0) MessageBox.Show("الطاولة لا تحتوي طلبًا محفوظًا أو محليًا.", "سداد", MessageBoxButton.OK, MessageBoxImage.Information);
            else Checkout_Click(sender, e);
            return;
        }
        if (sender is Button moveButton && moveButton.Tag?.ToString() is "move-item" or "move-table")
        {
            NavigationService?.Navigate(new TransferPage(_selectedHallTable.TableNumber));
            return;
        }
        var action = sender is Button b ? b.Tag?.ToString() ?? b.Content?.ToString() : "إجراء";
        MessageBox.Show($"إجراء «{action}» للطاولة {_selectedHallTable.TableNumber} غير مربوط بعد بدورة الطلبات المحفوظة.", "الصالة", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ---------------------------------------------------------------------
    // Shift (cash drawer) state
    // ---------------------------------------------------------------------
    private sealed class PosSettingsDto
    {
        public decimal TaxRate { get; set; }
        public string ShopName { get; set; } = string.Empty;
        public string ShopAddress { get; set; } = string.Empty;
        public string ShopPhone { get; set; } = string.Empty;
        public string ShopTaxNumber { get; set; } = string.Empty;
    }

    private sealed class CurrentShiftDto
    {
        public bool Ready { get; set; }
        public string? Message { get; set; }
        public ShiftDto? Shift { get; set; }
    }

    private sealed class ShiftDto
    {
        public Guid Id { get; set; }
        public DateTimeOffset OpenedAt { get; set; }
        public decimal OpeningFloat { get; set; }
        public string OpenedBy { get; set; } = string.Empty;
        public decimal ExpectedCash { get; set; }
        public int Orders { get; set; }
        public decimal TotalSales { get; set; }
        public decimal CashSales { get; set; }
        public decimal OtherSales { get; set; }
        public decimal Refunds { get; set; }
        public decimal CashRefunds { get; set; }
    }

    private async Task LoadShiftAsync()
    {
        try
        {
            var settings = await ApiSession.GetFromJsonAsync<PosSettingsDto>("api/pos/settings");
            if (settings is not null)
            {
                _taxRate = settings.TaxRate;
                if (!string.IsNullOrWhiteSpace(settings.ShopName)) _shopName = settings.ShopName;
                _shopAddress = settings.ShopAddress;
                _shopPhone = settings.ShopPhone;
                _shopTaxNumber = settings.ShopTaxNumber;
            }
        }
        catch (Exception)
        {
            _taxRate = 0;
        }

        try
        {
            var current = await ApiSession.GetFromJsonAsync<CurrentShiftDto>("api/pos/shifts/current");
            _shiftServiceReady = current?.Ready ?? false;
            _openShiftId = current?.Shift?.Id;
            _shiftMessage = current?.Message;
        }
        catch (Exception)
        {
            _shiftServiceReady = false;
            _openShiftId = null;
        }

        ApplyShiftState();
        UpdateCart();
    }

    private void ApplyShiftState()
    {
        if (ShiftBanner is null) return;
        if (!_shiftServiceReady)
        {
            ShiftBanner.Visibility = Visibility.Visible;
            ShiftBannerText.Text = string.IsNullOrWhiteSpace(_shiftMessage)
                ? "خدمة الورديات غير متاحة الآن. تأكد من تحديث قاعدة البيانات ثم أعد تشغيل الخادم."
                : _shiftMessage!;
            ShiftBannerButton.Content = "الخزينة والورديات";
            return;
        }

        if (_openShiftId is null)
        {
            ShiftBanner.Visibility = Visibility.Visible;
            ShiftBannerText.Text = "لا توجد وردية مفتوحة على هذا الفرع. افتح وردية برصيد افتتاحي قبل تسجيل أي بيع حتى تُحتسب النقدية في الدرج.";
            ShiftBannerButton.Content = "فتح وردية";
            return;
        }

        ShiftBanner.Visibility = Visibility.Collapsed;
    }

    private void ShiftBanner_Click(object sender, RoutedEventArgs e) =>
        NavigationService?.Navigate(new CashManagementPage());

    // ---------------------------------------------------------------------
    // Returns
    // ---------------------------------------------------------------------
    private sealed class ReturnableDto
    {
        public Guid Id { get; set; }
        public long Number { get; set; }
        public decimal Total { get; set; }
        public decimal ReturnedAmount { get; set; }
        public string Status { get; set; } = string.Empty;
        public List<ReturnableItemDto> Items { get; set; } = [];
    }

    private sealed class ReturnableItemDto
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public decimal Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal ReturnedQuantity { get; set; }
        public decimal Remaining { get; set; }
    }

    private async void ReturnItems_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: OrderListRow row }) await ShowReturnDialogAsync(row);
    }

    private async Task ShowReturnDialogAsync(OrderListRow row)
    {
        if (row.OrderId == Guid.Empty)
        {
            MessageBox.Show("لا يمكن تحديد هذا الطلب في قاعدة البيانات.", "مرتجع", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ReturnableDto? data;
        try
        {
            data = await ApiSession.GetFromJsonAsync<ReturnableDto>($"api/pos/orders/{row.OrderId}/returnable");
        }
        catch (Exception ex)
        {
            MessageBox.Show("تعذر تحميل الطلب للإرجاع: " + ex.Message, "مرتجع", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if (data is null) return;

        var returnable = data.Items.Where(i => i.Remaining > 0).ToList();
        if (returnable.Count == 0)
        {
            MessageBox.Show("كل أصناف هذا الطلب تم إرجاعها بالفعل.", "مرتجع", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var panel = new StackPanel { Margin = new Thickness(18), Width = 470 };
        panel.Children.Add(new TextBlock { Text = $"مرتجع للفاتورة #{data.Number:0000}", FontSize = 18, FontWeight = FontWeights.Bold });
        panel.Children.Add(new TextBlock
        {
            Text = $"إجمالي الفاتورة {data.Total:N2} ج.م — المرتجع سابقًا {data.ReturnedAmount:N2} ج.م\nاكتب الكمية المطلوب إرجاعها أمام كل صنف.",
            Foreground = Palette.TextMuted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 12)
        });

        var boxes = new Dictionary<Guid, TextBox>();
        foreach (var item in returnable)
        {
            var line = new Grid { Margin = new Thickness(0, 5, 0, 5) };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = new StackPanel();
            label.Children.Add(new TextBlock { Text = item.Name, FontWeight = FontWeights.SemiBold, Foreground = Palette.TextPrimary });
            label.Children.Add(new TextBlock
            {
                Text = $"{item.UnitPrice:N2} ج.م × {item.Quantity:0.##} — متبقي {item.Remaining:0.##}",
                FontSize = 11,
                Foreground = Palette.TextMuted,
                Margin = new Thickness(0, 3, 0, 0)
            });
            Grid.SetColumn(label, 0);
            line.Children.Add(label);

            var box = new TextBox { Width = 58, Height = 32, Text = "0", TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
            boxes[item.Id] = box;
            Grid.SetColumn(box, 1);
            line.Children.Add(box);
            panel.Children.Add(line);
        }

        panel.Children.Add(new TextBlock { Text = "سبب الإرجاع", Foreground = Palette.TextSecondary, Margin = new Thickness(0, 14, 0, 6) });
        var reasonBox = new TextBox { Height = 34, Text = "طلب العميل" };
        panel.Children.Add(reasonBox);

        panel.Children.Add(new TextBlock { Text = "طريقة رد المبلغ", Foreground = Palette.TextSecondary, Margin = new Thickness(0, 12, 0, 6) });
        var methodBox = new ComboBox { Height = 34 };
        methodBox.Items.Add("نقدي");
        methodBox.Items.Add("فيزا");
        methodBox.Items.Add("محفظة");
        methodBox.Items.Add("بدون رد مبلغ");
        methodBox.SelectedIndex = 0;
        panel.Children.Add(methodBox);

        var restockBox = new CheckBox { Content = "إرجاع الأصناف إلى المخزون", IsChecked = true, Margin = new Thickness(0, 12, 0, 0), Foreground = Palette.TextPrimary };
        panel.Children.Add(restockBox);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 18, 0, 0) };
        var confirm = new Button { Content = "تنفيذ المرتجع", Padding = new Thickness(18, 9, 18, 9), Margin = new Thickness(0, 0, 8, 0), Background = Palette.Accent, Foreground = Palette.AppBg, BorderThickness = new Thickness(0) };
        var cancel = new Button { Content = "إلغاء", Padding = new Thickness(18, 9, 18, 9) };
        actions.Children.Add(confirm);
        actions.Children.Add(cancel);
        panel.Children.Add(actions);

        var dialog = new Window
        {
            Title = "إرجاع أصناف",
            Width = 520,
            Height = 620,
            Owner = Window.GetWindow(this),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            FlowDirection = FlowDirection.RightToLeft
        };
        cancel.Click += (_, _) => dialog.Close();

        confirm.Click += async (_, _) =>
        {
            var picked = new List<object>();
            foreach (var item in returnable)
            {
                if (!decimal.TryParse(boxes[item.Id].Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var quantity) &&
                    !decimal.TryParse(boxes[item.Id].Text, NumberStyles.Number, CultureInfo.InvariantCulture, out quantity))
                {
                    MessageBox.Show($"اكتب كمية صحيحة للصنف «{item.Name}».", "مرتجع", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (quantity < 0)
                {
                    MessageBox.Show("الكمية لا تكون سالبة.", "مرتجع", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (quantity > item.Remaining)
                {
                    MessageBox.Show($"الكمية المطلوبة من «{item.Name}» أكبر من المتبقي ({item.Remaining:0.##}).", "مرتجع", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (quantity > 0) picked.Add(new { orderItemId = item.Id, quantity });
            }

            if (picked.Count == 0)
            {
                MessageBox.Show("حدد كمية لصنف واحد على الأقل.", "مرتجع", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var refundMethod = methodBox.SelectedIndex switch
            {
                0 => "cash",
                1 => "card",
                2 => "wallet",
                _ => "none"
            };

            confirm.IsEnabled = false;
            try
            {
                using var response = await ApiSession.Client.PostAsJsonAsync("api/pos/returns", new
                {
                    orderId = row.OrderId,
                    reason = reasonBox.Text.Trim(),
                    refundMethod,
                    restock = restockBox.IsChecked == true,
                    items = picked
                });

                if (!response.IsSuccessStatusCode)
                {
                    var body = await response.Content.ReadAsStringAsync();
                    MessageBox.Show("تعذر تنفيذ المرتجع.\n" + body, "مرتجع", MessageBoxButton.OK, MessageBoxImage.Error);
                    confirm.IsEnabled = true;
                    return;
                }

                dialog.Close();
                MessageBox.Show("تم تسجيل المرتجع ورد المبلغ وتحديث الفاتورة والمخزون.", "مرتجع", MessageBoxButton.OK, MessageBoxImage.Information);
                await LoadDatabaseOrdersAsync();
                await LoadShiftAsync();
            }
            catch (Exception ex)
            {
                MessageBox.Show("تعذر تنفيذ المرتجع: " + ex.Message, "مرتجع", MessageBoxButton.OK, MessageBoxImage.Error);
                confirm.IsEnabled = true;
            }
        };

        dialog.ShowDialog();
    }
}
