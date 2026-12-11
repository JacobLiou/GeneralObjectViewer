using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ObjectViewer.Core.Editing;
using ObjectViewer.Core.Graph;
using ObjectViewer.Core.Paths;
using ObjectViewer.Core.Plugins;
using ObjectViewer.Core.Reporting;
using ObjectViewer.Core.Search;
using ObjectViewer.Core.Snapshots;
using ObjectViewer.Core.Viewers;
using ObjectViewer.Core.Watch;
using ObjectViewer.Wpf.Collections;

namespace ObjectViewer.Wpf.ViewModels;

public sealed record SnapshotRecord(string DisplayName, DateTimeOffset CreatedAt, ObjectSnapshot Snapshot);

public sealed record SearchResultItem(string DisplayPath, string Name, string TypeText, string ValueText, ObjectPath Path);

public sealed record DiffResultItem(string State, string DisplayPath, string Detail, string StablePath);

/// <summary>
/// Presentation model for one dashboard card: a watch entry plus a mini numeric
/// trend built from <see cref="WatchService.GetHistory"/> samples. Points live in
/// a normalized 0..100 canvas and the Polyline stretches them to the card.
/// </summary>
public sealed record DashboardCard(
    string StablePath,
    string Name,
    string DisplayPath,
    string TypeName,
    string? Value,
    bool IsSensitive,
    WatchStatus Status,
    string? InvalidReason,
    int ChangeCount,
    string? LastChangedText,
    PointCollection? TrendPoints,
    bool IsAlert,
    string? AlertText)
{
    public bool HasTrend => TrendPoints is { Count: > 1 };

    public string ChangeSummary => ChangeCount > 0
        ? $"×{ChangeCount} 次变化 · 上次 {LastChangedText}"
        : "暂无变化";

    public static DashboardCard Create(WatchEntry entry, IReadOnlyList<WatchSample> history)
        => new(
            entry.StablePath,
            entry.Name,
            entry.DisplayPath,
            entry.TypeName,
            entry.Value,
            entry.IsSensitive,
            entry.Status,
            entry.InvalidReason,
            entry.ChangeCount,
            entry.LastChangedUtc?.ToLocalTime().ToString("HH:mm:ss"),
            BuildTrendPoints(history),
            entry.IsAlert,
            entry.AlertText);

    private static PointCollection? BuildTrendPoints(IReadOnlyList<WatchSample> history)
    {
        if (history.Count < 2)
            return null;

        var values = new List<double>(history.Count);
        foreach (var sample in history)
        {
            if (!TryParseNumber(sample.Value, out var number))
                return null; // non-numeric samples (strings, enums, masks) → no trend
            values.Add(number);
        }

        var min = values.Min();
        var range = values.Max() - min;
        var points = new PointCollection(values.Count);
        for (var i = 0; i < values.Count; i++)
        {
            var y = range == 0 ? 50 : (1 - (values[i] - min) / range) * 100;
            points.Add(new Point(i * 100.0 / (values.Count - 1), y));
        }
        return points;
    }

    private static bool TryParseNumber(string text, out double value)
        => double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value)
            || double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out value);
}

/// <summary>
/// Viewer-level view model: owns the current inspection session, the flattened
/// visible projection, search/refresh/snapshot commands and navigation
/// (Proposal §16.2). Background loads run through Task.Run so slow business
/// getters never block the UI thread (NFR-004).
/// </summary>
public partial class ObjectViewerViewModel : ObservableObject
{
    private InspectionSession? _session;
    private ObjectNodeViewModel? _rootVm;
    private CancellationTokenSource? _searchCancellation;

    [ObservableProperty]
    private VisibleObjectNode? selectedRow;

    [ObservableProperty]
    private string searchText = string.Empty;

    /// <summary>0 = loaded nodes, 1 = bounded deep search.</summary>
    [ObservableProperty]
    private int searchScopeIndex;

    [ObservableProperty]
    private bool highlightChanges = true;

    /// <summary>Colors loaded rows by <see cref="HeatMetricIndex"/>, normalized to the max.</summary>
    [ObservableProperty]
    private bool heatMapEnabled;

    /// <summary>0=耗时 1=变化 2=错误 3=刷新 4=子节点数.</summary>
    [ObservableProperty]
    private int heatMetricIndex;

    // ---------- Graph view (TODO 1.2 §5) ----------

    /// <summary>0 = tree, 1 = graph.</summary>
    [ObservableProperty]
    private int viewModeIndex;

    public bool IsTreeView => ViewModeIndex == 0;

    public bool IsGraphView => ViewModeIndex == 1;

