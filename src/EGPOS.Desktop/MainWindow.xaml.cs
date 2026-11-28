using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace EGPOS.Desktop;
public partial class MainWindow : Window
{
 public MainWindow(){InitializeComponent(); MainFrame.Navigate(new Pages.DashboardPage());}
 private void Navigate_Click(object sender, RoutedEventArgs e)
 {
  if(sender is not Button b || b.Tag is not string p) return;
  Page? page=p switch {
   "Dashboard"=>new Pages.DashboardPage(),"Sales"=>new Pages.SalesPage(),
   "MenuManagement"=>new Pages.MenuManagementPage(),"Kitchen"=>new Pages.KitchenPage(),"Tables"=>new Pages.TablesPage(),
   "Purchases"=>new Pages.PurchasesPage(),"CashManagement"=>new Pages.CashManagementPage(),
   "Invoices"=>new Pages.InvoicesPage(),"Products"=>new Pages.ProductsPage(),
   "Inventory"=>new Pages.InventoryPage(),"Customers"=>new Pages.CustomersPage(),
   "Expenses"=>new Pages.ExpensesPage(),"Reports"=>new Pages.ReportsPage(),
   "Settings"=>new Pages.SettingsPage(),_=>null};
  if(page!=null) MainFrame.Navigate(page);
  foreach(var item in FindButtons(this)) { item.Background=item==b?new SolidColorBrush(Color.FromRgb(234,240,255)):Brushes.Transparent; item.Foreground=item==b?new SolidColorBrush(Color.FromRgb(36,87,197)):new SolidColorBrush(Color.FromRgb(70,83,106)); }
 }
 private static System.Collections.Generic.IEnumerable<Button> FindButtons(DependencyObject parent)
 {
  for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){var child=VisualTreeHelper.GetChild(parent,i);if(child is Button b)yield return b;foreach(var x in FindButtons(child))yield return x;}
 }
}