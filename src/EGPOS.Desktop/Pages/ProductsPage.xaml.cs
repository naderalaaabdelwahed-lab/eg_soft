using System.Collections.ObjectModel;
using System.Net.Http;
using System.Windows.Controls;

namespace EGPOS.Desktop.Pages;

public partial class ProductsPage : Page
{
    private sealed class ProductRow
    {
        public ProductRow() { }
        public Guid Id { get; init; }
        public string Name { get; init; } = string.Empty;
        public string? Sku { get; init; }
        public string? CategoryName { get; init; }
        public decimal SalePrice { get; init; }
        public decimal TaxRate { get; init; }
        public bool IsAvailable { get; init; }
        public string AvailabilityText => IsAvailable ? "متاح" : "غير متاح";
    }

    private readonly ObservableCollection<ProductRow> _products = [];

    public ProductsPage()
    {
        InitializeComponent();
        ProductsGrid.ItemsSource = _products;
        Loaded += async (_, _) => await LoadProductsAsync();
    }

    private async Task LoadProductsAsync()
    {
        StatusText.Text = "جارٍ تحميل المنتجات...";
        try
        {
            var rows = await ApiSession.GetFromJsonAsync<List<ProductRow>>("api/menu/products");
            _products.Clear();
            if (rows is not null)
                foreach (var row in rows)
                    _products.Add(row);

            ApplyFilter();
            StatusText.Text = $"تم تحميل {_products.Count} منتج.";
        }
        catch (HttpRequestException)
        {
            StatusText.Text = "تعذر تحميل المنتجات. تحقق من الاتصال وصلاحية الدخول للكاشير.";
        }
        catch (TaskCanceledException)
        {
            StatusText.Text = "انتهت مهلة تحميل المنتجات.";
        }
        catch (System.Text.Json.JsonException)
        {
            StatusText.Text = "استجابة المنتجات من الخادم غير صحيحة.";
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        if (ProductsGrid is null || SearchBox is null) return;
        var term = SearchBox.Text.Trim();
        ProductsGrid.ItemsSource = _products.Where(p =>
            string.IsNullOrEmpty(term) ||
            p.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
            (p.Sku?.Contains(term, StringComparison.CurrentCultureIgnoreCase) ?? false) ||
            (p.CategoryName?.Contains(term, StringComparison.CurrentCultureIgnoreCase) ?? false))
            .ToList();
    }
}