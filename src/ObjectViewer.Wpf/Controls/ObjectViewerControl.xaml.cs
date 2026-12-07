using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ObjectViewer.Core.Graph;
using ObjectViewer.Core.Watch;
using ObjectViewer.Wpf.ViewModels;

namespace ObjectViewer.Wpf.Controls;

/// <summary>
/// Reusable object viewer control (Proposal §16.1). The control forwards work to
/// the view model; no reflection happens in code-behind.
/// </summary>
public partial class ObjectViewerControl : UserControl
{
    private const double EditPopupWidth = 380;

    public ObjectViewerControl()
    {
        InitializeComponent();
        ViewModel = new ObjectViewerViewModel();
        ViewModel.RequestScrollIntoView = index => PartGrid.ScrollIntoView(VisibleNodes[index]);
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.RequestEditFocus = () => Dispatcher.BeginInvoke(() => FocusEditBox());
        DataContext = ViewModel;
    }

    public ObjectViewerViewModel ViewModel { get; }

    private ObjectViewer.Wpf.Collections.VisibleNodeCollection VisibleNodes => ViewModel.VisibleNodes;

    /// <summary>Sets a new root object; the previous session is cancelled and released (PRD FR-002/005).</summary>
    public Task SetRootAsync(InspectionRequest request)
        => ViewModel.SetRootAsync(request);

    private void OnSearchBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ViewModel.SearchCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnGridKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel.SelectedRow is not { } row)
            return;

        if (e.Key == Key.Enter)
        {
            _ = ViewModel.ToggleAsync(row);
            e.Handled = true;
        }
        else if (e.Key == Key.F2)
        {
            // Controlled editing: no-op unless the row is editable (PRD FR-250).
            ViewModel.BeginEditCommand.Execute(row);
            e.Handled = true;
        }
        else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Clipboard.SetText(string.IsNullOrEmpty(row.Node.ValueText) ? string.Empty : row.Node.ValueText);
            e.Handled = true;
        }
        else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (ViewModel.UndoCommand.CanExecute(null))
                _ = ViewModel.UndoCommand.ExecuteAsync(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (ViewModel.RedoCommand.CanExecute(null))
                _ = ViewModel.RedoCommand.ExecuteAsync(null);
            e.Handled = true;
        }
    }

    private void OnGridMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<DataGridCell>(e.OriginalSource as DependencyObject) is not { } cell
            || cell.Column?.DisplayIndex != 1
            || cell.DataContext is not ObjectViewer.Wpf.Collections.VisibleObjectNode row)
            return;

        if (row.Node.CanEdit)
        {
            // MouseDoubleClick fires on the second mouse-down, so the trailing
            // mouse-up is still in flight. A StaysOpen=false popup opened now
            // treats that pending up as an outside click and closes instantly.
            // Defer to Background (below input priority) so the gesture fully
            // completes before the popup takes mouse capture (FR-122).
            Dispatcher.InvokeAsync(
                () => ViewModel.BeginEditCommand.Execute(row), // editable row: open the inline editor
                DispatcherPriority.Background);
        }
        e.Handled = true;
    }

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel.IsEditing && !EditPopup.IsMouseOver)
            ViewModel.CancelEditCommand.Execute(null);
    }

    private static T? FindAncestor<T>(DependencyObject? element)
        where T : DependencyObject
    {
        while (element is not null)
        {
            if (element is T match)
                return match;
            element = VisualTreeHelper.GetParent(element);
        }

        return null;
    }

    // ---------- Inline edit popup (方案A) ----------

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Position the popup before the IsEditing binding opens it.
        if (e.PropertyName == nameof(ObjectViewerViewModel.IsEditing) && ViewModel.IsEditing)
            PositionEditPopup();
    }

    /// <summary>Anchors the editor under the edited row (grid center as a virtualization fallback).</summary>
    private void PositionEditPopup()
    {
        EditPopup.Placement = PlacementMode.RelativePoint;
        EditPopup.PlacementTarget = PartGrid;

        var row = ViewModel.SelectedRow;
        if (row is not null
            && PartGrid.ItemContainerGenerator.ContainerFromItem(row) is DataGridRow container)
        {
            var origin = container.TranslatePoint(new Point(0, 0), PartGrid);
            EditPopup.HorizontalOffset = Math.Clamp(origin.X, 0, Math.Max(0, PartGrid.ActualWidth - EditPopupWidth));
            EditPopup.VerticalOffset = Math.Clamp(
                origin.Y + container.ActualHeight + 2, 0, Math.Max(0, PartGrid.ActualHeight - 150));
            return;
        }

        EditPopup.HorizontalOffset = Math.Max(0, (PartGrid.ActualWidth - EditPopupWidth) / 2);
        EditPopup.VerticalOffset = 48;
    }

    private void OnEditPopupOpened(object sender, EventArgs e)
        => FocusEditBox();

    private void FocusEditBox()
    {
        if (!EditPopup.IsOpen)
            return;

        // Dropdown editor (enum/bool): focus the combo and select its editable text box.
        // Compare the Visibility *property* (binding-driven), not IsVisible (layout-driven):
        // right after the popup opens, layout has not run yet and IsVisible is still false,
        // which would wrongly fall back to the collapsed free-text box and drop focus.
        if (ViewModel.HasEditChoices && EditCombo.Visibility == Visibility.Visible)
        {
            EditCombo.Focus();
            // Template may not be applied yet during the first dispatcher pass.
            if (EditCombo.Template?.FindName("PART_EditableTextBox", EditCombo) is TextBox comboText)
                comboText.SelectAll();
            return;
        }

        EditTextBox.Focus();
        EditTextBox.SelectAll();
    }

    // ---------- Watch threshold editing ----------

    private void OnWatchThresholdKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitWatchThreshold(sender as TextBox);
            e.Handled = true;
        }
    }

    private void OnWatchThresholdLostFocus(object sender, RoutedEventArgs e)
        => CommitWatchThreshold(sender as TextBox);

    /// <summary>Commits the in-row threshold spec; invalid input reverts to the stored spec.</summary>
    private async void CommitWatchThreshold(TextBox? box)
    {
        if (box?.DataContext is not WatchEntry entry
            || string.Equals(box.Text.Trim(), entry.ThresholdSpec ?? string.Empty, StringComparison.Ordinal))
            return; // nothing typed or unchanged

        if (!await ViewModel.SetWatchThresholdAsync(entry.StablePath, box.Text))
            box.Text = entry.ThresholdSpec ?? string.Empty;
    }
}
