using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ObjectViewer.Core.Paths;
using ObjectViewer.Core.Reporting;
using ObjectViewer.Core.Snapshots;

namespace ObjectViewer.Wpf.ViewModels;

/// <summary>One aligned A/B row projected for the compare window grid.</summary>
public sealed record CompareRowItem(
    string StateText,
    string DisplayPath,
    string? ValueA,
    string? ValueB,
    string StablePath,
    bool IsDifference);

/// <summary>
/// View model for the side-by-side compare window (TODO Demo #3). Holds two
/// snapshots (masked data only — NFR-023 holds by construction), an optional
/// recapture delegate for live re-compare, and optional navigation delegates
/// that locate a row's node in either source tree.
/// </summary>
public partial class CompareViewModel : ObservableObject
{
    private readonly Func<Task<(ObjectSnapshot A, ObjectSnapshot B)>>? _recapture;
    private readonly Func<ObjectPath, Task>? _navigateInA;
    private readonly Func<ObjectPath, Task>? _navigateInB;

    private SnapshotComparisonResult? _comparison;

    public CompareViewModel(
        ObjectSnapshot snapshotA,
        ObjectSnapshot snapshotB,
        Func<Task<(ObjectSnapshot A, ObjectSnapshot B)>>? recapture = null,
        Func<ObjectPath, Task>? navigateInA = null,
        Func<ObjectPath, Task>? navigateInB = null)
    {
        _recapture = recapture;
        _navigateInA = navigateInA;
        _navigateInB = navigateInB;
        Rebuild(snapshotA, snapshotB);
    }

    [ObservableProperty]
    private string nameA = string.Empty;

    [ObservableProperty]
    private string nameB = string.Empty;

    [ObservableProperty]
    private string summaryText = string.Empty;

    [ObservableProperty]
    private string statusText = string.Empty;

    [ObservableProperty]
    private bool isBusy;

    /// <summary>0=仅差异(默认), 1=全部, 2=变化, 3=新增, 4=移除, 5=类型变化.</summary>
    [ObservableProperty]
    private int filterIndex;

    public ObservableCollection<CompareRowItem> Rows { get; } = [];

    public bool CanRecapture => _recapture is not null;

    public bool CanNavigateA => _navigateInA is not null;

    public bool CanNavigateB => _navigateInB is not null;

    partial void OnFilterIndexChanged(int value)
        => ApplyFilter();

    private void Rebuild(ObjectSnapshot snapshotA, ObjectSnapshot snapshotB)
    {
        NameA = snapshotA.Name;
        NameB = snapshotB.Name;
        _comparison = SnapshotDiffer.Compare(snapshotA, snapshotB);
        ApplyFilter();
        SummaryText = "新增 " + _comparison.Count(SnapshotNodeState.Added)
            + " · 移除 " + _comparison.Count(SnapshotNodeState.Removed)
            + " · 变化 " + _comparison.Count(SnapshotNodeState.Changed)
            + " · 类型变化 " + _comparison.Count(SnapshotNodeState.TypeChanged)
            + " · 未变化 " + _comparison.UnchangedCount;
    }

    private void ApplyFilter()
    {
        Rows.Clear();
        if (_comparison is null)
            return;

        foreach (var row in _comparison.Rows)
        {
            if (!PassesFilter(row, FilterIndex))
                continue;

            Rows.Add(new CompareRowItem(
                StateTextOf(row.State), row.DisplayPath, row.ValueA, row.ValueB,
                row.StablePath, row.State != SnapshotNodeState.Unchanged));
        }
    }

    private static bool PassesFilter(AlignedSnapshotRow row, int filterIndex) => filterIndex switch
    {
        0 => row.State != SnapshotNodeState.Unchanged,
        1 => true,
        2 => row.State == SnapshotNodeState.Changed,
        3 => row.State == SnapshotNodeState.Added,
        4 => row.State == SnapshotNodeState.Removed,
        5 => row.State == SnapshotNodeState.TypeChanged,
        _ => true,
    };

    private static string StateTextOf(SnapshotNodeState state) => state switch
    {
        SnapshotNodeState.Unchanged => "未变化",
        SnapshotNodeState.Changed => "变化",
        SnapshotNodeState.Added => "新增",
        SnapshotNodeState.Removed => "移除",
        SnapshotNodeState.TypeChanged => "类型变化",
        _ => state.ToString(),
    };

    [RelayCommand(CanExecute = nameof(CanRecapture))]
    private async Task RecaptureAsync()
    {
        if (_recapture is null || IsBusy)
            return;

        IsBusy = true;
        try
        {
            var (a, b) = await _recapture();
            Rebuild(a, b);
            StatusText = $"已重新对比 {DateTime.Now:HH:mm:ss}";
        }
        catch (Exception ex)
        {
            StatusText = $"重新对比失败: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanNavigateA))]
    private async Task NavigateInAAsync(CompareRowItem? item)
        => await NavigateAsync(item, _navigateInA, "A");

    [RelayCommand(CanExecute = nameof(CanNavigateB))]
    private async Task NavigateInBAsync(CompareRowItem? item)
        => await NavigateAsync(item, _navigateInB, "B");

    private async Task NavigateAsync(CompareRowItem? item, Func<ObjectPath, Task>? navigate, string side)
    {
        if (item is null || navigate is null)
            return;

        if (!ObjectPathResolver.TryParseStablePath(item.StablePath, out var path))
        {
            StatusText = $"无法解析稳定路径: {item.StablePath}";
            return;
        }

        try
        {
            await navigate(path);
        }
        catch (Exception ex)
        {
            StatusText = $"定位失败: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ExportReport()
    {
        if (_comparison is null)
            return;

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出双对象对比报告",
            Filter = "Markdown (*.md)|*.md",
            FileName = "compare-report.md",
        };
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            File.WriteAllText(dialog.FileName, SnapshotReportBuilder.BuildMarkdownComparison(NameA, NameB, _comparison));
            StatusText = $"报告已导出: {dialog.FileName}(仅含掩码值)";
        }
        catch (Exception ex)
        {
            StatusText = $"导出失败: {ex.Message}";
        }
    }
}
