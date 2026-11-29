namespace TimeTracker.Core.Timesheet;

/// <summary>A reversible change to the log. <see cref="Do"/> returns false (and changes nothing)
/// if the target row is gone.</summary>
public interface IEditCommand
{
    string Label { get; }
    bool Do();
    void Undo();
}

/// <summary>
/// Every block edit goes through here (ADR 0006): runs commands and keeps undo/redo history.
/// UI code builds commands with the factory methods and never writes the log itself.
/// </summary>
public sealed class TimesheetEditor
{
    private readonly CsvLog _log;
    private readonly Stack<IEditCommand> _undo = new(), _redo = new();
    private readonly int _limit;

    public TimesheetEditor(CsvLog log, int historyLimit = 100) { _log = log; _limit = historyLimit; }

    /// <summary>Raised after any change, undo or redo, so views can re-read.</summary>
    public event Action? Changed;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoLabel => CanUndo ? _undo.Peek().Label : null;
    public string? RedoLabel => CanRedo ? _redo.Peek().Label : null;

    public bool Execute(IEditCommand cmd)
    {
        if (!cmd.Do()) return false;
        _undo.Push(cmd);
        _redo.Clear();
        if (_undo.Count > _limit) Trim();
        Changed?.Invoke();
        return true;
    }

    public bool Undo()
    {
        if (!CanUndo) return false;
        var cmd = _undo.Pop();
        cmd.Undo();
        _redo.Push(cmd);
        Changed?.Invoke();
        return true;
    }

    public bool Redo()
    {
        if (!CanRedo) return false;
        var cmd = _redo.Pop();
        if (!cmd.Do()) { Changed?.Invoke(); return false; } // row changed underneath; drop it
        _undo.Push(cmd);
        Changed?.Invoke();
        return true;
    }

    private void Trim()
    {
        var keep = _undo.Take(_limit).Reverse().ToList();
        _undo.Clear();
        foreach (var c in keep) _undo.Push(c);
    }

    // ---- commands ----

    public IEditCommand Add(TimeBlock block) => new AddCmd(_log, block);

    public IEditCommand Delete(TimeBlock block) => new DeleteCmd(_log, Clone(block.Whole ?? block));

    /// <summary>Rewrites one or more stored rows together (a move plus the blocks it pushed is one
    /// undo step). Each <c>After</c> carries the new start/end/notes/unscheduled; a non-empty
    /// <c>After.ProjectId</c> also reassigns the project, same as <see cref="CsvLog.UpdateBlock"/>.</summary>
    public IEditCommand Update(string label, params (TimeBlock Original, TimeBlock After)[] edits)
        => new UpdateCmd(_log, label, edits.Select(e => Plan(e.Original.Whole ?? e.Original, e.After)).ToList());

    /// <summary>Several commands as one undo step (split = shorten + add). If one fails, the
    /// ones before it are undone and nothing changes.</summary>
    public IEditCommand Batch(string label, params IEditCommand[] commands) => new BatchCmd(label, commands);

    private static (TimeBlock Before, TimeBlock After) Plan(TimeBlock row, TimeBlock change)
    {
        var before = Clone(row);
        var after = Clone(row);
        if (string.IsNullOrEmpty(after.Id) || after.Id.StartsWith("legacy:", StringComparison.Ordinal))
            after.Id = Guid.NewGuid().ToString("N"); // CsvLog keeps it, so undo can find the row
        after.StartLocal = change.StartLocal;
        after.EndLocal = change.EndLocal;
        after.Notes = change.Notes ?? row.Notes;
        after.Unscheduled = change.Unscheduled;
        if (!string.IsNullOrEmpty(change.ProjectId))
        {
            after.ProjectId = change.ProjectId; after.ProjectCode = change.ProjectCode;
            after.Asn = change.Asn; after.ProjectName = change.ProjectName;
        }
        return (before, after);
    }

    private static TimeBlock Clone(TimeBlock b) => new()
    {
        Id = b.Id, ProjectId = b.ProjectId, ProjectCode = b.ProjectCode, Asn = b.Asn, ProjectName = b.ProjectName,
        StartLocal = b.StartLocal, EndLocal = b.EndLocal, DurationSeconds = b.DurationSeconds,
        Notes = b.Notes, Unscheduled = b.Unscheduled,
    };

    private sealed class BatchCmd(string label, IEditCommand[] cmds) : IEditCommand
    {
        public string Label => label;

        public bool Do()
        {
            for (int i = 0; i < cmds.Length; i++)
            {
                if (cmds[i].Do()) continue;
                for (int j = i - 1; j >= 0; j--) cmds[j].Undo();
                return false;
            }
            return true;
        }

        public void Undo()
        {
            for (int i = cmds.Length - 1; i >= 0; i--) cmds[i].Undo();
        }
    }

    private sealed class AddCmd(CsvLog log, TimeBlock block) : IEditCommand
    {
        public string Label => "Add block";
        public bool Do() { log.Append(block); return true; } // Append assigns Id on first run; redo reuses it
        public void Undo() => log.DeleteBlock(block);
    }

    private sealed class DeleteCmd(CsvLog log, TimeBlock row) : IEditCommand
    {
        public string Label => "Delete block";
        public bool Do() => log.DeleteBlock(row);
        public void Undo() => log.Append(Clone(row));
    }

    private sealed class UpdateCmd(CsvLog log, string label, List<(TimeBlock Before, TimeBlock After)> rows) : IEditCommand
    {
        public string Label => label;

        // shortcut: UpdateBlock only rewrites project columns when ProjectId is set, so a legacy
        // row with no ProjectId can't have a project change undone; rare, fix if seen.
        public bool Do()
        {
            for (int i = 0; i < rows.Count; i++)
            {
                if (log.UpdateBlock(rows[i].Before, rows[i].After)) continue;
                for (int j = i - 1; j >= 0; j--) log.UpdateBlock(rows[j].After, rows[j].Before);
                return false;
            }
            return true;
        }

        public void Undo()
        {
            for (int i = rows.Count - 1; i >= 0; i--) log.UpdateBlock(rows[i].After, rows[i].Before);
        }
    }
}
