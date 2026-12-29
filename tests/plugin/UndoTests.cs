using System.Globalization;
using System.Text.Json.Nodes;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;

namespace Civil3DMcpPlugin;

/// <summary>
/// The Undo of the plugin's own last write against a simulated Undo list.
/// AutoCAD's real list, its events and what Civil 3D recomputes are not
/// modelled here; the live check covers them.
/// </summary>
internal static partial class PluginCoreTests
{
  /// <summary>What Undo steps the drawing has, and what is in it.</summary>
  private sealed class SimulatedDrawing
  {
    private readonly List<(long[] Added, long[] Erased, long[] Modified)> _steps = new();
    private (long[] Added, long[] Erased, long[] Modified)? _undone;
    internal HashSet<long> Present { get; } = new() { 1, 2, 3, 4, 5 };
    internal int UndoCount { get; private set; }
    internal int RedoCount { get; private set; }
    internal bool CancelUndo { get; set; }
    internal bool RedoFindsNothing { get; set; }
    /// <summary>The drawing's setting; a step on the list can hold a change of it alone.</summary>
    internal string Setting { get; private set; } = "0";
    private readonly Dictionary<int, (string Before, string After)> _settings = new();
    /// <summary>The class of an object, when it is not a line.</summary>
    internal Dictionary<long, string> ClassNames { get; } = new();
    private long _next = 100;

    internal void Attach(ModalTestHost host)
    {
      host.HostCommands["U"] = Undo;
      host.HostCommands["REDO"] = Redo;
      DrawingChangeTracker.Traces = footprint => new WriteTraces(
        (int)Present.Count(handle => handle >= footprint.FirstNewHandle && handle < footprint.EndHandle),
        footprint.Erased.Count(handle => !Present.Contains(handle)),
        new Dictionary<string, int> { ["AcDbLine"] = 1 });
    }

    internal void EmptyStep() => _steps.Add(([], [], []));

    internal WriteFootprint SettingStep(string value)
    {
      _settings[_steps.Count] = (Setting, value);
      Setting = value;
      return Step();
    }

    /// <summary>A step on the list; the footprint is what the plugin would note of it.</summary>
    internal WriteFootprint Step(int add = 0, long[]? erase = null, long[]? modify = null)
    {
      var first = _next;
      var added = Enumerable.Range(0, add).Select(_ => _next++).ToArray();
      Present.UnionWith(added);
      Present.ExceptWith(erase ?? []);
      _steps.Add((added, erase ?? [], modify ?? []));
      return new WriteFootprint(first, _next, add, erase ?? [], modify ?? [], Truncated: false);
    }

    private bool Undo(Document document)
    {
      UndoCount++;
      if (CancelUndo) return false;
      if (_steps.Count == 0) return true;
      var step = _steps[^1];
      _steps.RemoveAt(_steps.Count - 1);
      _undone = step;
      Present.ExceptWith(step.Added);
      Present.UnionWith(step.Erased);
      if (_settings.TryGetValue(_steps.Count, out var setting)) Set(document, setting.Before);
      Raise(document, step);
      return true;
    }

    private bool Redo(Document document)
    {
      RedoCount++;
      if (RedoFindsNothing || _undone is not { } step) return true;
      _undone = null;
      if (_settings.TryGetValue(_steps.Count, out var setting)) Set(document, setting.After);
      _steps.Add(step);
      Present.UnionWith(step.Added);
      Present.ExceptWith(step.Erased);
      Raise(document, step);
      return true;
    }

    private void Set(Document document, string value)
    {
      Setting = value;
      document.Database.RaiseSettingChanged("CLAYER");
    }

    private void Raise(Document document, (long[] Added, long[] Erased, long[] Modified) step)
    {
      var database = document.Database;
      foreach (var handle in step.Added) database.RaiseUnappended(Entity(handle));
      foreach (var handle in step.Erased) database.RaiseErased(Entity(handle));
      foreach (var handle in step.Modified) database.RaiseModified(Entity(handle, ClassNames.GetValueOrDefault(handle, "AcDbLine")));
    }
  }

  private static DBObject Entity(long handle, string className = "AcDbLine")
    => new() { ObjectId = new ObjectId(new Handle(handle), className) };

  private static SimulatedDrawing StartUndoTest()
  {
    ResetEnvironment();
    ClearSafetyFiles();
    UndoWatch.FollowUp = TimeSpan.Zero;
    var drawing = new SimulatedDrawing();
    drawing.Attach(_modalHost!);
    return drawing;
  }

  /// <summary>Sends one write whose script does what the step says; gives back its receipt.</summary>
  private static async Task<JsonObject> WriteStepAsync(
    Func<WriteFootprint?> step, string description = "Trial write", string code = "body")
  {
    DrawingChangeTracker.NextFootprint = step;
    var request = JsonNode.Parse(CreateGuardedWriteRequest("undo-write", code))!;
    request["params"]!["description"] = description;
    var answer = JsonNode.Parse(await SendAsync(request.ToJsonString()))!;
    DrawingChangeTracker.NextFootprint = null;
    Assert(answer["error"] == null, $"the write must succeed, got {answer.ToJsonString()}");
    return answer["receipt"]!.AsObject();
  }

