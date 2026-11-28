using System.Globalization;
using System.Net.Http;
using System.Net.Http.Json;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace EGPOS.Desktop.Pages;

public partial class SalesPage : Page
{
    private sealed class CartItem(Guid productId, string name, decimal price)
    {
        public Guid ProductId { get; } = productId;
        public string Name { get; } = name;
        public decimal Price { get; } = price;
        public int Quantity { get; set; } = 1;
    }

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
    }

    private readonly List<CartItem> _cart = [];
    private readonly ObservableCollection<OrderListRow> _orders = [];
    private string? _categoryId; 
    private readonly List<ProductDto> _products = [];
    private readonly List<CategoryDto> _categories = [];
    private string _orderMode = "الصالة";
    private string _paymentMode = "نقدي";

    private sealed class OrderListRow
    {
        public string Number { get; init; } = string.Empty;
        public string Type { get; init; } = string.Empty;
        public string Customer { get; init; } = string.Empty;
        public string Total { get; init; } = string.Empty;
        public string Status { get; init; } = string.Empty;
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
            TablesTotalText.Text = (tables?.Count ?? 0).ToString();
            TablesRefreshText.Text = $"آخر تحديث: {DateTime.Now:hh:mm tt}";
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

        PosWorkspace.Visibility = _orderMode == "الكل" || _orderMode == "المبيعات" ? Visibility.Collapsed : Visibility.Visible;
        AllOrdersWorkspace.Visibility = _orderMode == "الكل" ? Visibility.Visible : Visibility.Collapsed;
        SalesWorkspace.Visibility = _orderMode == "المبيعات" ? Visibility.Visible : Visibility.Collapsed;
        if (_orderMode == "الكل") RefreshOrdersView();
        if (_orderMode == "المبيعات") LoadSalesSummary();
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
            var card = new StackPanel();
            card.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(242, 246, 255)),
                CornerRadius = new CornerRadius(8),
                Height = 72,
                Child = new TextBlock
                {
                    Text = "🍽️",
                    FontSize = 30,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
            card.Children.Add(new TextBlock
            {
                Text = product.Name,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(38, 52, 75)),
                Margin = new Thickness(0, 9, 0, 4),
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

    private void ClearOrder_Click(object sender, RoutedEventArgs e)
    {
        _cart.Clear();
        UpdateCart();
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

    private void Checkout_Click(object sender, RoutedEventArgs e)
    {
        if (_cart.Count == 0)
        {
            MessageBox.Show("أضف صنفًا واحدًا على الأقل قبل إتمام البيع.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Safety: this screen still uses sample products and has no persisted checkout endpoint.
        // Never report a successful sale or clear the user's cart.
        MessageBox.Show(
            "إتمام البيع غير متاح حاليًا لأن شاشة الكاشير لم تُربط بعد بحفظ الفواتير في قاعدة البيانات.\n\nلم يتم تسجيل أي عملية بيع، وطلبك ما زال محفوظًا في السلة.",
            "الحفظ غير متاح",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }


    private void RefreshOrders_Click(object sender, RoutedEventArgs e) => RefreshOrdersView();
    private void OrdersSearch_TextChanged(object sender, TextChangedEventArgs e) => RefreshOrdersView();
    private void OrdersFilter_Changed(object sender, SelectionChangedEventArgs e) => RefreshOrdersView();
    private void OrdersDate_Changed(object sender, SelectionChangedEventArgs e) => RefreshOrdersView();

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

    private void LoadSales_Click(object sender, RoutedEventArgs e) => LoadSalesSummary();

    private void LoadSalesSummary()
    {
        SalesTotalValue.Text = "0.00 ج.م";
        SalesOrdersValue.Text = "0";
        DeliveryFeesValue.Text = "0.00 ج.م";
        CancelledOrdersValue.Text = "0";
        SalesBreakdownText.Text = "ملخص المبيعات سيظهر بعد ربط سجل الطلبات المحفوظة بقاعدة البيانات.";
    }

    private decimal GetTotal() => _cart.Sum(x => x.Price * x.Quantity);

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
            Grid.SetColumn(details, 0);
            row.Children.Add(details);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var minus = new Button { Content = "−", Tag = item, Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(2), MinWidth = 30 };
            minus.Click += (_, _) => { if (item.Quantity > 1) item.Quantity--; else _cart.Remove(item); UpdateCart(); };
            var plus = new Button { Content = "+", Tag = item, Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(2), MinWidth = 30 };
            plus.Click += (_, _) => { item.Quantity++; UpdateCart(); };
            var remove = new Button { Content = "×", Tag = item, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(2), Foreground = Brushes.Firebrick };
            remove.Click += (_, _) => { _cart.Remove(item); UpdateCart(); };
            actions.Children.Add(minus); actions.Children.Add(plus); actions.Children.Add(remove);
            Grid.SetColumn(actions, 1);
            row.Children.Add(actions);
            CartPanel.Children.Add(row);
            CartPanel.Children.Add(new Separator());
        }
        ItemsCountText.Text = _cart.Sum(x => x.Quantity).ToString();
        TotalText.Text = $"{GetTotal():N2} ج.م";
    }
}