using System.Windows;
using System.Windows.Controls;

namespace EGPOS.Desktop.Pages;

public partial class SalesPage
{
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


}