  private static string UndoRequest(string writeId, Action<JsonObject>? adjust = null)
  {
    var parameters = new JsonObject
    {
      ["writeId"] = writeId, ["expectedDrawing"] = Guard(ActualPath, ActualFingerprint),
    };
    adjust?.Invoke(parameters);
    return new JsonObject
    {
      ["jsonrpc"] = "2.0", ["id"] = "undo", ["method"] = "undoWrite", ["params"] = parameters,
    }.ToJsonString();
  }

  private static async Task<JsonObject> UndoAsync(string writeId, Action<JsonObject>? adjust = null)
    => JsonNode.Parse(await SendAsync(UndoRequest(writeId, adjust)).WaitAsync(TimeSpan.FromSeconds(10)))!.AsObject();

  private static void AssertRefused(JsonObject answer, string reason)
    => Assert(answer["error"]?["code"]?.GetValue<string>() == "CIVIL3D.UNDO_REFUSED"
      && answer["error"]!["message"]!.GetValue<string>().Contains(reason, StringComparison.Ordinal),
      $"expected a refusal with '{reason}', got {answer.ToJsonString()}");

  private static async Task<JsonNode?> LastWriteAsync()
  {
    ActiveDrawingTracker.Refresh();
    return (await GetHealthAsync())["lastWrite"];
  }

  private static async Task UndoOwnWriteAsync()
  {
    var drawing = StartUndoTest();
    Assert(await LastWriteAsync() == null, "nothing was written yet");
    var receipt = await WriteStepAsync(() => drawing.Step(add: 3, erase: [2], modify: [4]), "Three lines");
    var id = receipt["writeId"]!.GetValue<string>();
    Assert(Guid.TryParseExact(id, "N", out _), "a write without a key gets an id of its own");
    var last = await LastWriteAsync();
    Assert(last?["writeId"]?.GetValue<string>() == id && last["undoable"]!.GetValue<bool>()
      && last["description"]!.GetValue<string>() == "Three lines", "health names the last write");

    // A preview and a failed script each leave an empty step above the write; a query leaves none.
    drawing.EmptyStep();
    var preview = JsonNode.Parse(CreateGuardedWriteRequest("undo-preview", "body"))!;
    preview["params"]!["preview"] = true;
    AssertResult(await SendAsync(preview.ToJsonString()), "ok");
    AssertResult(await SendAsync(CreateRequest("undo-query", readOnly: true)), "ok");
    // The user looks around.
    // A zoom and a pan change Map 3D's display map, then and when they are undone, and the view
    // table: no sign of work in the drawing.
    drawing.ClassNames[8] = "AcMapDMMap";
    foreach (var command in new[] { "ZOOM", "-PAN" })
    {
      drawing.Step(modify: [8]);
      CurrentDocument.StartCommand(command);
      CurrentDatabase.RaiseModified(Entity(8, "AcMapDMMap"));
      CurrentDatabase.RaiseModified(Entity(7, "AcMapDMBaseElement"));
      CurrentDocument.EndCommand(command);
    }
    CurrentDatabase.RaiseModified(Entity(9, "AcDbViewportTableRecord"));

    var answer = await UndoAsync(id);
    Assert(answer["result"]?["undone"]?.GetValue<bool>() == true, $"the write is undone, got {answer.ToJsonString()}");
    var undo = answer["receipt"]!["undo"]!;
    Assert(undo["writeId"]!.GetValue<string>() == id && undo["complete"]!.GetValue<bool>()
      && undo["removed"]!.GetValue<int>() == 3 && undo["restored"]!.GetValue<int>() == 1
      && undo["reverted"]!.GetValue<int>() == 1 && undo["steps"]!.GetValue<int>() == 4,
      $"the receipt counts what the Undo took back, got {undo.ToJsonString()}");
    Assert(answer["receipt"]!["committed"]!.GetValue<bool>() && answer["receipt"]!["saved"]!.GetValue<bool>() == false,
      "an undo changes the open drawing and saves nothing unless asked");
    Assert(drawing.Present.SetEquals([1L, 2, 3, 4, 5]) && drawing.RedoCount == 0, "the drawing is as before the write");
    var line = JsonNode.Parse(ReadJournalLines().Last())!;
    Assert(line["undoOf"]!.GetValue<string>() == id && line["ok"]!.GetValue<bool>(), "the journal names the undone write");
    Assert(await LastWriteAsync() == null, "nothing is left to undo");
    AssertRefused(await UndoAsync(id), "no write");
    Assert(RoslynExecutor.CallCount == 3, "an undo runs no script");
    await StopsListeningAsync();
  }

  /// <summary>With nothing left to undo the plugin takes its handlers off the drawing at an idle moment.</summary>
  private static async Task StopsListeningAsync()
  {
    CurrentDocument.StartCommand("LINE");
    CurrentDocument.EndCommand("LINE");
    await WaitUntilAsync(() => CurrentDatabase.ObjectHandlerCount == 0 && CurrentDocument.CommandHandlerCount == 0);
  }

