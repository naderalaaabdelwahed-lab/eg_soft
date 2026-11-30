using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Text.Json;

namespace EGPOS.Desktop.Pages;
public partial class MenuManagementPage : System.Windows.Controls.Page
{
 private List<CategoryRow> _categories=new();
 private List<StationRow> _stations=new();
 private Guid? _editingId;
 public MenuManagementPage(){InitializeComponent();Loaded+=async(_,_)=>await LoadAsync();}
 private async Task LoadAsync(){
  try{
   _stations=await ApiSession.GetFromJsonAsync<List<StationRow>>("api/menu/stations")??new();
   StationCombo.ItemsSource=_stations; StationCombo.SelectedIndex=0;
   _categories=await ApiSession.GetFromJsonAsync<List<CategoryRow>>("api/menu/categories/manage")??new();
   CategoriesGrid.ItemsSource=_categories; CategoriesGrid.SelectedItem=null; EditorPanel.Visibility=Visibility.Collapsed;
  }catch(Exception ex){MessageBox.Show("تعذر تحميل بيانات المنيو: "+ex.Message);}
 }
 private void NewCategory_Click(object sender,System.Windows.RoutedEventArgs e){_editingId=null;CategoryName.Clear();CategoryDescription.Clear();SortOrderBox.Text="0";CategoriesGrid.SelectedItem=null;StationCombo.SelectedIndex=0;EditorTitle.Text="إضافة قسم";EditorPanel.Visibility=Visibility.Visible;CategoryName.Focus();}\n private void CancelEditor_Click(object sender,System.Windows.RoutedEventArgs e){EditorPanel.Visibility=Visibility.Collapsed;CategoriesGrid.SelectedItem=null;_editingId=null;}
 private void Refresh_Click(object sender,System.Windows.RoutedEventArgs e)=>_ = LoadAsync();
 private void CategoriesGrid_SelectionChanged(object sender,System.Windows.Controls.SelectionChangedEventArgs e){
  if(CategoriesGrid.SelectedItem is not CategoryRow row)return;
  _editingId=row.Id;CategoryName.Text=row.Name;CategoryDescription.Text=row.Description??"";SortOrderBox.Text=row.SortOrder.ToString();
  StationCombo.SelectedItem=_stations.FirstOrDefault(s=>s.Id==row.StationId);
 }
 private async void SaveCategory_Click(object sender,System.Windows.RoutedEventArgs e){
  if(string.IsNullOrWhiteSpace(CategoryName.Text)){MessageBox.Show("اسم القسم مطلوب");return;}
  if(!int.TryParse(SortOrderBox.Text,out var sort)){MessageBox.Show("الترتيب يجب أن يكون رقمًا");return;}
  var payload=new{ name=CategoryName.Text.Trim(),description=CategoryDescription.Text.Trim(),sortOrder=sort,isActive=_editingId is null?true:(CategoriesGrid.SelectedItem as CategoryRow)?.IsActive??true,prepStationId=(StationCombo.SelectedItem as StationRow)?.Id};
  try{
   HttpResponseMessage response;
   if(_editingId is Guid id) response=await ApiSession.Client.PutAsJsonAsync($"api/menu/categories/manage/{id}",payload);
   else response=await ApiSession.Client.PostAsJsonAsync("api/menu/categories/manage",payload);
   response.EnsureSuccessStatusCode();await LoadAsync();NewCategory_Click(sender,e);MessageBox.Show("تم حفظ القسم");
  }catch(Exception ex){MessageBox.Show("فشل حفظ القسم: "+ex.Message);}
 }
 public async void ToggleCategoryStatus_Click(object sender,System.Windows.RoutedEventArgs e){}
 private record StationRow(Guid Id,string Name,string Type,int SortOrder);
 private record CategoryRow(Guid Id,string Name,string? Description,int SortOrder,bool IsActive,Guid? StationId,string? StationName);
}