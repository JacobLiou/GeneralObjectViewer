using System.Windows;
using ObjectViewer.Wpf.ViewModels;

namespace ObjectViewer.Wpf.Controls;

/// <summary>
/// Side-by-side A/B comparison window (TODO Demo #3). All data arrives as masked
/// snapshot rows via <see cref="CompareViewModel"/>; the window only renders it,
/// so raw values can never leak here (NFR-023).
/// </summary>
public partial class CompareWindow : Window
{
    public CompareWindow(CompareViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    /// <summary>
    /// GridView columns have no star sizing; keep the two value columns equal by
    /// splitting whatever width remains after the fixed state/path columns.
    /// </summary>
    private void OnListSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var fixedWidth = StateColumn.ActualWidth + PathColumn.ActualWidth + 12;
        var each = Math.Max(140, (CompareList.ActualWidth - fixedWidth) / 2);
        ValueAColumn.Width = each;
        ValueBColumn.Width = each;
    }
}