  private static async Task UndoSeveralAndSaveAsync()
  {
    var drawing = StartUndoTest();
    var first = (await WriteStepAsync(() => drawing.Step(add: 1), "First"))["writeId"]!.GetValue<string>();
    var second = (await WriteStepAsync(() => drawing.Step(modify: [5]), "Second"))["writeId"]!.GetValue<string>();
    // A write that changed no object leaves a step, but nothing to undo.
    var idle = (await WriteStepAsync(() => drawing.Step(), "Nothing"))["writeId"]!.GetValue<string>();
    AssertRefused(await UndoAsync(idle), "no write");
    AssertRefused(await UndoAsync(first), "Undo that one first");
    Assert(drawing.UndoCount == 0, "a refusal touches nothing");

    var undone = await UndoAsync(second);
    Assert(undone["receipt"]!["undo"]!["reverted"]!.GetValue<int>() == 1
      && undone["receipt"]!["undo"]!["steps"]!.GetValue<int>() == 2, "a change of properties is seen by its events");
    Assert((await LastWriteAsync())!["writeId"]!.GetValue<string>() == first, "the write before it is the last one again");

    Application.DbMod = 1;
    CurrentDatabase.BeforeSaveAs = () => Application.DbMod = 0;
    var saved = await UndoAsync(first, parameters => parameters["saveDrawing"] = true);
    Assert(saved["receipt"]!["saved"]!.GetValue<bool>() && saved["receipt"]!["dbmodAfter"]!.GetValue<int>() == 0
      && CurrentDatabase.SaveAsCallCount == 1, $"saveDrawing saves after the undo, got {saved.ToJsonString()}");
    Assert(drawing.Present.SetEquals([1L, 2, 3, 4, 5]), "both writes are gone");
  }

  private static KeptValue KeptTargets(params string[] handles)
    => new("70FD", "Road", "guid/2/Lane/Offset", "baseline 1, region 1 (Main), slot 2 (Lane, Offset)", "targets", handles, IsList: true);

  private static KeptValue KeptSpacing(string value) => new("70FD", "Road", "guid", "baseline 1, region 1 (Main)", "MODAlongCurves", [value]);

  private static KeptValues Kept(params KeptValue[] items) => new(KeptKinds.CorridorRegions, items, Complete: true);

  private static void SetKeptReadings(params KeptValues[] readings)
  {
    KeptValueReader.Calls.Clear();
    KeptValueReader.Readings.Clear();
    foreach (var reading in readings) KeptValueReader.Readings.Enqueue(reading);
  }

  private const string TargetScript = "region.SetTargets(infos);";

  /// <summary>Seen live: after the Undo of a new corridor target the corridor is the old one and its target is not.</summary>
  private static async Task UndoKeptValuesAsync()
  {
    var gone = new KeptValue("70FE", "New", "guid", "baseline 1, region 1 (Main)", "MODAlongCurves", ["1"]);
    // before the write, after its Undo, after setting back -> valuesSetBack, notRestored, valuesUnread
    foreach (var (before, found, now, setBack, left, unread) in new[]
    {
      (Kept(KeptTargets(), KeptSpacing("0.2")), Kept(KeptTargets("7101"), KeptSpacing("0.2")), Kept(KeptTargets(), KeptSpacing("0.2")), 1, 0, false),
      (Kept(KeptTargets(), KeptSpacing("0.2")), Kept(KeptTargets("7101"), KeptSpacing("0.5")), Kept(KeptTargets("7101"), KeptSpacing("0.2")), 1, 1, false),
      (Kept(KeptTargets("7101", "7142")), Kept(KeptTargets("7142")), Kept(KeptTargets("7142")), 0, 1, false),
      (Kept(KeptTargets("7101")), Kept(KeptTargets("7101")), Kept(KeptTargets("7101")), 0, 0, false),
      (Kept(gone, KeptSpacing("0.2")), Kept(KeptSpacing("0.2")), Kept(KeptSpacing("0.2")), 0, 0, false),
      (Kept(KeptSpacing("0.2")) with { Complete = false }, Kept(KeptSpacing("0.2")), Kept(KeptSpacing("0.2")), 0, 0, true),
      (Kept(KeptSpacing("0.2")), Kept(KeptSpacing("0.5")), Kept(KeptSpacing("0.2")) with { Complete = false }, 1, 0, true),
    })
    {
      var drawing = StartUndoTest();
      SetKeptReadings(before, found, now);
      var id = (await WriteStepAsync(() => drawing.Step(modify: [4]), code: TargetScript))["writeId"]!.GetValue<string>();
      var answer = await UndoAsync(id);
      var undo = answer["receipt"]!["undo"]!;
      var complete = left == 0 && !unread;
      Assert(undo["complete"]!.GetValue<bool>() == complete && answer["result"]!["undone"]!.GetValue<bool>() == complete
        && (undo["valuesSetBack"]?.GetValue<int>() ?? 0) == setBack && (undo["notRestored"]?.AsArray().Count ?? 0) == left
        && (undo["valuesUnread"] != null) == unread && undo["reverted"]!.GetValue<int>() == 1, $"what stays is named, got {undo.ToJsonString()}");
      Assert(KeptValueReader.Calls.SequenceEqual(["read CorridorRegions, transactions 1", "set back CorridorRegions, transactions 0, locks 1"]),
        $"read before the script and set back after the Undo, got {string.Join("; ", KeptValueReader.Calls)}");
      if (left == 0 || setBack == 0) continue;
      Assert(undo["notRestored"]![0]!.ToJsonString() == """
        {"handle":"70FD","name":"Road","place":"baseline 1, region 1 (Main), slot 2 (Lane, Offset)","setting":"targets","before":[],"now":["7101"]}
        """.Trim(), $"both values are given, got {undo.ToJsonString()}");
    }

    // The write below it can still be undone: setting values back is no step of its own.
    var two = StartUndoTest();
    var first = (await WriteStepAsync(() => two.Step(add: 1)))["writeId"]!.GetValue<string>();
    SetKeptReadings(Kept(KeptTargets()), Kept(KeptTargets("7101")), Kept(KeptTargets()));
    var second = (await WriteStepAsync(() => two.Step(modify: [5]), code: TargetScript))["writeId"]!.GetValue<string>();
    Assert((await UndoAsync(second))["result"]!["undone"]!.GetValue<bool>() && (await UndoAsync(first))["result"]!["undone"]!.GetValue<bool>(),
      "both writes are undone");

    // A long list is cut and counted.
    var many = Enumerable.Range(0, 30).Select(i => KeptSpacing("1") with { Handle = i.ToString("X", CultureInfo.InvariantCulture) }).ToArray();
    var changed = Kept(many.Select(item => item with { Value = ["2"] }).ToArray());
    var report = new UndoReport { WriteId = "1", Kept = KeptValues.Outcome(Kept(many), changed, changed) }.ToJson();
    Assert(report["notRestored"]!.AsArray().Count == KeptOutcome.MaxListed && report["notRestoredCount"]!.GetValue<int>() == 30
      && report["notRestored"]![0]!["before"]!.GetValue<string>() == "1", "a long list is cut and counted");
    KeptValueReader.Readings.Clear();
  }

