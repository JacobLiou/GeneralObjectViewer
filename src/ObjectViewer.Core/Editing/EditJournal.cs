using ObjectViewer.Core.Graph;

namespace ObjectViewer.Core.Editing;

/// <summary>One successfully applied edit, kept so it can be undone / redone.</summary>
public sealed record EditJournalEntry(ObjectNode Node, string NodeName, string OldText, string NewText);

/// <summary>
/// In-session edit history for Ctrl+Z / Ctrl+Y (PRD FR-122). A cursor-based list:
/// new edits truncate the redo tail; undo/redo replay goes through the normal
/// write pipeline (re-validated, re-converted with the session culture), so a
/// replay is never a blind assignment. Entries hold the pre-edit text, never a
/// serialized object graph; sensitive members are never editable, so their raw
/// values can never end up here (NFR-023).
/// </summary>
public sealed class EditJournal
{
    private readonly List<EditJournalEntry> _entries = [];

    /// <summary>Index of the last applied entry; -1 when nothing has been applied.</summary>
    private int _cursor = -1;

    public int Capacity { get; }

    public EditJournal(int capacity = 100)
        => Capacity = Math.Max(1, capacity);

    public int Count => _entries.Count;

    public bool CanUndo => _cursor >= 0;

    public bool CanRedo => _cursor < _entries.Count - 1;

    public EditJournalEntry? PeekUndo()
        => CanUndo ? _entries[_cursor] : null;

    public EditJournalEntry? PeekRedo()
        => CanRedo ? _entries[_cursor + 1] : null;

    /// <summary>Records a successfully applied edit; drops the redo tail (new branch).</summary>
    public void Record(ObjectNode node, string oldText, string newText)
    {
        ArgumentNullException.ThrowIfNull(node);

        if (_cursor < _entries.Count - 1)
            _entries.RemoveRange(_cursor + 1, _entries.Count - _cursor - 1);

        _entries.Add(new EditJournalEntry(node, node.Name, oldText, newText));
        if (_entries.Count > Capacity)
        {
            _entries.RemoveAt(0);
            _cursor = _entries.Count - 1;
        }
        else
        {
            _cursor = _entries.Count - 1;
        }
    }

    /// <summary>Called after a successful undo replay; moves the cursor onto the previous entry.</summary>
    public void CommitUndo()
    {
        if (CanUndo)
            _cursor--;
    }

    /// <summary>Called after a successful redo replay; moves the cursor onto the next entry.</summary>
    public void CommitRedo()
    {
        if (CanRedo)
            _cursor++;
    }

    /// <summary>History is bound to the session's object identity; switching roots starts fresh.</summary>
    public void Clear()
    {
        _entries.Clear();
        _cursor = -1;
    }
}
