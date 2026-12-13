using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace EGPOS.Desktop.Pages;

public partial class SalesPage
{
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


}