  /// <summary>Seen live: a corridor target set in a preview stayed in the open drawing and went into the next save.</summary>
  private static async Task KeptValuesAfterRollbackAsync()
  {
    var clean = Kept(KeptTargets());
    var changed = Kept(KeptTargets("7101"));
    foreach (var (preview, now) in new[] { (true, clean), (true, changed), (false, clean), (false, changed) })
    {
      ResetEnvironment();
      ClearSafetyFiles();
      // The write marks the drawing as modified; the mark goes only when nothing was left.
      SetKeptReadings(clean, changed, now);
      var request = JsonNode.Parse(CreateGuardedWriteRequest("kept", TargetScript))!;
      request["params"]!["preview"] = preview;
      if (!preview) RoslynExecutor.Handler = (_, _) => throw new InvalidOperationException("the script failed after SetTargets");
      var answer = JsonNode.Parse(await SendAsync(request.ToJsonString()))!;
      Assert((answer["error"] == null) == preview, $"only the failed script is an error, got {answer.ToJsonString()}");
      var receipt = answer["receipt"] ?? answer["error"]!["data"]!["receipt"]!;
      var left = ReferenceEquals(now, changed);
      Assert((receipt["valuesSetBack"] != null) == !left && (receipt["notRestored"] != null) == left
        && receipt["changes"]!["rolledBack"]!.GetValue<bool>() == !left, $"a rollback says what stayed, got {receipt.ToJsonString()}");
      Assert(KeptValueReader.Calls.SequenceEqual(["read CorridorRegions, transactions 1", "set back CorridorRegions, transactions 0, locks 1"]),
        $"set back after the transaction is gone and under the lock, got {string.Join("; ", KeptValueReader.Calls)}");
    }

    // No other call pays for the reading, nor does a committed write set anything back.
    ResetEnvironment();
    SetKeptReadings(clean);
    AssertResult(await SendAsync(CreateGuardedWriteRequest("kept-write", TargetScript)), "ok");
    Assert(KeptValueReader.Calls.Count == 1, "a committed write only reads");
    KeptValueReader.Calls.Clear();
    AssertResult(await SendAsync(CreateGuardedWriteRequest("kept-plain", "body")), "ok");
    AssertResult(await SendAsync(CreateRequest("kept-query", readOnly: true, code: TargetScript)), "ok");
    Assert(KeptValueReader.Calls.Count == 0, "nothing was read");
    Assert(KeptValues.KindsIn("line.LockToStation = true; p.CurveGroupIndex = \"1\";") == (KeptKinds.SampleLines | KeptKinds.AlignmentEntities)
      && KeptValues.KindsIn("s.MODAlongCurves = 1;") == KeptKinds.CorridorRegions
      && KeptValues.KindsIn("((Corridor)x).Rebuild();") == KeptKinds.CorridorRegions && KeptValues.KindsIn("surface.Rebuild();") == KeptKinds.None,
      "the script's text says what may be changed");
  }

  private static async Task UndoSaveFailureAsync()
  {
    var drawing = StartUndoTest();
    var id = (await WriteStepAsync(() => drawing.Step(add: 1)))["writeId"]!.GetValue<string>();
    CurrentDatabase.SaveAsException = new InvalidOperationException("disk full");
    var answer = await UndoAsync(id, parameters => parameters["saveDrawing"] = true);
    Assert(answer["error"]!["code"]!.GetValue<string>() == "CIVIL3D.SAVE_FAILED"
      && answer["receipt"]!["committed"]!.GetValue<bool>() && answer["receipt"]!["saved"]!.GetValue<bool>() == false
      && answer["receipt"]!["undo"]!["complete"]!.GetValue<bool>(),
      $"the undo is reported although the save failed, got {answer.ToJsonString()}");
  }

