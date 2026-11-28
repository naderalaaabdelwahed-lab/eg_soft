using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace EGPOS.Desktop.Pages;

public partial class TablesPage : Page
{
    private int _tablesCount = HallSettings.TableCount;

    public TablesPage()
    {
        InitializeComponent();
        RenderTables();
    }

    private void RenderTables()
    {
        _tablesCount = HallSettings.TableCount;
        SummaryTablesCount.Text = _tablesCount.ToString();

        TablesGrid.Children.Clear();
        TablesGrid.Columns = Math.Clamp((int)Math.Ceiling(Math.Sqrt(_tablesCount * 1.45)), 3, 8);

        for (var i = 1; i <= _tablesCount; i++)
        {
            var number = i;
            var content = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            content.Children.Add(new TextBlock
            {
                Text = $"طاولة {number}",
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(23, 36, 59)),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            content.Children.Add(new TextBlock
            {
                Text = "متاحة",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(22, 163, 106)),
                Margin = new Thickness(0, 6, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            });

            var card = new Button
            {
                Style = (Style)FindResource("TableCard"),
                Content = content,
                Tag = number
            };
            card.Click += Table_Click;
            TablesGrid.Children.Add(card);
        }

    }

    private void Table_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: int number })
            SelectedTableTitle.Text = $"الطاولة رقم {number}";
    }
}
