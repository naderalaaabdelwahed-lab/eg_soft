using System.Globalization;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace EGPOS.Desktop.Pages;

public partial class SalesPage : Page
{
    private sealed class CartItem(string name, decimal price)
    {
        public string Name { get; } = name;
        public decimal Price { get; } = price;
        public int Quantity { get; set; } = 1;
    }

    private readonly List<CartItem> _cart = [];
    private readonly ObservableCollection<OrderListRow> _orders = [];
    private string _category = "الكل";
    private string _orderMode = "الصالة";
    private string _paymentMode = "نقدي";
    private int _orderNumber = 1;
    private Guid? _editingOrderId;
    private readonly List<SavedOrder> _savedOrders = [];

    private sealed class SavedOrder
    {
        public Guid Id { get; init; } = Guid.NewGuid();
        public int Number { get; set; }
        public string Type { get; set; } = string.Empty;
        public string Customer { get; set; } = string.Empty;
        public List<(string Name, decimal Price, int Quantity)> Items { get; set; } = [];
        public decimal Subtotal { get; set; }
        public decimal Discount { get; set; }
        public decimal Total { get; set; }
        public decimal AmountReceived { get; set; }
        public string PaymentMethod { get; set; } = "نقدي";
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }

    private sealed class OrderListRow
    {
        public Guid Id { get; init; }
        public string Number { get; init; } = string.Empty;
        public string Type { get; init; } = string.Empty;
        public string Customer { get; init; } = string.Empty;
        public string Total { get; init; } = string.Empty;
        public string Status { get; init; } = string.Empty;
        public string CreatedAt { get; init; } = string.Empty;
    }

    public SalesPage()
    {
        InitializeComponent();
        OrdersGrid.ItemsSource = _orders;
        SalesFromDate.SelectedDate = DateTime.Today;
        SalesToDate.SelectedDate = DateTime.Today;
        UpdateOrderMode();
        UpdateCart();
    }

    private void Management_Click(object sender, RoutedEventArgs e)
    {
        NavigationService?.Navigate(new DashboardPage());
    }

