using System.Globalization;
using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace EGPOS.Desktop.Pages;

public partial class SalesPage
{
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
        if (_orderMode == "الصالة" && _selectedHallTable is null)
        {
            MessageBox.Show("اختار طاولة الصالة أولًا قبل حفظ الطلب.", "طلب الصالة", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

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
            Items = _cart.Select(i => (i.Name, i.Quantity, i.Price, Note: (string?)i.Note)).ToList()
        };

        await LoadDatabaseOrdersAsync();
        // Reconcile the saved dine-in order directly from the server before refreshing table state.
        if (_orderMode == "الصالة" && _selectedHallTable is not null)
        {
            var confirmed = await RefreshActiveHallOrderAsync(_selectedHallTable);
            if (!confirmed)
            {
                MessageBox.Show("The server accepted the save, but the active order could not be reloaded for this table. The cart was kept on screen. Check the API response and database order status.", "Could not confirm dine-in order", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            UpdateOpenTablesAmount();
            RenderHallTables();
        }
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


}