  private static async Task UndoRefusedAfterOtherWorkAsync()
  {
    var cases = new (string Reason, Action Work)[]
    {
      ("the command LINE ran", () => { CurrentDocument.StartCommand("LINE"); CurrentDocument.EndCommand("LINE"); }),
      ("the command LINE ran", () => { CurrentDocument.StartCommand("LINE"); CurrentDocument.FailCommand("LINE"); }),
      ("the command LINE is running", () => CurrentDocument.StartCommand("LINE")),
      ("the command U ran", () => { CurrentDocument.StartCommand("U"); CurrentDocument.EndCommand("U"); }),
      ("edited in the drawing from a palette", () => CurrentDocument.StartModelessOperation("Properties")),
      ("AcDbLine 3 was changed", () => CurrentDatabase.RaiseModified(Entity(3))),
      ("AcDbLine 3 was changed", () => CurrentDatabase.RaiseErased(Entity(3))),
      ("Undo is switched off", () => Application.UndoCtl = 0),
      ("an Undo group is open", () => Application.UndoCtl = 1 | 8),
    };
    foreach (var (reason, work) in cases)
    {
      var drawing = StartUndoTest();
      var id = (await WriteStepAsync(() => drawing.Step(add: 2)))["writeId"]!.GetValue<string>();
      work();
      AssertRefused(await UndoAsync(id), reason);
      Assert(drawing.UndoCount == 0 && drawing.Present.Count == 7, "a refusal sends no Undo");
      if (reason.Contains(" ran") || reason.Contains("changed") || reason.Contains("palette"))
      {
        var last = await LastWriteAsync();
        Assert(last!["undoable"]!.GetValue<bool>() == false && last["reason"]!.GetValue<string>().Contains(reason),
          "health says why the write cannot be undone any more");
        await WaitUntilAsync(() => CurrentDatabase.ObjectHandlerCount == 0 && CurrentDocument.CommandHandlerCount == 0);
        // The next write starts a new list.
        var next = (await WriteStepAsync(() => drawing.Step(add: 1)))["writeId"]!.GetValue<string>();
        Assert((await UndoAsync(next))["result"]!["undone"]!.GetValue<bool>(), "a later write can be undone again");
        AssertRefused(await UndoAsync(id), "no write");
      }
    }

    // Esc before anything was drawn, and what Civil 3D updates right after a write, are no foreign work.
    var quiet = StartUndoTest();
    var kept = (await WriteStepAsync(() => quiet.Step(add: 1)))["writeId"]!.GetValue<string>();
    quiet.EmptyStep();
    CurrentDocument.StartCommand("LINE");
    CurrentDocument.CancelCommand("LINE");
    UndoWatch.FollowUp = TimeSpan.FromSeconds(30);
    UndoWatch.ExpectFollowUp();
    CurrentDatabase.RaiseModified(Entity(3));
    Assert((await UndoAsync(kept))["result"]!["undone"]!.GetValue<bool>(), "a cancelled command and a follow-up do not count");
  }

  /// <summary>Civil 3D can end when a change of a surface is undone, so that write stays, and so does all work below it.</summary>
  private static async Task UndoSurfaceChangeAsync()
  {
    var drawing = StartUndoTest();
    var below = (await WriteStepAsync(() => drawing.Step(add: 1)))["writeId"]!.GetValue<string>();
    var receipt = await WriteStepAsync(() => drawing.Step(modify: [4]) with { ChangedSurface = "Terrain" });
    var surface = receipt["writeId"]!.GetValue<string>();
    Assert(receipt["undoWarning"]!.GetValue<string>().StartsWith("Do not undo this write: it changed the surface \"Terrain\"", StringComparison.Ordinal),
      $"the receipt warns, got {receipt.ToJsonString()}");
    async Task RefusedForGoodAsync()
    {
      AssertRefused(await UndoAsync(surface), "it changed the surface \"Terrain\"");
      AssertRefused(await UndoAsync(below), $"a later write ({surface}) would have to be undone first, but it changed the surface");
      var last = await LastWriteAsync();
      Assert(last!["writeId"]!.GetValue<string>() == surface && !last["undoable"]!.GetValue<bool>()
        && last["reason"]!.GetValue<string>().Contains("Do not press Undo"), "health says so too");
    }
    await RefusedForGoodAsync();
    Assert(drawing.UndoCount == 0, "nothing was sent");

    // A write above it can go, and nothing below it is opened by that.
    var above = await WriteStepAsync(() => drawing.Step(add: 1));
    Assert(above["undoWarning"] == null, "a normal write has no warning");
    AssertRefused(await UndoAsync(surface), "it changed the surface \"Terrain\"");
    AssertRefused(await UndoAsync(below), "would have to be undone first");
    Assert((await UndoAsync(above["writeId"]!.GetValue<string>()))["result"]!["undone"]!.GetValue<bool>(), "the write above it can be undone");
    await RefusedForGoodAsync();
    Assert(drawing.UndoCount == 1, "one Undo was sent, for the write above");

    // Other work ends the list, but the change is still on Civil 3D's own: no refusal may send the user to Undo.
    const string caution = "Do not press Undo in Civil 3D for it either";
    CurrentDocument.StartCommand("LINE");
    AssertRefused(await UndoAsync(surface), "it changed the surface \"Terrain\"");
    CurrentDocument.EndCommand("LINE");
    AssertRefused(await UndoAsync(surface), "it changed the surface \"Terrain\"");
    AssertRefused(await UndoAsync(below), caution);
    Assert((await LastWriteAsync())!["reason"]!.GetValue<string>().Contains("Do not press Undo"), "health still says so");
    var next = (await WriteStepAsync(() => drawing.Step(add: 1)))["writeId"]!.GetValue<string>();
    AssertRefused(await UndoAsync(surface), "it changed the surface \"Terrain\"");
    CurrentDocument.StartCommand("LINE");
    CurrentDocument.EndCommand("LINE");
    AssertRefused(await UndoAsync(next), caution);
    Assert(drawing.UndoCount == 1, "nothing more was sent");

    // Steps that nobody announced: the search for the write stops early, before it could reach the surface.
    drawing = StartUndoTest();
    await WriteStepAsync(() => drawing.Step(modify: [4]) with { ChangedSurface = "Terrain" });
    next = (await WriteStepAsync(() => drawing.Step(add: 1)))["writeId"]!.GetValue<string>();
    for (var i = 0; i < 2; i++) drawing.EmptyStep();
    var answer = await UndoAsync(next);
    Assert(answer["error"]!["code"]!.GetValue<string>() == "CIVIL3D.UNDO_FAILED" && drawing.UndoCount == 1 && drawing.Present.Count == 6
      && answer["error"]!["message"]!.GetValue<string>().Contains(caution), $"one step only, got {answer.ToJsonString()}");
  }