    private void RefreshTablesTotal_Click(object sender, RoutedEventArgs e)
    {
        TablesRefreshText.Text = $"آخر تحديث: {DateTime.Now:hh:mm tt}";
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

    private void Product_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string data) return;
        var parts = data.Split('|');
        if (parts.Length != 3 || !decimal.TryParse(parts[1], CultureInfo.InvariantCulture, out var price)) return;
        var existing = _cart.FirstOrDefault(x => x.Name == parts[0]);
        if (existing is null) _cart.Add(new CartItem(parts[0], price));
        else existing.Quantity++;
        UpdateCart();
    }

    private void Category_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string category) return;
        _category = category;
        foreach (var item in CategoryPanel.Children.OfType<Button>())
        {
            bool selected = Equals(item.Tag, category);
            item.Background = selected ? new SolidColorBrush(Color.FromRgb(36, 87, 197)) : Brushes.WhiteSmoke;
            item.Foreground = selected ? Brushes.White : new SolidColorBrush(Color.FromRgb(82, 96, 120));
        }
        FilterProducts();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => FilterProducts();

    private void FilterProducts()
    {
        var search = SearchBox.Text.Trim();
        foreach (var button in ProductsPanel.Children.OfType<Button>())
        {
            var parts = (button.Tag as string ?? "").Split('|');
            bool categoryMatch = _category == "الكل" || (parts.Length == 3 && parts[2] == _category);
            bool searchMatch = search.Length == 0 || (parts.Length > 0 && parts[0].Contains(search, StringComparison.CurrentCultureIgnoreCase));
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

        decimal subtotal = GetTotal();
        decimal discount = GetDiscount();
        decimal netTotal = Math.Max(0, subtotal - discount);
        decimal received = netTotal;
        if (!string.IsNullOrWhiteSpace(PaidAmountTextBox.Text) &&
            !decimal.TryParse(PaidAmountTextBox.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out received))
        {
            MessageBox.Show("أدخل مبلغًا صحيحًا في خانة المبلغ المدفوع.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (received < netTotal)
        {
            MessageBox.Show("المبلغ المدفوع أقل من صافي الفاتورة.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var saved = _editingOrderId.HasValue ? _savedOrders.FirstOrDefault(o => o.Id == _editingOrderId.Value) : null;
        if (saved is null)
        {
            saved = new SavedOrder { Number = _orderNumber++, CreatedAt = DateTime.Now };
            _savedOrders.Add(saved);
        }
        saved.Type = _orderMode;
        saved.Subtotal = subtotal;
        saved.Discount = discount;
        saved.Total = netTotal;
        saved.AmountReceived = received;
        saved.PaymentMethod = _paymentMode;
        saved.Items = _cart.Select(i => (i.Name, i.Price, i.Quantity)).ToList();
        saved.Customer = saved.Customer.Length == 0 ? "—" : saved.Customer;

        _editingOrderId = null;
        OrderNumberText.Text = $"#{_orderNumber:0000}";
        _cart.Clear();
        DiscountTextBox.Text = "0";
        PaidAmountTextBox.Clear();
        UpdateCart();
        RefreshOrdersView();
        MessageBox.Show($"تم حفظ الطلب رقم #{saved.Number:0000}\nقيمة الخصم: {saved.Discount:N2} ج.م\nالمبلغ بعد الخصم: {saved.Total:N2} ج.م\nالمبلغ الذي دفعه العميل: {saved.AmountReceived:N2} ج.م\nالباقي للعميل: {saved.AmountReceived - saved.Total:N2} ج.م",
            "تم تسجيل البيع", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private decimal GetDiscount()
    {
        if (DiscountTextBox is null || !decimal.TryParse(DiscountTextBox.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var value))
            return 0;
        return Math.Clamp(value, 0, GetTotal());
    }

    private void Discount_TextChanged(object sender, TextChangedEventArgs e) => UpdateCart();
    private void PaidAmount_GotFocus(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(PaidAmountTextBox.Text))
            PaidAmountTextBox.Text = Math.Max(0, GetTotal() - GetDiscount()).ToString("0.##", CultureInfo.CurrentCulture);
    }

    private void PrintHallBill_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: Guid id }) return;
        var order = _savedOrders.FirstOrDefault(o => o.Id == id);
        if (order is null || order.Type != "الصالة") return;
        var lines = new List<string>
        {
            "EGSOFT - شيك الصالة",
            $"رقم الطلب: #{order.Number:0000}",
            $"التاريخ: {order.CreatedAt:yyyy-MM-dd}",
            $"الوقت: {order.CreatedAt:HH:mm:ss}",
            "------------------------------"
        };
        lines.AddRange(order.Items.Select(i => $"{i.Name}  x{i.Quantity}  {i.Price * i.Quantity:N2}"));
        lines.Add("------------------------------");
        lines.Add($"الإجمالي: {order.Subtotal:N2} ج.م");
        lines.Add($"الخصم: {order.Discount:N2} ج.م");
        lines.Add($"الصافي: {order.Total:N2} ج.م");
        lines.Add($"المدفوع: {order.AmountReceived:N2} ج.م");
        var dialog = new System.Windows.Controls.PrintDialog();
        if (dialog.ShowDialog() == true)
        {
            var document = new System.Windows.Documents.FlowDocument(
                new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run(string.Join(Environment.NewLine, lines))))
            { PagePadding = new Thickness(24), FontFamily = new FontFamily("Segoe UI"), FontSize = 14 };
            dialog.PrintDocument(((System.Windows.Documents.IDocumentPaginatorSource)document).DocumentPaginator, $"Hall Bill #{order.Number:0000}");
        }
    }

    private void ReopenOrder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: Guid id }) return;
        var order = _savedOrders.FirstOrDefault(o => o.Id == id);
        if (order is null || (order.Type != "التيك أواي" && order.Type != "الدليفري")) return;
        _cart.Clear();
        _cart.AddRange(order.Items.Select(i => new CartItem(i.Name, i.Price) { Quantity = i.Quantity }));
        _editingOrderId = order.Id;
        _orderMode = order.Type;
        DiscountTextBox.Text = order.Discount.ToString("0.##", CultureInfo.CurrentCulture);
        PaidAmountTextBox.Text = order.AmountReceived.ToString("0.##", CultureInfo.CurrentCulture);
        UpdateCart();
        UpdateOrderMode();
        MessageBox.Show($"تم فتح الطلب #{order.Number:0000}. أضف الأصناف الجديدة ثم اضغط إتمام البيع لحفظ التعديل على نفس الطلب.",
            "فتح الطلب", MessageBoxButton.OK, MessageBoxImage.Information);
    }


    private void RefreshOrders_Click(object sender, RoutedEventArgs e) => RefreshOrdersView();
    private void OrdersSearch_TextChanged(object sender, TextChangedEventArgs e) => RefreshOrdersView();
    private void OrdersFilter_Changed(object sender, SelectionChangedEventArgs e) => RefreshOrdersView();
    private void OrdersDate_Changed(object sender, SelectionChangedEventArgs e) => RefreshOrdersView();

    private void RefreshOrdersView()
    {
        if (OrdersGrid is null || OrdersSearchBox is null) return;
        var rows = _savedOrders.Select(order => new OrderListRow { Id = order.Id, Number = $"#{order.Number:0000}", Type = order.Type, Customer = order.Customer, Total = $"{order.Total:N2} ج.م", Status = "مغلق", CreatedAt = order.CreatedAt.ToString("yyyy-MM-dd HH:mm") });
        OrdersGrid.ItemsSource = rows.Where(order =>
            (string.IsNullOrWhiteSpace(OrdersSearchBox.Text) ||
             order.Number.Contains(OrdersSearchBox.Text, StringComparison.CurrentCultureIgnoreCase) ||
             order.Customer.Contains(OrdersSearchBox.Text, StringComparison.CurrentCultureIgnoreCase)) &&
            (OrdersTypeFilter.SelectedIndex == 0 ||
             (OrdersTypeFilter.SelectedIndex == 1 && order.Type == "صالة") ||
             (OrdersTypeFilter.SelectedIndex == 2 && order.Type == "تيك أواي") ||
             (OrdersTypeFilter.SelectedIndex == 3 && order.Type == "دليفري")) &&
            (OrdersStatusFilter.SelectedIndex == 0 ||
             (OrdersStatusFilter.SelectedIndex == 1 && order.Status == "مفتوح") ||
             (OrdersStatusFilter.SelectedIndex == 2 && order.Status == "مغلق") ||
             (OrdersStatusFilter.SelectedIndex == 3 && order.Status == "ملغي"))).ToList();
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
        TotalText.Text = $"{Math.Max(0, GetTotal() - GetDiscount()):N2} ج.م";
        SubtotalText.Text = $"{GetTotal():N2} ج.م";
        DiscountValueText.Text = $"{GetDiscount():N2} ج.م";
        NetTotalText.Text = $"{Math.Max(0, GetTotal() - GetDiscount()):N2} ج.م";
    }
}