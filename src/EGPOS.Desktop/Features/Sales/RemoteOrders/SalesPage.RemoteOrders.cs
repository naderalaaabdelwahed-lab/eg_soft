using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;

namespace EGPOS.Desktop.Pages;

public partial class SalesPage
{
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


}