    partial void OnViewModeIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsTreeView));
        OnPropertyChanged(nameof(IsGraphView));
        if (value == 1)
            RebuildGraph();
    }

    public ObservableCollection<GraphNodeVm> GraphNodes { get; } = [];

    public ObservableCollection<GraphEdgeVm> GraphEdges { get; } = [];

    [ObservableProperty]
    private double graphWidth;

    [ObservableProperty]
    private double graphHeight;

    [ObservableProperty]
    private string? graphInfoText;

    [ObservableProperty]
    private string statusText = string.Empty;

    [ObservableProperty]
    private bool hasBottomContent;

    [ObservableProperty]
    private int bottomTabIndex;

    [ObservableProperty]
    private SnapshotRecord? selectedSnapshot;

    /// <summary>Second snapshot for a two-snapshot diff; null compares against the live tree.</summary>
    [ObservableProperty]
    private SnapshotRecord? selectedSnapshotB;

    /// <summary>0=all, 1=Changed, 2=Added, 3=Removed, 4=TypeChanged.</summary>
    [ObservableProperty]
    private int diffFilterIndex;

    private SnapshotDiffResult? _lastDiff;

    // ---------- Edit (PRD FR-120~126, controlled editing) ----------

    private ObjectNodeViewModel? _editingNodeVm;

    [ObservableProperty]
    private bool isEditing;

    [ObservableProperty]
    private string editTitle = string.Empty;

    [ObservableProperty]
    private string editTypeHint = string.Empty;

    [ObservableProperty]
    private string editText = string.Empty;

    /// <summary>Pre-edit value in editable text form, shown as a before/after reference (FR-122).</summary>
    [ObservableProperty]
    private string editOriginalValue = string.Empty;

    /// <summary>Dropdown choices for enum/bool targets; null keeps the free-text editor.</summary>
    [ObservableProperty]
    private IReadOnlyList<string>? editChoices;

    public bool HasEditChoices => EditChoices is { Count: > 0 };

    partial void OnEditChoicesChanged(IReadOnlyList<string>? value)
        => OnPropertyChanged(nameof(HasEditChoices));

    [ObservableProperty]
    private string? editError;

    public bool HasEditError => !string.IsNullOrEmpty(EditError);

    partial void OnEditErrorChanged(string? value)
        => OnPropertyChanged(nameof(HasEditError));

    public VisibleNodeCollection VisibleNodes { get; } = [];

    public ObservableCollection<SearchResultItem> SearchResults { get; } = [];

    public ObservableCollection<SnapshotRecord> Snapshots { get; } = [];

    public ObservableCollection<DiffResultItem> DiffResults { get; } = [];

    // ---------- Watch (PRD FR-074: stable paths survive refresh and root switches) ----------

    private const int WatchTabIndex = 2;

    private static readonly TimeSpan[] WatchRefreshIntervals =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];

    private List<WatchTarget> _watchTargets = [];
    private readonly PluginCatalog _pluginCatalog = new();
    private WatchService? _watchService;
    private readonly DispatcherTimer _watchTimer;

    /// <summary>Serializes tree/watch refreshes so a timer tick never overlaps a manual refresh.</summary>
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    /// <summary>Periodically re-evaluates watch targets while enabled.</summary>
    [ObservableProperty]
    private bool watchAutoRefresh;

    /// <summary>0=1s, 1=2s (default), 2=5s.</summary>
    [ObservableProperty]
    private int watchRefreshIntervalIndex = 1;

    /// <summary>Also refresh the loaded tree on each auto tick so changed rows highlight live.</summary>
    [ObservableProperty]
    private bool watchAutoRefreshTree;

    [ObservableProperty]
    private string? watchLastRefreshText;

    public ObservableCollection<WatchEntry> WatchItems { get; } = [];

    /// <summary>Card view of the watch list (Dashboard tab); rebuilt on every watch refresh.</summary>
    public ObservableCollection<DashboardCard> DashboardCards { get; } = [];

    public InspectionSession? Session => _session;

    public ObjectViewerViewModel()
    {
        _watchTimer = new DispatcherTimer { Interval = WatchRefreshIntervals[watchRefreshIntervalIndex] };
        _watchTimer.Tick += OnWatchTimerTick;
    }

    public async Task SetRootAsync(InspectionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Create the new session first, then cancel and release the old one (Proposal §25.2).
        var newSession = InspectionSessionFactory.Start(request.WithPlugins(_pluginCatalog.Plugins));
        var oldSession = _session;
        _session = newSession;
        newSession.ExternalChangesDetected += (_, e) => OnExternalChangesDetected(newSession, e);

        _searchCancellation?.Cancel();
        SearchResults.Clear();
        DiffResults.Clear();
        _lastDiff = null;
        Snapshots.Clear();
        SelectedSnapshot = null;
        SelectedSnapshotB = null;
        _editingNodeVm = null;
        EditError = null;
        EditChoices = null;
        IsEditing = false;
        WatchItems.Clear();
        DashboardCards.Clear();
        GraphNodes.Clear();
        GraphEdges.Clear();
        GraphInfoText = null;
        ViewModeIndex = 0;
        // Targets persist across roots by design: entries resolve as Invalid
        // against the new session until their paths match again (FR-074).
        _watchService = new WatchService(newSession);
        UpdateBottomState();
        VisibleNodes.Clear();
        if (oldSession is not null)
            await oldSession.DisposeAsync();

        _rootVm = new ObjectNodeViewModel(newSession.Root!, parent: null, owner: this);
        VisibleNodes.Reset(_rootVm);
        NotifyUndoRedoStateChanged();
        if (_watchTargets.Count > 0)
            await RefreshWatchAsync();

        // Like VS Locals, auto-expand the root for immediate feedback.
        await ToggleAsync(_rootVm);
        StatusText = $"Root: {request.RootName}";
    }

    [RelayCommand]
    public async Task ToggleAsync(VisibleObjectNode? row)
    {
        if (row is null)
            return;
        await ToggleAsync(row.Node);
    }

    internal async Task ToggleAsync(ObjectNodeViewModel vm)
    {
        if (vm.Node.Kind == ObjectNodeKind.LoadMore)
        {
            await LoadMoreAsync(vm);
            return;
        }

        if (!vm.Node.CanExpand)
            return;

        if (vm.IsExpanded)
        {
            vm.IsExpanded = false;
            VisibleNodes.Collapse(vm);
            return;
        }

        vm.IsExpanded = true;
        if (vm.Node.LoadState is NodeLoadState.NotLoaded or NodeLoadState.Failed or NodeLoadState.Cancelled)
        {
            var session = _session;
            if (session is null)
                return;
            vm.IsBusy = true;
            try
            {
                await Task.Run(() => session.Explorer.LoadChildrenAsync(vm.Node, session.SessionToken));
                if (!ReferenceEquals(_session, session) || session.IsDisposed)
                    return; // stale result from a previous root
                vm.RebuildChildVms();
            }
            finally
            {
                vm.IsBusy = false;
            }
        }

        VisibleNodes.Expand(vm);
        RecomputeHeat();
    }

    private async Task LoadMoreAsync(ObjectNodeViewModel marker)
    {
        var collectionVm = marker.Parent;
        var session = _session;
        if (collectionVm is null || session is null)
            return;

        marker.IsBusy = true;
        try
        {
            var result = await Task.Run(() => session.Explorer.LoadMoreAsync(collectionVm.Node, session.SessionToken));
            if (!ReferenceEquals(_session, session) || result.Outcome != NodeLoadOutcome.Success)
                return;

            // Replace the marker view model with the new page (and the next marker, if any).
            _ = collectionVm.RemoveChildVm(marker);
            collectionVm.AppendChildVms(result.Children);
            var newRows = collectionVm.ChildVms.TakeLast(result.Children.Count).ToList();
            VisibleNodes.ReplaceMarker(marker, newRows);
            RecomputeHeat();
        }
        finally
        {
            marker.IsBusy = false;
        }
    }

    // ---------- Search (PRD FR-090~095; filter syntax: name:/value:/type:/path:/editable:/changed:/error:/sensitive:) ----------

    public ObservableCollection<string> RecentSearches { get; } = [];

    [RelayCommand]
    private async Task SearchAsync()
    {
        var session = _session;
        var text = SearchText?.Trim();
        if (session is null || string.IsNullOrEmpty(text))
            return;

        var filter = SearchQueryParser.Parse(text);
        if (filter.IsEmpty)
            return;

        _searchCancellation?.Cancel();
        _searchCancellation = new CancellationTokenSource();
        var token = _searchCancellation.Token;

        SearchResults.Clear();
        BottomTabIndex = 0;

        try
        {
            if (SearchScopeIndex == 0)
            {
                var results = await Task.Run(() => NodeSearch.SearchLoaded(session.Root!, filter), token);
                foreach (var result in results)
                    SearchResults.Add(new SearchResultItem(
                        result.Node.Path.ToDisplayPath(),
                        result.Node.Name,
                        result.Node.Display.TypeText,
                        result.Node.Display.Text,
                        result.Node.Path));
                RememberSearch(text);
                StatusText = $"已加载搜索 \"{text}\": {results.Count} 个结果(未触发任何 Getter)"
                    + (filter.HasStateFilter ? ";状态过滤生效" : string.Empty);
            }
            else
            {
                // Loaded-only states cannot be evaluated during a graph walk; surface that.
                var unsupported = filter.Editable is not null || filter.Changed is not null || filter.Error is not null;
                var deepFilter = unsupported ? filter with { Editable = null, Changed = null, Error = null } : filter;

                var result = await Task.Run(
                    () => new DeepSearchService(session).SearchAsync(deepFilter, DeepSearchOptions.Default, token),
                    token);
                foreach (var match in result.Matches)
                    SearchResults.Add(new SearchResultItem(
                        match.Path.ToDisplayPath(), match.Name, match.TypeText, match.ValueText, match.Path));
                RememberSearch(text);
                StatusText = $"深度搜索 \"{text}\": {result.Matches.Count} 个结果,访问 {result.NodesVisited} 个节点"
                    + (result.Truncated ? "(结果可能不完整: 达到深度/节点数/超时边界)" : string.Empty)
                    + (unsupported ? "(深度搜索不支持 editable/changed/error 过滤,已忽略)" : string.Empty);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        UpdateBottomState();
    }

    /// <summary>Keeps the five most recent distinct queries for the editable search box dropdown.</summary>
    private void RememberSearch(string text)
    {
        var existing = RecentSearches.FirstOrDefault(s => string.Equals(s, text, StringComparison.Ordinal));
        if (existing is not null)
            RecentSearches.Remove(existing);

        RecentSearches.Insert(0, text);
        while (RecentSearches.Count > 5)
            RecentSearches.RemoveAt(RecentSearches.Count - 1);
    }

    [RelayCommand]
    private async Task NavigateToResultAsync(SearchResultItem? item)
    {
        if (item is null)
            return;
        var found = await NavigateToAsync(item.Path);
        if (!found)
            StatusText = $"无法定位: {item.DisplayPath}(对象可能已变化)";
    }

    /// <summary>Expands ancestors along a stable path and selects the target row (PRD FR-091).
    /// Public so hosts (e.g. a compare window) can locate a node inside this viewer.</summary>
    public async Task<bool> NavigateToAsync(ObjectPath path)
    {
        var session = _session;
        var current = _rootVm;
        if (session is null || current is null)
            return false;

        for (var length = 1; length <= path.Segments.Count; length++)
        {
            var prefix = new ObjectPath(path.Segments.Take(length).ToArray());

            if (current.Node.LoadState is NodeLoadState.NotLoaded or NodeLoadState.Failed or NodeLoadState.Cancelled)
                await ToggleAsync(current); // loads and expands

            ObjectNode? next = null;
            foreach (var child in current.Node.Children)
            {
                if (child.Path.Equals(prefix))
                {
                    next = child;
                    break;
                }
            }

            if (next is null)
                return false;

            var nextVm = current.ChildVms.FirstOrDefault(vm => ReferenceEquals(vm.Node, next));
            if (nextVm is null)
                return false;

            if (length < path.Segments.Count && !nextVm.IsExpanded && nextVm.Node.CanExpand)
            {
                if (nextVm.Node.LoadState is NodeLoadState.NotLoaded or NodeLoadState.Failed or NodeLoadState.Cancelled)
                    await ToggleAsync(nextVm);
                else
                {
                    nextVm.IsExpanded = true;
                    VisibleNodes.Expand(nextVm);
                }
            }

            current = nextVm;
        }

        var index = VisibleNodes.RowIndexOf(current);
        if (index >= 0)
        {
            SelectedRow = VisibleNodes[index];
            RequestScrollIntoView?.Invoke(index);
        }

        return true;
    }

    internal Action<int>? RequestScrollIntoView { get; set; }

    /// <summary>Control hook: focus and select the edit box (on open and after a failed confirm).</summary>
    internal Action? RequestEditFocus { get; set; }

    // ---------- Refresh (PRD FR-100~105) ----------

    [RelayCommand]
    private async Task RefreshSelectedAsync()
        => await RefreshCoreAsync(RefreshScope.Node);

    [RelayCommand]
    private async Task RefreshSubtreeAsync()
        => await RefreshCoreAsync(RefreshScope.Subtree);

    [RelayCommand]
    private async Task RefreshAllAsync()
        => await RefreshCoreAsync(RefreshScope.LoadedTree);

    private async Task RefreshCoreAsync(RefreshScope scope)
    {
        await _refreshGate.WaitAsync();
        try
        {
            await RefreshTreeCoreAsync(scope);
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private async Task RefreshTreeCoreAsync(RefreshScope scope)
    {
        var session = _session;
        var rootVm = _rootVm;
        if (session is null || rootVm is null)
            return;

        var target = scope == RefreshScope.LoadedTree ? rootVm : SelectedRow?.Node ?? rootVm;
        var actualScope = scope == RefreshScope.LoadedTree ? RefreshScope.LoadedTree : scope;

        NodeRefreshResult result;
        try
        {
            result = await Task.Run(() => session.Explorer.RefreshAsync(target.Node, actualScope, session.SessionToken));
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!ReferenceEquals(_session, session) || session.IsDisposed)
            return;

        await ApplyRefreshAsync(target);
        RecomputeHeat();
        if (IsGraphView)
            RebuildGraph();
        StatusText = $"刷新完成: {result.RefreshedCount} 个节点,{result.ChangedCount} 个变化,{result.InvalidatedCount} 个已失效重载";
    }

    /// <summary>Syncs view models and visible rows after a core refresh (in-place updates where possible).</summary>
    private async Task ApplyRefreshAsync(ObjectNodeViewModel vm)
    {
        vm.RaiseDataChanged();

        // Structural invalidation: reload if the node was expanded.
        if (vm.Node.Children.Count == 0
            && vm.Node.LoadState == NodeLoadState.NotLoaded
            && vm.Node.Kind != ObjectNodeKind.Root
            && vm.IsExpanded)
        {
            vm.IsExpanded = false;
            VisibleNodes.Collapse(vm);
            await ToggleAsync(vm); // reload and re-expand
            return;
        }

        // Root reload case: root has no accessor, refresh invalidated it.
        if (vm.Node.Kind == ObjectNodeKind.Root && vm.Node.Children.Count == 0 && vm.Node.LoadState == NodeLoadState.NotLoaded && vm.IsExpanded)
        {
            vm.IsExpanded = false;
            VisibleNodes.Collapse(vm);
            await ToggleAsync(vm);
            return;
        }

        foreach (var child in vm.ChildVms.ToList())
            await ApplyRefreshAsync(child);
    }

    // ---------- INPC auto-refresh (FR-103) ----------

    /// <summary>
    /// Core reports INPC/INCC events (batched ~80ms); replay them here on the UI
    /// dispatcher through the same refresh pipeline used by manual refresh, so node
    /// mutation and projection updates keep a single code path and thread.
    /// </summary>
    private void OnExternalChangesDetected(InspectionSession session, ExternalChangesEventArgs args)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
            return;
        dispatcher.BeginInvoke(() => _ = ApplyExternalChangesAsync(session, args.Changes));
    }

    private async Task ApplyExternalChangesAsync(InspectionSession session, IReadOnlyList<ExternalChange> changes)
    {
        await _refreshGate.WaitAsync();
        try
        {
            var affected = new HashSet<ObjectNodeViewModel>();
            var memberRefreshes = 0;
            var collectionRefreshes = 0;
            foreach (var change in changes)
            {
                if (!ReferenceEquals(_session, session) || session.IsDisposed)
                    return;

                if (change.CollectionChanged)
                {
                    // Refreshing the collection node invalidates its loaded children;
                    // ApplyRefreshAsync then reloads it if it was expanded.
                    await Task.Run(() => session.Explorer.RefreshAsync(change.Node, RefreshScope.Node, session.SessionToken));
                    collectionRefreshes++;
                    if (FindVmByNode(_rootVm, change.Node) is { } collectionVm)
                        affected.Add(collectionVm);
                }

                // Member-level refresh: only loaded member children are re-read.
                // MemberNames == null means every member (INPC convention).
                foreach (var child in change.Node.Children)
                {
                    if (child.Accessor?.MemberInfo is not { } member)
                        continue;
                    if (change.MemberNames is not null
                        && !change.MemberNames.Contains(member.Name, StringComparer.Ordinal))
                        continue;

                    await Task.Run(() => session.Explorer.RefreshAsync(child, RefreshScope.Node, session.SessionToken));
                    memberRefreshes++;
                    if (FindVmByNode(_rootVm, child) is { } childVm)
                        affected.Add(childVm);
                }
            }

            foreach (var vm in affected)
                await ApplyRefreshAsync(vm);

            if (affected.Count > 0)
            {
                RecomputeHeat();
                if (IsGraphView)
                    RebuildGraph();
                StatusText = $"自动刷新: {memberRefreshes} 个成员{(collectionRefreshes > 0 ? $",{collectionRefreshes} 个集合" : string.Empty)}(INPC)";
            }
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    // ---------- Heat map (per-node statistics) ----------

    partial void OnHeatMapEnabledChanged(bool value) => RecomputeHeat();

    partial void OnHeatMetricIndexChanged(int value) => RecomputeHeat();

    /// <summary>Recomputes heat brushes for every loaded node against the metric maximum.</summary>
    private void RecomputeHeat()
    {
        var vms = new List<ObjectNodeViewModel>();
        if (_rootVm is not null)
            CollectLoadedVms(_rootVm, vms);

        var max = 0.0;
        foreach (var vm in vms)
            max = Math.Max(max, MetricOf(vm.Node));

        foreach (var vm in vms)
            vm.HeatBrush = HeatMapEnabled && max > 0 && MetricOf(vm.Node) / max >= 0.15
                ? HeatBrushFor(MetricOf(vm.Node) / max)
                : null;
    }

    private static void CollectLoadedVms(ObjectNodeViewModel vm, List<ObjectNodeViewModel> into)
    {
        into.Add(vm);
        foreach (var child in vm.ChildVms)
            CollectLoadedVms(child, into);
    }

    private double MetricOf(ObjectNode node)
        => HeatMetricIndex switch
        {
            0 => node.Stats.MaxReadMs,
            1 => node.Stats.ChangeCount,
            2 => node.Stats.ErrorCount,
            3 => node.Stats.RefreshCount,
            4 => node.Children.Count,
            _ => node.Stats.MaxReadMs,
        };

    /// <summary>green → yellow → red gradient over a 0..1 score.</summary>
    private static Brush HeatBrushFor(double score)
    {
        var clamped = Math.Clamp(score, 0, 1);
        byte r, g, b;
        if (clamped < 0.5)
        {
            var t = clamped * 2;
            r = (byte)(200 + (255 - 200) * t);   // C8 → FF
            g = (byte)(230 + (243 - 230) * t);   // E6 → F3
            b = (byte)(201 + (196 - 201) * t);   // C9 → C4
        }
        else
        {
            var t = (clamped - 0.5) * 2;
            r = 255;
            g = (byte)(243 + (154 - 243) * t);   // F3 → 9A
            b = (byte)(196 + (154 - 196) * t);   // C4 → 9A
        }

        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>Lays out the loaded graph into cards and edges (budget-capped).</summary>
    [RelayCommand]
    private void RebuildGraph()
    {
        GraphNodes.Clear();
        GraphEdges.Clear();
        if (_rootVm is null)
        {
            GraphInfoText = null;
            return;
        }

        var result = ObjectGraphLayout.Layout(_rootVm.Node);
        foreach (var node in result.Nodes)
            GraphNodes.Add(node);
        foreach (var edge in result.Edges)
            GraphEdges.Add(edge);

        GraphWidth = result.Width;
        GraphHeight = result.Height;
        var referenceEdges = result.Edges.Count(e => e.IsReference);
        GraphInfoText = $"{result.Placed} 节点 · {referenceEdges} 引用边"
            + (result.TotalLoaded > result.Placed ? $" · 已截断(已加载共 {result.TotalLoaded} 节点)" : string.Empty);
    }

    /// <summary>Single click: select the node's tree row without leaving graph view.</summary>
    [RelayCommand]
    private async Task SelectGraphNodeAsync(GraphNodeVm? item)
    {
        if (item is null)
            return;

        if (await NavigateToAsync(item.Node.Path))
            StatusText = $"已选中: {item.Title}(双击卡片切回树视图)";
    }

    /// <summary>Double click: reveal the node in the tree and switch back to tree view.</summary>
    [RelayCommand]
    private async Task LocateInTreeAsync(GraphNodeVm? item)
    {
        if (item is null)
            return;

        if (await NavigateToAsync(item.Node.Path))
            ViewModeIndex = 0;
    }

    // ---------- Edit (PRD FR-122: input → convert → write → re-read → feedback) ----------

    /// <summary>Opens the inline editor for an editable row (F2 / double-click / context menu).</summary>
    [RelayCommand]
    private void BeginEdit(VisibleObjectNode? row)
    {
        var session = _session;
        if (row?.Node.CanEdit != true || session is null || session.IsDisposed)
            return;

        var node = row.Node.Node;
        _editingNodeVm = row.Node;
        EditTitle = $"编辑 {row.Node.Name}";
        EditTypeHint = BuildEditHint(node.DeclaredType);
        EditText = EditValueParser.ToEditString(node.RawValue, session.Options.Culture);
        EditOriginalValue = EditText;
        EditChoices = EditValueParser.GetEditChoices(node.DeclaredType);
        EditError = null;
        IsEditing = true;
        RequestEditFocus?.Invoke();
    }

    [RelayCommand]
    private async Task ConfirmEditAsync()
    {
        var vm = _editingNodeVm;
        var session = _session;
        if (vm is null || session is null || session.IsDisposed)
        {
            IsEditing = false;
            return;
        }

        var text = EditText;
        try
        {
            var result = await Task.Run(() => session.Explorer.WriteAsync(vm.Node, text, session.SessionToken));
            if (!ReferenceEquals(_session, session))
                return; // root switched mid-edit; the editor state is reset by SetRootAsync

            if (result.Success)
            {
                IsEditing = false;
                await SyncAfterEditAsync(vm);
                StatusText = $"已写入 {vm.Node.Name}";
                NotifyUndoRedoStateChanged();
            }
            else
            {
                // Keep the editor open so the user can fix the input (FR-122).
                EditError = DescribeEditFailure(result);
                RequestEditFocus?.Invoke();
            }
        }
        catch (OperationCanceledException)
        {
            IsEditing = false;
        }
    }

    [RelayCommand]
    private void CancelEdit()
    {
        _editingNodeVm = null;
        EditError = null;
        EditChoices = null;
        IsEditing = false;
    }

    // ---------- Undo / Redo (Ctrl+Z / Ctrl+Y; journal lives in the Core session) ----------

    [RelayCommand(CanExecute = nameof(CanUndoEdit))]
    private async Task UndoAsync()
    {
        var session = _session;
        var entry = session?.EditJournal.PeekUndo();
        if (session is null || entry is null)
            return;

        NodeEditResult result;
        try
        {
            result = await Task.Run(() => session.Explorer.UndoAsync(session.SessionToken));
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!ReferenceEquals(_session, session) || session.IsDisposed)
            return;

        NotifyUndoRedoStateChanged();
        if (result.Success)
        {
            await SyncAfterJournalReplayAsync(entry.Node);
            StatusText = $"已撤销 {entry.NodeName}";
        }
        else
        {
            StatusText = $"撤销失败: {result.Error}";
        }
    }

    [RelayCommand(CanExecute = nameof(CanRedoEdit))]
    private async Task RedoAsync()
    {
        var session = _session;
        var entry = session?.EditJournal.PeekRedo();
        if (session is null || entry is null)
            return;

        NodeEditResult result;
        try
        {
            result = await Task.Run(() => session.Explorer.RedoAsync(session.SessionToken));
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!ReferenceEquals(_session, session) || session.IsDisposed)
            return;

        NotifyUndoRedoStateChanged();
        if (result.Success)
        {
            await SyncAfterJournalReplayAsync(entry.Node);
            StatusText = $"已重做 {entry.NodeName}";
        }
        else
        {
            StatusText = $"重做失败: {result.Error}";
        }
    }

    private bool CanUndoEdit => _session?.EditJournal.CanUndo ?? false;

    private bool CanRedoEdit => _session?.EditJournal.CanRedo ?? false;

    /// <summary>Call after any journal cursor movement so toolbar buttons and shortcuts re-query.</summary>
    private void NotifyUndoRedoStateChanged()
    {
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Syncs the replayed node's row when it is still visible in the loaded tree.</summary>
    private async Task SyncAfterJournalReplayAsync(ObjectNode node)
    {
        var vm = FindVmByNode(_rootVm, node);
        if (vm is not null)
            await SyncAfterEditAsync(vm);
    }

    private static ObjectNodeViewModel? FindVmByNode(ObjectNodeViewModel? start, ObjectNode node)
    {
        if (start is null)
            return null;
        if (ReferenceEquals(start.Node, node))
            return start;

        foreach (var child in start.ChildVms)
        {
            if (FindVmByNode(child, node) is { } found)
                return found;
        }

        return null;
    }

    // ---------- Watch commands ----------

    /// <summary>Adds the selected node's stable path to the watch list and refreshes it (FR-074).</summary>
    [RelayCommand]
    private async Task AddToWatchAsync(VisibleObjectNode? row)
    {
        var node = row?.Node.Node;
        if (node is null)
            return;

        if (node.Kind is ObjectNodeKind.LoadMore or ObjectNodeKind.Truncated or ObjectNodeKind.Loading or ObjectNodeKind.Error)
        {
            StatusText = "该节点不支持 Watch";
            return;
        }

        var stablePath = node.Path.ToStablePath();
        if (_watchTargets.Any(t => string.Equals(t.StablePath, stablePath, StringComparison.Ordinal)))
        {
            StatusText = $"已在 Watch 中: {node.Path.ToDisplayPath()}";
            return;
        }

        _watchTargets.Add(new WatchTarget(stablePath, node.Path.ToDisplayPath(), node.Name));
        await RefreshWatchAsync();
        StatusText = $"已添加 Watch: {node.Path.ToDisplayPath()}";
    }

    [RelayCommand]
    private async Task RemoveFromWatchAsync(string? stablePath)
    {
        if (string.IsNullOrEmpty(stablePath))
            return;

        _watchTargets.RemoveAll(t => string.Equals(t.StablePath, stablePath, StringComparison.Ordinal));
        await RefreshWatchAsync();
    }

    /// <summary>
    /// Applies a threshold spec ("&gt;100" / "&lt;50" / empty=off) to a watch
    /// target and re-evaluates. Returns false on unparsable input so the
    /// caller can revert the editor text.
    /// </summary>
    internal async Task<bool> SetWatchThresholdAsync(string stablePath, string? spec)
    {
        if (!WatchService.TryParseThresholdSpec(spec, out var threshold, out var alertBelow))
        {
            StatusText = $"无效阈值 \"{spec}\"(示例: >100 或 <50;留空取消告警)";
            return false;
        }

        var index = _watchTargets.FindIndex(t => string.Equals(t.StablePath, stablePath, StringComparison.Ordinal));
        if (index < 0)
            return false;

        _watchTargets[index] = _watchTargets[index] with { Threshold = threshold, AlertBelow = alertBelow };
        await RefreshWatchAsync();
        return true;
    }

    /// <summary>Resolves every watch target against the live graph; getters run off the UI thread.</summary>
    [RelayCommand]
    public async Task RefreshWatchAsync()
    {
        await _refreshGate.WaitAsync();
        try
        {
            await RefreshWatchCoreAsync(revealTab: true);
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    /// <param name="revealTab">Manual refreshes reveal the Watch tab; timer ticks must not steal it.</param>
    private async Task RefreshWatchCoreAsync(bool revealTab)
    {
        var session = _session;
        var service = _watchService;
        if (session is null || service is null)
            return;

        if (_watchTargets.Count == 0)
        {
            WatchItems.Clear();
            DashboardCards.Clear();
            UpdateBottomState();
            return;
        }

        var targets = _watchTargets.ToArray();
        IReadOnlyList<WatchEntry> entries;
        try
        {
            entries = await Task.Run(() => service.Refresh(targets));
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!ReferenceEquals(_session, session) || session.IsDisposed)
            return;

        WatchItems.Clear();
        DashboardCards.Clear();
        foreach (var entry in entries)
        {
            WatchItems.Add(entry);
            DashboardCards.Add(DashboardCard.Create(entry, service.GetHistory(entry.StablePath)));
        }

        var changed = entries.Count(e => e.Status == WatchStatus.Changed);
        var invalid = entries.Count(e => e.Status == WatchStatus.Invalid);
        if (revealTab)
            BottomTabIndex = WatchTabIndex;
        WatchLastRefreshText = $"上次刷新 {DateTime.Now:HH:mm:ss}";
        UpdateBottomState();
        StatusText = $"Watch: {entries.Count} 项,{changed} 个变化,{invalid} 个失效";
    }

    partial void OnWatchAutoRefreshChanged(bool value)
    {
        if (value)
        {
            _watchTimer.Interval = WatchRefreshIntervals[Math.Clamp(WatchRefreshIntervalIndex, 0, WatchRefreshIntervals.Length - 1)];
            _watchTimer.Start();
        }
        else
        {
            _watchTimer.Stop();
        }
    }

    partial void OnWatchRefreshIntervalIndexChanged(int value)
    {
        _watchTimer.Interval = WatchRefreshIntervals[Math.Clamp(value, 0, WatchRefreshIntervals.Length - 1)];
    }

    private async void OnWatchTimerTick(object? sender, EventArgs e)
    {
        if (!await _refreshGate.WaitAsync(0))
            return; // a manual refresh is in flight; skip this tick

        try
        {
            if (WatchAutoRefreshTree && _rootVm is not null && _session is { IsDisposed: false })
                await RefreshTreeCoreAsync(RefreshScope.LoadedTree);
            await RefreshWatchCoreAsync(revealTab: false);
        }
        catch (Exception ex)
        {
            StatusText = $"Watch 自动刷新失败: {ex.Message}";
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    /// <summary>Opens the specialized value viewer (json/xml/hex/image/enum/exception/task) for a node.</summary>
    [RelayCommand]
    private void ViewValue(VisibleObjectNode? row)
    {
        var node = row?.Node.Node;
        if (node is null)
            return;

        var providers = _pluginCatalog.Plugins.SelectMany(p => p.ViewProviders).ToArray();
        var view = ValueViewBuilder.Build(node, providers);
        if (view is null)
        {
            StatusText = "该节点没有可查看的值";
            return;
        }

        var window = new Controls.ValueViewerWindow(view)
        {
            Owner = System.Windows.Application.Current?.MainWindow,
        };
        window.Show(); // non-modal: several viewers can stay open side by side
    }

    /// <summary>Persists the watch target list to an .ovwatch file (paths only, no values).</summary>
    [RelayCommand]
    private void SaveWatch()
    {
        if (_watchTargets.Count == 0)
        {
            StatusText = "Watch 列表为空,没有可保存的配置";
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "保存 Watch 配置",
            Filter = $"Watch 配置 (*{WatchListJson.FileExtension})|*{WatchListJson.FileExtension}",
            FileName = "watch" + WatchListJson.FileExtension,
        };
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            File.WriteAllText(dialog.FileName, WatchListJson.Serialize(_watchTargets));
        }
        catch (Exception ex)
        {
            StatusText = $"保存 Watch 配置失败: {ex.Message}";
            return;
        }

        StatusText = $"Watch 配置已保存到 {dialog.FileName}(仅含路径)";
    }

    /// <summary>Loads watch targets from an .ovwatch file; duplicates are skipped.</summary>
    [RelayCommand]
    private async Task LoadWatchAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "加载 Watch 配置",
            Filter = $"Watch 配置 (*{WatchListJson.FileExtension})|*{WatchListJson.FileExtension}|JSON 文件 (*.json)|*.json",
        };
        if (dialog.ShowDialog() != true)
            return;

        IReadOnlyList<WatchTarget>? loaded;
        try
        {
            loaded = WatchListJson.Deserialize(File.ReadAllText(dialog.FileName));
        }
        catch (Exception ex)
        {
            StatusText = $"读取 Watch 配置失败: {ex.Message}";
            return;
        }

        if (loaded is null)
        {
            StatusText = "文件不是有效的 Watch 配置";
            return;
        }

        var added = 0;
        foreach (var target in loaded)
        {
            if (!_watchTargets.Any(t => string.Equals(t.StablePath, target.StablePath, StringComparison.Ordinal)))
            {
                _watchTargets.Add(target);
                added++;
            }
        }

        await RefreshWatchAsync();
        StatusText = $"已加载 {added} 个 Watch 目标(共 {_watchTargets.Count} 项)";
    }

    private static string DescribeEditFailure(NodeEditResult result)
        => result.Outcome switch
        {
            NodeEditOutcome.ConversionFailed => $"输入无效: {result.Error}",
            NodeEditOutcome.SetterFailed => $"写入失败: {result.Error}",
            NodeEditOutcome.NotEditable => "该节点不可编辑。",
            NodeEditOutcome.Stale => "会话已切换,编辑已取消。",
            _ => result.Error ?? "写入失败。",
        };

    private static string BuildEditHint(Type? declaredType)
    {
        var typeName = Core.Metadata.TypeNames.Get(declaredType);
        var acceptsNull = declaredType is null
            || !declaredType.IsValueType
            || Nullable.GetUnderlyingType(declaredType) is not null;
        return acceptsNull
            ? $"{typeName} · 输入 null 置空 · Enter 确认 · Esc 取消"
            : $"{typeName} · Enter 确认 · Esc 取消";
    }

    /// <summary>Syncs the edited row after a successful write; reloads the subtree when the value was replaced.</summary>
    private async Task SyncAfterEditAsync(ObjectNodeViewModel vm)
    {
        vm.RaiseDataChanged();

        // The core write invalidated children of a replaced value: reload if expanded.
        if (vm.Node.Children.Count == 0
            && vm.Node.LoadState == NodeLoadState.NotLoaded
            && vm.Node.Kind != ObjectNodeKind.Root
            && vm.IsExpanded)
        {
            vm.IsExpanded = false;
            VisibleNodes.Collapse(vm);
            await ToggleAsync(vm);
        }
    }

    // ---------- Snapshots & Diff (PRD FR-110~115) ----------

    [RelayCommand]
    private void CaptureSnapshot()
    {
        var session = _session;
        var rootVm = _rootVm;
        if (session?.Root is null)
            return;

        var name = $"快照 {Snapshots.Count + 1}";
        var snapshot = SnapshotBuilder.Capture(name, session.Root, session.Options);
        var record = new SnapshotRecord($"{name} @ {DateTime.Now:HH:mm:ss}", snapshot.CreatedAt, snapshot);
        Snapshots.Add(record);
        SelectedSnapshot = record;
        StatusText = $"{name} 已创建(仅含已加载节点,敏感值只保存掩码)";
    }

    /// <summary>
    /// Diffs the base snapshot (A) against either a second snapshot (B) or the live tree.
    /// Diff items carry stable paths so they can navigate back into the tree (FR-112).
    /// </summary>
    [RelayCommand]
    private void CompareSnapshots()
    {
        var session = _session;
        var before = SelectedSnapshot?.Snapshot;
        if (session?.Root is null || before is null)
        {
            StatusText = "请先选择基准快照(A)";
            return;
        }

        var after = SelectedSnapshotB?.Snapshot
            ?? SnapshotBuilder.Capture("current", session.Root, session.Options);
        var diff = SnapshotDiffer.Diff(before, after);
        _lastDiff = diff;
        ApplyDiffFilter();

        BottomTabIndex = 1;
        UpdateBottomState();
        StatusText = (SelectedSnapshotB is null ? "对比完成(A vs 当前): " : "对比完成(A vs B): ")
            + $"{diff.Count(SnapshotNodeState.Added)} 新增 / {diff.Count(SnapshotNodeState.Removed)} 移除 / "
            + $"{diff.Count(SnapshotNodeState.Changed)} 变化 / {diff.Count(SnapshotNodeState.TypeChanged)} 类型变化 / {diff.UnchangedCount} 未变化";
    }

    /// <summary>Rebuilds the visible diff list from _lastDiff under the current filter.</summary>
    private void ApplyDiffFilter()
    {
        DiffResults.Clear();
        if (_lastDiff is null)
            return;

        var filter = DiffFilterIndex switch
        {
            1 => SnapshotNodeState.Changed,
            2 => SnapshotNodeState.Added,
            3 => SnapshotNodeState.Removed,
            4 => SnapshotNodeState.TypeChanged,
            _ => (SnapshotNodeState?)null,
        };

        foreach (var difference in _lastDiff.Differences)
        {
            if (filter is not null && difference.State != filter)
                continue;

            var detail = difference.State switch
            {
                SnapshotNodeState.Added => $"+ {difference.After}",
                SnapshotNodeState.Removed => $"- {difference.Before}",
                _ => $"{difference.Before} → {difference.After}",
            };
            DiffResults.Add(new DiffResultItem(
                difference.State.ToString(), difference.DisplayPath, detail, difference.StablePath));
        }
    }

    partial void OnDiffFilterIndexChanged(int value)
        => ApplyDiffFilter();

    /// <summary>Navigates the tree to a diff item's node (expands ancestors; reports misses).</summary>
    [RelayCommand]
    private async Task NavigateToDiffAsync(DiffResultItem? item)
    {
        if (item is null)
            return;

        if (!ObjectPathResolver.TryParseStablePath(item.StablePath, out var path))
        {
            StatusText = $"无法解析稳定路径: {item.StablePath}";
            return;
        }

        var found = await NavigateToAsync(path);
        StatusText = found
            ? $"已定位: {item.DisplayPath}"
            : $"无法定位: {item.DisplayPath}(节点未加载或已不存在)";
    }

    [RelayCommand]
    private void SaveSnapshot(SnapshotRecord? record)
    {
        if (record is not { Snapshot: { } snapshot })
        {
            StatusText = "请先选择要保存的快照";
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "保存快照",
            Filter = $"对象快照 (*{SnapshotJson.FileExtension})|*{SnapshotJson.FileExtension}",
            FileName = SanitizeFileName(record.DisplayName) + SnapshotJson.FileExtension,
        };
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            File.WriteAllText(dialog.FileName, SnapshotJson.Serialize(snapshot));
        }
        catch (Exception ex)
        {
            StatusText = $"保存快照失败: {ex.Message}";
            return;
        }

        StatusText = $"快照已保存到 {dialog.FileName}(仅含掩码值)";
    }

    [RelayCommand]
    private void LoadSnapshots()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "打开快照",
            Filter = $"对象快照 (*{SnapshotJson.FileExtension})|*{SnapshotJson.FileExtension}|JSON 文件 (*.json)|*.json",
            Multiselect = true,
        };
        if (dialog.ShowDialog() != true)
            return;

        var loaded = 0;
        foreach (var file in dialog.FileNames)
        {
            ObjectSnapshot? snapshot;
            try
            {
                snapshot = SnapshotJson.Deserialize(File.ReadAllText(file));
            }
            catch (Exception ex)
            {
                StatusText = $"读取 {Path.GetFileName(file)} 失败: {ex.Message}";
                continue;
            }

            if (snapshot is null)
            {
                StatusText = $"{Path.GetFileName(file)} 不是有效的快照文件";
                continue;
            }

            Snapshots.Add(new SnapshotRecord($"{snapshot.Name} @ {Path.GetFileName(file)}", snapshot.CreatedAt, snapshot));
            loaded++;
        }

        if (loaded > 0)
            StatusText = $"已加载 {loaded} 个快照(可与当前树或彼此对比)";
    }

    [RelayCommand]
    private void RenameSnapshot(SnapshotRecord? record)
    {
        if (record is null)
            return;

        var name = Controls.InputDialog.Show(
            System.Windows.Application.Current?.MainWindow, "重命名快照", "快照名称:", record.DisplayName);
        if (string.IsNullOrWhiteSpace(name))
            return;

        var renamed = record with { DisplayName = name };
        var index = Snapshots.IndexOf(record);
        Snapshots[index] = renamed;
        if (ReferenceEquals(SelectedSnapshot, record))
            SelectedSnapshot = renamed;
        if (ReferenceEquals(SelectedSnapshotB, record))
            SelectedSnapshotB = renamed;
    }

    [RelayCommand]
    private void DeleteSnapshot(SnapshotRecord? record)
    {
        if (record is null)
            return;

        Snapshots.Remove(record);
        if (ReferenceEquals(SelectedSnapshot, record))
            SelectedSnapshot = null;
        if (ReferenceEquals(SelectedSnapshotB, record))
            SelectedSnapshotB = null;
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Where(c => !invalid.Contains(c)).ToArray();
        var clean = new string(chars).Trim();
        return clean.Length == 0 ? "snapshot" : clean;
    }

    /// <summary>
    /// Exports a Markdown report of the selected snapshot (or, when none is selected,
    /// a fresh capture of the current tree). Reports are built from snapshot data
    /// only, so they can never bypass masking (NFR-023).
    /// </summary>
    [RelayCommand]
    private void ExportSnapshotReport(SnapshotRecord? record)
    {
        var session = _session;
        if (record is { Snapshot: { } snapshot })
        {
            WriteReport(() => SnapshotReportBuilder.BuildMarkdown(snapshot), SanitizeFileName(record.DisplayName), "快照报告");
            return;
        }

        if (session?.Root is null)
        {
            StatusText = "没有可导出的内容(先选择快照或打开一个对象)";
            return;
        }

        var current = SnapshotBuilder.Capture("current", session.Root, session.Options);
        WriteReport(() => SnapshotReportBuilder.BuildMarkdown(current), "current-report", "当前树报告");
    }

    [RelayCommand]
    private void ExportDiffReport()
    {
        if (_lastDiff is null || SelectedSnapshot is null)
        {
            StatusText = "请先执行快照对比,再导出 Diff 报告";
            return;
        }

        var beforeName = SelectedSnapshot.DisplayName;
        var afterName = SelectedSnapshotB?.DisplayName ?? "当前实时树";
        WriteReport(() => SnapshotReportBuilder.BuildMarkdownDiff(beforeName, afterName, _lastDiff), "diff-report", "对比报告");
    }

    /// <summary>Picks a plugin assembly and loads it into an isolated catalog (TODO 2.0 §1).</summary>
    [RelayCommand]
    private void LoadPlugin()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "加载插件程序集",
            Filter = "插件程序集 (*.dll)|*.dll",
        };
        if (dialog.ShowDialog() != true)
            return;

        _pluginCatalog.LoadFile(dialog.FileName);

        var names = string.Join(", ", _pluginCatalog.Plugins.Select(p => $"{p.Name} {p.Version}"));
        var failures = _pluginCatalog.Errors.Count;
        StatusText = failures > 0
            ? $"插件 {_pluginCatalog.Plugins.Count} 个({_pluginCatalog.Errors[^1].Error})"
            : $"已加载插件: {names}(重新加载对象后生效)";
    }

    /// <summary>Session diagnostics report: stats top-N tables plus the loaded tree.</summary>
    [RelayCommand]
    private void ExportDiagnosticsReport()
    {
        var root = _session?.Root;
        if (root is null)
        {
            StatusText = "没有可导出的会话(先打开一个对象)";
            return;
        }

        var title = _rootVm?.Node.Name ?? "session";
        WriteReport(() => DiagnosticsReportBuilder.BuildMarkdown(title, root), "diagnostics-report", "诊断报告");
    }

    private void WriteReport(Func<string> build, string fileBaseName, string title)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = $"导出{title}",
            Filter = "Markdown 报告 (*.md)|*.md",
            FileName = fileBaseName + ".md",
        };
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            File.WriteAllText(dialog.FileName, build());
        }
        catch (Exception ex)
        {
            StatusText = $"导出{title}失败: {ex.Message}";
            return;
        }

        StatusText = $"{title}已导出: {dialog.FileName}(敏感值已脱敏)";
    }

    // ---------- Copy ----------

    [RelayCommand]
    private void CopyValue(VisibleObjectNode? row)
        => CopyToClipboard(row?.Node.ValueText);

    [RelayCommand]
    private void CopyDisplayPath(VisibleObjectNode? row)
        => CopyToClipboard(row?.Node.Node.Path.ToDisplayPath());

    [RelayCommand]
    private void CopyStablePath(VisibleObjectNode? row)
        => CopyToClipboard(row?.Node.Node.Path.ToStablePath());

    private static void CopyToClipboard(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return;
        try
        {
            Clipboard.SetText(text);
        }
        catch
        {
            // Clipboard can be locked by another process; copy failures are non-fatal.
        }
    }

    private void UpdateBottomState()
        => HasBottomContent = SearchResults.Count > 0 || DiffResults.Count > 0 || WatchItems.Count > 0;
}
