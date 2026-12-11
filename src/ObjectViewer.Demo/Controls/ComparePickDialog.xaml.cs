using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ObjectViewer.Demo.Controls;

/// <summary>Selection record shown in the candidate list.</summary>
public sealed record CompareCandidate(string Icon, string Title, string TypeNameText, object Document);

/// <summary>Picks which open document to compare against the current one (TODO Demo #3).</summary>
public partial class ComparePickDialog : Window
{
    private CompareCandidate? _selected;

    private ComparePickDialog()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Shows the picker over <paramref name="current"/> with <paramref name="candidates"/>
    /// (other open documents). Returns the chosen candidate, or null when cancelled.
    /// </summary>
    public static object? Show(Window owner, string currentTitle, IReadOnlyList<CompareCandidate> candidates)
    {
        var dialog = new ComparePickDialog
        {
            Owner = owner,
        };
        dialog.CurrentText.Text = $"当前文档 (A): {currentTitle}";
        dialog.CandidateList.ItemsSource = candidates;
        if (candidates.Count > 0)
            dialog.CandidateList.SelectedIndex = 0;

        return dialog.ShowDialog() == true ? dialog._selected?.Document : null;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selected = CandidateList.SelectedItem as CompareCandidate;
        CompareButton.IsEnabled = _selected is not null;
    }

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_selected is not null)
        {
            DialogResult = true;
            Close();
        }
    }

    private void OnCompareClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
