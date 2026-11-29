using TimeTracker.Core;
using TimeTracker.Core.Timesheet;
using Xunit;

namespace TimeTracker.Tests;

public class TimesheetEditorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tt-editor-" + Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;
    private readonly CsvLog _log;
    private readonly TimesheetEditor _ed;
    private static readonly DateTime D = new(2026, 11, 26);

    public TimesheetEditorTests()
    {
        Directory.CreateDirectory(_dir);
        _paths = new AppPaths(_dir);
        _log = new CsvLog(_paths);
        _ed = new TimesheetEditor(_log);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static TimeBlock B(int h1, int h2, string code = "A") => new()
    {
        ProjectId = "p" + code, ProjectCode = code, ProjectName = code,
        StartLocal = D.AddHours(h1), EndLocal = D.AddHours(h2),
        DurationSeconds = (h2 - h1) * 3600, Notes = "n",
    };

    private List<TimeBlock> Rows() => _log.ReadMonth(2026, 11).OrderBy(b => b.StartLocal).ToList();

    [Fact]
    public void Add_UndoRedo()
    {
        Assert.True(_ed.Execute(_ed.Add(B(9, 10))));
        var id = Assert.Single(Rows()).Id;

        _ed.Undo();
        Assert.Empty(Rows());
        _ed.Redo();
        Assert.Equal(id, Assert.Single(Rows()).Id);
    }

    [Fact]
    public void Delete_UndoRestoresSameRow()
    {
        _log.Append(B(9, 10));
        var row = Assert.Single(Rows());

        Assert.True(_ed.Execute(_ed.Delete(row)));
        Assert.Empty(Rows());
        _ed.Undo();
        var back = Assert.Single(Rows());
        Assert.Equal((row.Id, row.StartLocal, row.Notes), (back.Id, back.StartLocal, back.Notes));
    }

    [Fact]
    public void Split_AsBatch_IsOneUndoStep()
    {
        _log.Append(B(9, 11));
        var row = Assert.Single(Rows());
        var tail = B(10, 11);
        Assert.True(_ed.Execute(_ed.Batch("Split block",
            _ed.Update("Shorten", (row, new TimeBlock { StartLocal = row.StartLocal, EndLocal = D.AddHours(10), Notes = row.Notes })),
            _ed.Add(tail))));
        Assert.Equal(2, Rows().Count);

        _ed.Undo();
        var back = Assert.Single(Rows());
        Assert.Equal(D.AddHours(11), back.EndLocal);
        _ed.Redo();
        Assert.Equal(2, Rows().Count);
    }

    [Fact]
    public void MoveWithPush_IsOneUndoStep()
    {
        _log.Append(B(9, 10, "A"));
        _log.Append(B(10, 11, "B"));
        var (a, b) = (Rows()[0], Rows()[1]);

        var cmd = _ed.Update("Move block",
            (a, new TimeBlock { StartLocal = D.AddHours(9.5), EndLocal = D.AddHours(10.5), Notes = a.Notes }),
            (b, new TimeBlock { StartLocal = D.AddHours(10.5), EndLocal = D.AddHours(11.5), Notes = b.Notes }));
        Assert.True(_ed.Execute(cmd));
        Assert.Equal(D.AddHours(10.5), Rows()[1].StartLocal);

        _ed.Undo();
        Assert.Equal(new[] { D.AddHours(9), D.AddHours(10) }, Rows().Select(r => r.StartLocal));
        Assert.Equal(new[] { "A", "B" }, Rows().Select(r => r.ProjectCode));
    }

    [Fact]
    public void ProjectChange_UndoRestoresProject()
    {
        _log.Append(B(9, 10, "A"));
        var row = Assert.Single(Rows());
        var change = new TimeBlock { StartLocal = row.StartLocal, EndLocal = row.EndLocal, Notes = "x",
            ProjectId = "pZ", ProjectCode = "Z", ProjectName = "Z" };

        _ed.Execute(_ed.Update("Change project", (row, change)));
        Assert.Equal(("Z", "x"), (Rows()[0].ProjectCode, Rows()[0].Notes));
        _ed.Undo();
        Assert.Equal(("A", "n", row.Id), (Rows()[0].ProjectCode, Rows()[0].Notes, Rows()[0].Id));
    }

    [Fact]
    public void LegacyRow_CanBeEditedAndUndone()
    {
        // A pre-id row: 9 columns, no ProjectId/BlockId.
        File.WriteAllLines(_paths.LogFileFor(D), new[]
        {
            string.Join(",", CsvLog.Header),
            "2026-11-26,OLD,1,Old,2026-11-26 09:00:00,2026-11-26 10:00:00,3600,1.0,legacy",
        });
        var row = Assert.Single(Rows());
        Assert.StartsWith("legacy:", row.Id);

        _ed.Execute(_ed.Update("Resize", (row, new TimeBlock { StartLocal = row.StartLocal, EndLocal = D.AddHours(11), Notes = row.Notes })));
        Assert.Equal(D.AddHours(11), Rows()[0].EndLocal);
        _ed.Undo();
        Assert.Equal(D.AddHours(10), Assert.Single(Rows()).EndLocal);
    }

    [Fact]
    public void MissingRow_FailsWithoutHistory_AndNewEditClearsRedo()
    {
        var ghost = B(9, 10);
        ghost.Id = "nope";
        Assert.False(_ed.Execute(_ed.Delete(ghost)));
        Assert.False(_ed.CanUndo);

        _ed.Execute(_ed.Add(B(9, 10)));
        _ed.Undo();
        Assert.True(_ed.CanRedo);
        _ed.Execute(_ed.Add(B(11, 12)));
        Assert.False(_ed.CanRedo);
    }

    [Fact]
    public void HistoryIsCapped()
    {
        var ed = new TimesheetEditor(_log, historyLimit: 2);
        for (int h = 0; h < 4; h++) ed.Execute(ed.Add(B(h, h + 1)));
        Assert.True(ed.Undo());
        Assert.True(ed.Undo());
        Assert.False(ed.Undo());
        Assert.Equal(2, Rows().Count); // oldest two stay
    }
}
