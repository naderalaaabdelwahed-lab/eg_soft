using System.Net.Http;
using System.Net.Http.Json;
using System.Windows.Controls;

namespace EGPOS.Desktop.Pages;
public partial class InventoryPage : Page
{
    public sealed class InventoryRow
    {
        public string Name {get;set;}="";
        public string? Sku {get;set;}
        public string Warehouse {get;set;}="";
        public string Unit {get;set;}="";
        public decimal Balance {get;set;}
        public decimal Cost {get;set;}
        public decimal StockValue => Balance * Cost;
    }
    private List<InventoryRow> _rows = [];
    public InventoryPage(){InitializeComponent();Loaded+=async (_,_)=>await LoadAsync();}
    private async Task LoadAsync()
    {
        StatusText.Text="جار التحميل...";
        try
        {
            _rows=await ApiSession.GetFromJsonAsync<List<InventoryRow>>("api/inventory/items")??[];
            ApplyFilter();StatusText.Text=$"{_rows.Count} سجل";
        }
        catch(HttpRequestException){StatusText.Text="تعذر الاتصال بالـ API";}
        catch(TaskCanceledException){StatusText.Text="انتهت مهلة الاتصال";}
        catch(Exception ex){StatusText.Text="خطأ في تحميل المخزون";System.Windows.MessageBox.Show(ex.Message);}
    }
    private void ApplyFilter()
    {
        var q=SearchBox.Text.Trim();
        InventoryGrid.ItemsSource=string.IsNullOrEmpty(q)?_rows:_rows.Where(x=>x.Name.Contains(q,StringComparison.OrdinalIgnoreCase)||(x.Sku?.Contains(q,StringComparison.OrdinalIgnoreCase)??false)).ToList();
    }
    private void Search_TextChanged(object sender,TextChangedEventArgs e)=>ApplyFilter();
    private async void Refresh_Click(object sender,System.Windows.RoutedEventArgs e)=>await LoadAsync();
}