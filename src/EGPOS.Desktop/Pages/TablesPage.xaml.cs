using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace EGPOS.Desktop.Pages;

public partial class TablesPage : Page
{
    private int _tablesCount = 12;

    public TablesPage()
    {
        InitializeComponent();
        RenderTables();
    }

    private void IncreaseTables_Click(object sender, RoutedEventArgs e)
    {
        if (_tablesCount >= 100) return;
        _tablesCount++;
        RenderTables();
    }

    private void DecreaseTables_Click(object sender, RoutedEventArgs e)
    {
        if (_tablesCount <= 1) return;
        _tablesCount--;
        RenderTables();
    }

    private void RenderTables()
    {
        TablesCountText.Text = _tablesCount.ToString();
        SummaryTablesCount.Text = _tablesCount.ToString();

        var panel = new UniformGrid
        {
            Columns = Math.Clamp((int)Math.Ceiling(Math.Sqrt(_tablesCount * 1.45)), 3, 8)
        };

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
            panel.Children.Add(card);
        }

        TablesItems.ItemsSource = new[] { panel };
        TablesItems.ItemsPanel = new ItemsPanelTemplate();
        TablesItems.Items.Clear();
        TablesItems.Items.Add(panel);
    }

    private void Table_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: int number })
            SelectedTableTitle.Text = $"الطاولة رقم {number}";
    }
}
