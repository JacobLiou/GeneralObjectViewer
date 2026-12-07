namespace ObjectViewer.Core.Graph;

/// <summary>
/// Per-node observation counters for the heat-map / diagnostics view (TODO 1.2 §6).
/// Counts member getter re-reads (refresh / post-write), batch child loads on the
/// parent, refreshes, changes and read errors. Counters live on the node so they
/// survive refreshes; they are diagnostics only and never affect behavior.
/// </summary>
public sealed class NodeStatistics
{
    /// <summary>Getter re-reads timed via <see cref="RecordRead"/>.</summary>
    public int ReadCount { get; private set; }

    /// <summary>Cumulative getter re-read time in milliseconds.</summary>
    public double TotalReadMs { get; private set; }

    /// <summary>Slowest single getter re-read in milliseconds.</summary>
    public double MaxReadMs { get; private set; }

    /// <summary>Most recent getter re-read time in milliseconds.</summary>
    public double LastReadMs { get; private set; }

    /// <summary>Times this node went through <see cref="ObjectGraphExplorer.RefreshAsync"/>.</summary>
    public int RefreshCount { get; private set; }

    /// <summary>Times a read/edit observed a changed value or a new error.</summary>
    public int ChangeCount { get; private set; }

    /// <summary>Times a getter read or child load ended in an error.</summary>
    public int ErrorCount { get; private set; }

    /// <summary>Most recent batch child-load time in milliseconds (expansion or LoadMore page).</summary>
    public double LastChildrenLoadMs { get; private set; }

    /// <summary>Children materialized by the most recent batch load.</summary>
    public int LastChildrenLoadCount { get; private set; }

    public double AverageReadMs => ReadCount == 0 ? 0 : TotalReadMs / ReadCount;

    internal void RecordRead(TimeSpan elapsed)
    {
        var ms = elapsed.TotalMilliseconds;
        ReadCount++;
        TotalReadMs += ms;
        LastReadMs = ms;
        if (ms > MaxReadMs)
            MaxReadMs = ms;
    }

    internal void RecordRefresh() => RefreshCount++;

    internal void RecordChange() => ChangeCount++;

    internal void RecordError() => ErrorCount++;

    internal void RecordChildrenLoad(TimeSpan elapsed, int count)
    {
        LastChildrenLoadMs = elapsed.TotalMilliseconds;
        LastChildrenLoadCount = count;
    }
}