  private static async Task UndoNotFoundAsync()
  {
    // A step nobody announced lies above the write: it is put back at once.
    var drawing = StartUndoTest();
    var id = (await WriteStepAsync(() => drawing.Step(add: 2)))["writeId"]!.GetValue<string>();
    drawing.Step(add: 1);
    var answer = await UndoAsync(id);
    Assert(answer["error"]!["code"]!.GetValue<string>() == "CIVIL3D.UNDO_FAILED"
      && answer["error"]!["message"]!.GetValue<string>().Contains("put back with REDO")
      && answer["receipt"]!["committed"]!.GetValue<bool>() == false, $"a foreign step is reported, got {answer.ToJsonString()}");
    Assert(drawing.Present.Count == 8 && drawing.UndoCount == 1 && drawing.RedoCount == 1, "the drawing is as before");
    AssertRefused(await UndoAsync(id), "did not find it");

    // Only empty steps above it, more than anybody knows of: stop instead of digging on.
    drawing = StartUndoTest();
    id = (await WriteStepAsync(() => drawing.Step(add: 2)))["writeId"]!.GetValue<string>();
    for (var i = 0; i < 10; i++) drawing.EmptyStep();
    answer = await UndoAsync(id);
    Assert(answer["error"]!["code"]!.GetValue<string>() == "CIVIL3D.UNDO_FAILED" && drawing.UndoCount == 4
      && drawing.Present.Count == 7, $"the search has an end, got {answer.ToJsonString()}");

    // Its objects are gone already.
    drawing = StartUndoTest();
    id = (await WriteStepAsync(() => drawing.Step(add: 1)))["writeId"]!.GetValue<string>();
    drawing.Present.Remove(100);
    AssertRefused(await UndoAsync(id), "no longer as it left it");
    Assert(drawing.UndoCount == 0, "nothing was sent");
  }

  /// <summary>
  /// Another add-in changes something just after the write, while Civil 3D's
  /// own updates are expected too: its step must never be taken for the write.
  /// </summary>
  private static async Task UndoSharedObjectAsync()
  {
    async Task<(SimulatedDrawing Drawing, string Id)> WriteThenForeignStepAsync(Func<SimulatedDrawing, WriteFootprint> write, params long[] foreign)
    {
      var drawing = StartUndoTest();
      var id = (await WriteStepAsync(() => write(drawing)))["writeId"]!.GetValue<string>();
      UndoWatch.FollowUp = TimeSpan.FromSeconds(30);
      UndoWatch.ExpectFollowUp();
      drawing.Step(modify: foreign);
      foreach (var handle in foreign) CurrentDatabase.RaiseModified(Entity(handle));
      return (drawing, id);
    }

    // Nothing but shared objects: nobody can tell, so nothing is sent.
    var (shared, id) = await WriteThenForeignStepAsync(drawing => drawing.Step(modify: [4]), 4);
    var last = await LastWriteAsync();
    Assert(last!["undoable"]!.GetValue<bool>() == false && last["reason"]!.GetValue<string>().Contains("changed again after it"),
      $"health says that the write cannot be told apart, got {last.ToJsonString()}");
    AssertRefused(await UndoAsync(id), "changed again after it");
    Assert(shared.UndoCount == 0, "a refusal sends no Undo");

    // The write changed more, or added something: the step on the shared object is put back.
    foreach (var write in new Func<SimulatedDrawing, WriteFootprint>[]
      { drawing => drawing.Step(modify: [4, 5]), drawing => drawing.Step(add: 1, modify: [4]), drawing => drawing.Step(erase: [2], modify: [4, 5]) })
    {
      (shared, id) = await WriteThenForeignStepAsync(write, 4);
      var present = shared.Present.ToArray();
      var answer = await UndoAsync(id);
      Assert(answer["error"]?["code"]?.GetValue<string>() == "CIVIL3D.UNDO_FAILED" && shared.UndoCount == 1 && shared.RedoCount == 1
        && shared.Present.SetEquals(present), $"the foreign step is put back, got {answer.ToJsonString()}");
    }

    // What the write added is gone again, and what it changed is shared: refused before anything is sent.
    (shared, id) = await WriteThenForeignStepAsync(drawing => drawing.Step(add: 1, modify: [4]), 4);
    shared.Present.Remove(100);
    AssertRefused(await UndoAsync(id), "nobody can tell which Undo step is the write");
    Assert(shared.UndoCount == 0, "nothing was sent");

    // Civil 3D's own update of an object of the write makes no step; the other object still proves the write.
    var updated = StartUndoTest();
    id = (await WriteStepAsync(() => updated.Step(modify: [4, 5])))["writeId"]!.GetValue<string>();
    UndoWatch.FollowUp = TimeSpan.FromSeconds(30);
    UndoWatch.ExpectFollowUp();
    CurrentDatabase.RaiseModified(Entity(4));
    var undone = await UndoAsync(id);
    Assert(undone["result"]?["undone"]?.GetValue<bool>() == true && undone["receipt"]!["undo"]!["reverted"]!.GetValue<int>() == 2,
      $"an update of one object does not stand in the way, got {undone.ToJsonString()}");
  }

