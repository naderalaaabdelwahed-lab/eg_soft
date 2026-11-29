using System.Net.Http;
using System.Net.Http.Json;
using System.Windows.Controls;
namespace EGPOS.Desktop.Pages;
public partial class InventoryPage : Page
{
 public sealed class InventoryRow {public string Name{get;set;}="";public string? Sku{get;set;}public string Warehouse{get;set;}="";public string Unit{get;set;}="";public decimal Balance{get;set;}public decimal Cost{get;set;}public decimal StockValue=>Balance*Cost;}
 public sealed class LookupRow {public Guid Id{get;set;}public string Name{get;set;}="";}
 public sealed class LookupResult {public List<LookupRow> Products{get;set;}=[];public List<LookupRow> Warehouses{get;set;}=[];}
 private List<InventoryRow> _rows=[];
 public InventoryPage(){InitializeComponent();Loaded+=async(_,_)=>{await LoadLookupsAsync();await LoadAsync();};}
 private async Task LoadLookupsAsync(){try{var l=await ApiSession.GetFromJsonAsync<LookupResult>("api/inventory/lookups");ProductBox.ItemsSource=l?.Products;WarehouseBox.ItemsSource=l?.Warehouses;if(ProductBox.Items.Count>0)ProductBox.SelectedIndex=0;if(WarehouseBox.Items.Count>0)WarehouseBox.SelectedIndex=0;MovementTypeBox.SelectedIndex=0;}catch{StatusText.Text="تعذر تحميل اختيارات الحركة";}}
 private async Task LoadAsync(){StatusText.Text="جار التحميل...";try{_rows=await ApiSession.GetFromJsonAsync<List<InventoryRow>>("api/inventory/items")??[];ApplyFilter();StatusText.Text=$"{_rows.Count} سجل";}catch(HttpRequestException){StatusText.Text="تعذر الاتصال بالـ API";}catch(TaskCanceledException){StatusText.Text="انتهت مهلة الاتصال";}catch(Exception ex){StatusText.Text="خطأ في تحميل المخزون";System.Windows.MessageBox.Show(ex.Message);}}
 private void ApplyFilter(){var q=SearchBox.Text.Trim();InventoryGrid.ItemsSource=string.IsNullOrEmpty(q)?_rows:_rows.Where(x=>x.Name.Contains(q,StringComparison.OrdinalIgnoreCase)||(x.Sku?.Contains(q,StringComparison.OrdinalIgnoreCase)??false)).ToList();}
 private void Search_TextChanged(object sender,TextChangedEventArgs e)=>ApplyFilter();
 private async void Refresh_Click(object sender,System.Windows.RoutedEventArgs e)=>await LoadAsync();
 private async void Movement_Click(object sender,System.Windows.RoutedEventArgs e){if(ProductBox.SelectedValue is not Guid p||WarehouseBox.SelectedValue is not Guid w||MovementTypeBox.SelectedItem is not ComboBoxItem t||!decimal.TryParse(QuantityBox.Text,out var qty)||qty<=0){System.Windows.MessageBox.Show("اختار الصنف والمخزن وأدخل كمية صحيحة.");return;}var type=t.Tag?.ToString()??"receipt";var input=new {productId=p,warehouseId=w,quantity=qty,unitCost=0m,movementType=type,notes=(string?)null};try{var response=await ApiSession.PostAsJsonAsync("api/inventory/movement",input);if(!response.IsSuccessStatusCode){System.Windows.MessageBox.Show(await response.Content.ReadAsStringAsync(),"تعذر تسجيل الحركة");return;}QuantityBox.Clear();await LoadAsync();System.Windows.MessageBox.Show("تم تسجيل حركة المخزون.");}catch(Exception ex){System.Windows.MessageBox.Show(ex.Message);}}
}