  /// <summary>
  /// A renamed block changes nothing but its block record, which also reports
  /// a change whenever something is drawn. No Undo may run over such a step as
  /// if it were empty.
  /// </summary>
  private static async Task UndoContainerStepsAsync()
  {
    const string block = "AcDbBlockTableRecord";
    var renamed = WriteFootprint.Of(100, 100, 0, [(7, block, false), (8, "AcDbViewportTableRecord", false)], false, 10);
    Assert(renamed.Modified.SequenceEqual([7L]) && !renamed.ChangedNothing, "a write that only renames a block has a trace");
    var drawn = WriteFootprint.Of(100, 101, 1, [(7, block, false), (4, "AcDbLine", false)], false, 10);
    Assert(drawn.Modified.SequenceEqual([4L]), "beside other changes a block record says nothing");
    var purged = WriteFootprint.Of(100, 100, 0, [(7, block, true), (9, "AcDbBlockTable", false)], false, 10);
    Assert(purged.Erased.SequenceEqual([7L]) && purged.Modified.Count == 0, "an erased block definition is an erased object");
    Assert(WriteFootprint.Of(100, 100, 0, [(8, "AcDbViewportTable", false)], false, 10).ChangedNothing, "a view is no content");
    Assert(WriteFootprint.Of(100, 100, 0, [(4, "AcDbLine", false), (5, "AcDbLine", false)], false, 1) is { Truncated: true, Modified.Count: 1 },
      "a long list is cut and says so");

    // The write before the rename has to wait for it.
    var drawing = StartUndoTest();
    drawing.ClassNames[5] = block;
    var line = (await WriteStepAsync(() => drawing.Step(add: 1)))["writeId"]!.GetValue<string>();
    var rename = (await WriteStepAsync(() => drawing.Step(modify: [5])))["writeId"]!.GetValue<string>();
    AssertRefused(await UndoAsync(line), "Undo that one first");
    Assert(drawing.UndoCount == 0, "nothing was sent");
    Assert((await UndoAsync(rename))["receipt"]!["undo"]!["reverted"]!.GetValue<int>() == 1, "the rename itself can be undone");
    Assert((await UndoAsync(line))["result"]!["undone"]!.GetValue<bool>(), "and then the write before it");

    // A step of somebody else that nothing announced: found when it is taken back, and put back.
    drawing = StartUndoTest();
    drawing.ClassNames[5] = block;
    line = (await WriteStepAsync(() => drawing.Step(add: 1)))["writeId"]!.GetValue<string>();
    drawing.Step(modify: [5]);
    CurrentDatabase.RaiseModified(Entity(5, block));
    var answer = await UndoAsync(line);
    Assert(answer["error"]?["code"]?.GetValue<string>() == "CIVIL3D.UNDO_FAILED" && drawing.UndoCount == 1 && drawing.RedoCount == 1
      && answer["error"]!["message"]!.GetValue<string>().Contains("it changed AcDbBlockTableRecord 5. It was put back with REDO")
      && drawing.Present.Contains(100), $"a foreign rename is put back, got {answer.ToJsonString()}");

    // Something drawn into the renamed block later leaves no proof of the rename.
    drawing = StartUndoTest();
    drawing.ClassNames[5] = block;
    rename = (await WriteStepAsync(() => drawing.Step(modify: [5])))["writeId"]!.GetValue<string>();
    CurrentDatabase.RaiseModified(Entity(5, block));
    AssertRefused(await UndoAsync(rename), "changed again after it");
  }

  /// <summary>A step that holds only a setting of the drawing is no empty one either.</summary>
  private static async Task UndoSettingStepAsync()
  {
    var drawing = StartUndoTest();
    var line = (await WriteStepAsync(() => drawing.Step(add: 1)))["writeId"]!.GetValue<string>();
    await WriteStepAsync(() => drawing.SettingStep("Road"), "Current layer");
    drawing.EmptyStep();
    var answer = await UndoAsync(line);
    Assert(answer["error"]?["code"]?.GetValue<string>() == "CIVIL3D.UNDO_FAILED"
      && answer["error"]!["message"]!.GetValue<string>().Contains("it changed the setting CLAYER. It was put back with REDO")
      && drawing.UndoCount == 2 && drawing.RedoCount == 1 && drawing.Setting == "Road" && drawing.Present.Contains(100),
      $"a later change of a setting is not lost, got {answer.ToJsonString()}");
  }

  /// <summary>An Undo refused at its very start must leave the watch on: later work of others still closes the list.</summary>
  private static async Task UndoRefusedAtStartAsync()
  {
    var drawing = StartUndoTest();
    var id = (await WriteStepAsync(() => drawing.Step(add: 1)))["writeId"]!.GetValue<string>();
    drawing.Present.Remove(100);
    AssertRefused(await UndoAsync(id), "no longer as it left it");
    var next = (await WriteStepAsync(() => drawing.Step(add: 1)))["writeId"]!.GetValue<string>();
    CurrentDocument.StartCommand("LINE");
    CurrentDocument.EndCommand("LINE");
    AssertRefused(await UndoAsync(next), "the command LINE ran");
    Assert(drawing.UndoCount == 0, "no refusal sends an Undo");
  }

  private static async Task UndoUncertainAsync()
  {
    foreach (var how in new[] { "cancelled", "redo", "closed", "silent" })
    {
      var drawing = StartUndoTest();
      var id = (await WriteStepAsync(() => drawing.Step(add: 2)))["writeId"]!.GetValue<string>();
      if (how == "cancelled") drawing.CancelUndo = true;
      if (how == "redo")
      {
        drawing.RedoFindsNothing = true;
        drawing.Step(add: 1);
      }
      if (how == "closed")
      {
        _modalHost!.HostCommands["U"] = document => { Application.DocumentManager.Destroy(document); return true; };
      }
      if (how == "silent")
      {
        WriteUndo.Wait = TimeSpan.FromMilliseconds(50);
        _modalHost!.HostCommands["U"] = _ => { Thread.Sleep(200); return true; };
      }
      try
      {
        var answer = await UndoAsync(id);
        Assert(answer["error"]!["code"]!.GetValue<string>() == "CIVIL3D.COMMIT_UNCERTAIN"
          && answer["error"]!["message"]!.GetValue<string>().StartsWith("It is not known whether the undo took place")
          && answer["receipt"]!.AsObject().ContainsKey("committed") && answer["receipt"]!["committed"] == null,
          $"{how}: nobody can say how it ended, got {answer.ToJsonString()}");
        AssertRefused(await UndoAsync(id), how == "closed" ? "no write" : "did not find it");
      }
      finally { WriteUndo.Wait = TimeSpan.FromSeconds(300); }
    }
  }

  private static async Task UndoInputsAsync()
  {
    var drawing = StartUndoTest();
    var id = (await WriteStepAsync(() => drawing.Step(add: 1)))["writeId"]!.GetValue<string>();
    AssertError(await SendAsync(UndoRequest(id, parameters => parameters.Remove("expectedDrawing"))), "CIVIL3D.DRAWING_GUARD_REQUIRED");
    AssertError(await SendAsync(UndoRequest(id, parameters => parameters["expectedDrawing"] = Guard(ActualPath, Guid.NewGuid()))),
      "CIVIL3D.DRAWING_MISMATCH");
    AssertError(await SendAsync(UndoRequest(id, parameters => parameters["preview"] = true)), "CIVIL3D.INVALID_INPUT");
    Application.DbMod = 1;
    AssertError(await SendAsync(UndoRequest(id, parameters => parameters["requireClean"] = true)), "CIVIL3D.DRAWING_NOT_CLEAN");
    foreach (var (mark, tab) in new[] { (17, 1), (16, 0) })
    {
      (Application.DbMod, Application.TileMode) = (mark, tab);
      AssertError(await SendAsync(UndoRequest(id, parameters => parameters["requireClean"] = true)), "CIVIL3D.DRAWING_NOT_CLEAN");
    }
    Application.TileMode = 1;
    CurrentDocument.IsReadOnly = true;
    AssertError(await SendAsync(UndoRequest(id, parameters => parameters["saveDrawing"] = true)), "CIVIL3D.DRAWING_READ_ONLY");
    CurrentDocument.IsReadOnly = false;
    Assert(drawing.UndoCount == 0, "no refusal sends an Undo");
    Assert((await LastWriteAsync())!["undoable"]!.GetValue<bool>(), "a refused input leaves the write undoable");
    Application.DbMod = 16;
    Assert(JsonNode.Parse(await SendAsync(UndoRequest(id, parameters => parameters["requireClean"] = true)))!["error"] == null
      && drawing.UndoCount == 1, "a zoom since the write is no unsaved content for an undo either");
    id = (await WriteStepAsync(() => drawing.Step(add: 1)))["writeId"]!.GetValue<string>();

    // Without the drawing's notifications nobody can tell whose the last step is.
    Environment.SetEnvironmentVariable(DrawingChangeTracker.EventsEnvironmentVariable, "0");
    try { AssertRefused(await UndoAsync(id), DrawingChangeTracker.EventsEnvironmentVariable); }
    finally { Environment.SetEnvironmentVariable(DrawingChangeTracker.EventsEnvironmentVariable, null); }
    CivilExecution.UseNativeBackendOverrideForTests = true;
    AssertRefused(await UndoAsync(id), "legacy execution route");
    CivilExecution.UseNativeBackendOverrideForTests = false;

    // A committed write whose traces could not be read closes the list for the ones before it.
    await WriteStepAsync(() => null);
    AssertRefused(await UndoAsync(id), "could not be recorded");
  }
}
