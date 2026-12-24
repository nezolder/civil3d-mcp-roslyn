using System.Text.Json.Nodes;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.Civil.ApplicationServices;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

namespace Civil3DMcpPlugin;

/// <summary>What an Undo of an earlier write did, for the receipt.</summary>
internal sealed class UndoReport
{
  internal required string WriteId { get; init; }
  internal string? Description { get; init; }
  /// <summary>Objects the write had added that are gone again.</summary>
  internal int Removed { get; init; }
  /// <summary>Objects the write had erased that are back.</summary>
  internal int Restored { get; init; }
  /// <summary>Objects the write had modified that the Undo changed back.</summary>
  internal int Reverted { get; init; }
  internal int LeftAdded { get; init; }
  internal int LeftErased { get; init; }
  internal IReadOnlyDictionary<string, int>? LeftByType { get; init; }
  internal int Steps { get; init; }
  /// <summary>Values that are still as the write set them, with what they were.</summary>
  internal IReadOnlyList<(KeptValue Before, KeptValue Now)> NotRestored { get; init; } = Array.Empty<(KeptValue, KeptValue)>();
  /// <summary>The write may have changed such a value, and not all could be read to compare them.</summary>
  internal bool ValuesUnread { get; init; }

  internal bool Complete => LeftAdded == 0 && LeftErased == 0 && NotRestored.Count == 0 && !ValuesUnread;

  internal JsonObject ToJson()
  {
    var json = new JsonObject
    {
      ["writeId"] = WriteId,
      ["complete"] = Complete,
      ["removed"] = Removed,
      ["restored"] = Restored,
      ["reverted"] = Reverted,
      ["steps"] = Steps,
    };
    if (LeftErased > 0) json["stillErased"] = LeftErased;
    if (LeftAdded > 0)
    {
      json["stillPresent"] = LeftAdded;
      var types = new JsonObject();
      foreach (var pair in (LeftByType ?? new Dictionary<string, int>()).OrderByDescending(pair => pair.Value).Take(10))
      {
        types[pair.Key] = pair.Value;
      }
      json["stillPresentTypes"] = types;
    }
    if (NotRestored.Count > 0)
    {
      json["notRestored"] = KeptValues.ToJson(NotRestored);
      if (NotRestored.Count > KeptValues.MaxListed) json["notRestoredCount"] = NotRestored.Count;
    }
    if (ValuesUnread) json["valuesUnread"] = true;
    return json;
  }
}

/// <summary>
/// The private method undoWrite: takes back the plugin's own last write in
/// the active drawing with Civil 3D's own Undo, and saves the drawing after
/// it when asked. <see cref="UndoLedger"/> decides whether that write is
/// still the last thing that happened, <see cref="UndoRun"/> does the steps
/// and checks them. Nothing here compiles or runs caller code.
/// </summary>
internal static class WriteUndo
{
  /// <summary>
  /// An Undo has no progress to look at, so the wait has an end. The outcome
  /// is then unknown, and it is reported that way.
  /// </summary>
  internal static TimeSpan Wait { get; set; } = TimeSpan.FromSeconds(300);

  internal static async Task<object?> RunAsync(
    JsonObject? parameters, OperationProgress? progress, ExecutionRecord record, CancellationToken cancellationToken)
  {
    var writeId = PluginRuntime.GetRequiredString(parameters, "writeId").Trim();
    var saveDrawing = PluginRuntime.GetOptionalBool(parameters, "saveDrawing") ?? false;
    var expectedDrawing = DrawingGuard.Parse(parameters, required: true);
    CommandDispatcher.ReadWriteSafetyOptions(parameters, readOnly: false, saveDrawing, record);
    record.UndoOf = ExecutionRecord.ToSingleLine(writeId, 64);
    if (record.Preview)
    {
      throw new JsonRpcDispatchException("CIVIL3D.INVALID_INPUT", "An undo cannot be previewed.");
    }
    if (CivilExecution.UseNativeBackend) throw UndoLedger.Refuse("the legacy execution route keeps no list of its writes.");
    if (!UndoWatch.Enabled)
    {
      throw UndoLedger.Refuse(
        $"{DrawingChangeTracker.EventsEnvironmentVariable}=0 is set in Civil 3D, so nobody can tell what happened after it.");
    }

    progress?.ConfigureExecution(write: true, saveDrawing);
    progress?.SetStage(OperationStage.WaitingForCommandContext);
    UndoRun? run = null;
    UndoableWrite? write = null;
    Document? document = null;
    string? namedPath = null;
    Exception? refusal = null;
    try
    {
      // The read command leaves no Undo step of its own, and the Undo that is
      // sent from inside it runs as soon as it has ended.
      await ModalCommandAdmission.ExecuteAsync(() =>
      {
        try
        {
          progress?.SetStage(OperationStage.ResolvingDrawing);
          document = App.DocumentManager.MdiActiveDocument
            ?? throw new JsonRpcDispatchException("CIVIL3D.NO_DRAWING", "No active drawing is open in Civil 3D.");
          var database = document.Database;
          record.RecordDrawing(database.Filename, database.FingerprintGuid.ToString());
          run = DrawingGuard.ValidateThenRun(expectedDrawing, database.Filename, database.FingerprintGuid, () =>
          {
            if (saveDrawing) CivilExecution.RequireSavable(document);
            write = (UndoWatch.LedgerOf(document) ?? new UndoLedger()).Find(writeId);
            RequireUndoList();
            namedPath = CivilExecution.ApplyWriteSafety(record, document, database.Filename);
            progress?.SetStage(OperationStage.UndoingWrite);
            return UndoWatch.Start(document, write);
          });
        }
        catch (Exception ex)
        {
          refusal = ex;
          record.DbmodAfter = CivilExecution.TryReadDbmod();
          record.RecordFile(namedPath);
        }
      }, cancellationToken, () => false, readOnly: true).ConfigureAwait(false);
    }
    catch (Exception) when (run != null)
    {
      // The command that sent the Undo ended badly, but the Undo is on its
      // way: only its own end tells what happened.
    }
    if (refusal != null) throw refusal;
    if (run == null || write == null || document == null)
    {
      throw new JsonRpcDispatchException("CIVIL3D.COMMAND_FAILED", "The undo did not start. Nothing was changed.");
    }

    // From here on a caller that gives up changes nothing: the step in
    // Civil 3D is finished and reported first.
    if (await Task.WhenAny(run.Completion, Task.Delay(Wait)).ConfigureAwait(false) != run.Completion) run.GiveUp();
    var outcome = await run.Completion.ConfigureAwait(false);
    switch (outcome)
    {
      case UndoOutcome.Undone:
        record.Committed = true;
        progress?.RecordCommit(true);
        break;
      case UndoOutcome.Uncertain:
        // Reported and journaled like a commit that broke off.
        record.CommitUncertain = true;
        progress?.RecordCommit(false);
        throw new JsonRpcDispatchException("CIVIL3D.COMMIT_UNCERTAIN",
          "Civil 3D did not report how its Undo ended. Compare the drawing with the write that was to be undone.");
      default:
        await ReadStateAfterAsync(record, namedPath).ConfigureAwait(false);
        throw new JsonRpcDispatchException("CIVIL3D.UNDO_FAILED", outcome == UndoOutcome.PutBack
          ? $"Civil 3D's last Undo step was not this write: it changed {run.ForeignStep}. It was put back with REDO. The write is still in the drawing. " +
            "Read the state back; ask the user to undo it by hand if it has to go."
          : $"Civil 3D's Undo took back {run.Steps.ToString(System.Globalization.CultureInfo.InvariantCulture)} step(s) and no object changed. " +
            "Read the state back before anything else.");
    }

    var keptNow = write.KeptBefore is { } keptBefore ? await ReadKeptAsync(document, keptBefore.Kinds).ConfigureAwait(false) : null;
    record.Undo = new UndoReport
    {
      WriteId = write.WriteId,
      Description = write.Description,
      Removed = Math.Max(0, write.Footprint.Added - run.Left.AddedPresent),
      Restored = Math.Max(0, write.Footprint.Erased.Count - run.Left.ErasedMissing),
      Reverted = run.Reverted,
      LeftAdded = run.Left.AddedPresent,
      LeftErased = run.Left.ErasedMissing,
      LeftByType = run.Left.AddedByType,
      Steps = run.Steps,
      NotRestored = keptNow == null
        ? Array.Empty<(KeptValue, KeptValue)>()
        : KeptValues.Differences(write.KeptBefore!, keptNow),
      ValuesUnread = write.KeptBefore is { } read && !(read.Complete && keptNow is { Complete: true }),
    };
    if (saveDrawing) await SaveAsync(document, progress, record).ConfigureAwait(false);
    else await ReadStateAfterAsync(record, namedPath).ConfigureAwait(false);
    progress?.SetStage(OperationStage.ReturningResult);
    return new { undone = record.Undo.Complete, writeId = write.WriteId, description = write.Description };
  }

  /// <summary>Undo can be switched off, limited to one step, or inside a group somebody opened by hand.</summary>
  private static void RequireUndoList()
  {
    var control = Convert.ToInt32(App.GetSystemVariable("UNDOCTL"), System.Globalization.CultureInfo.InvariantCulture);
    if ((control & 1) == 0) throw UndoLedger.Refuse("Undo is switched off in Civil 3D.");
    if ((control & 8) != 0) throw UndoLedger.Refuse("an Undo group is open in Civil 3D.");
  }

  /// <summary>The values that Undo leaves alone, as they are now; null when they could not be read.</summary>
  private static async Task<KeptValues?> ReadKeptAsync(Document document, KeptKinds kinds)
  {
    KeptValues? values = null;
    try
    {
      await CivilExecution.RunOnMainThreadAsync(() =>
      {
        if (ReferenceEquals(App.DocumentManager.MdiActiveDocument, document) && CivilApplication.ActiveDocument is { } civilDocument)
        {
          values = KeptValueReader.Read(document.Database, civilDocument, kinds);
        }
      }).ConfigureAwait(false);
    }
    catch (Exception)
    {
      // The Undo is over; the receipt says that they were not compared.
    }
    return values;
  }

  private static async Task ReadStateAfterAsync(ExecutionRecord record, string? namedPath)
  {
    try
    {
      await CivilExecution.RunOnMainThreadAsync(() =>
      {
        record.DbmodAfter = CivilExecution.TryReadDbmod();
        record.RecordFile(namedPath);
        ActiveDrawingTracker.Refresh();
        UndoWatch.Publish();
      }).ConfigureAwait(false);
    }
    catch (Exception)
    {
      // The Undo is over; only the state fields of the receipt are missing.
    }
  }

  private static async Task SaveAsync(Document document, OperationProgress? progress, ExecutionRecord record)
  {
    CivilExecution.SavedDrawing? saved = null;
    Exception? failure = null;
    progress?.SetStage(OperationStage.SavingDrawing);
    progress?.RecordSave(null);
    try
    {
      await CivilExecution.RunOnMainThreadAsync(() =>
      {
        try
        {
          var database = document.Database;
          if (!ReferenceEquals(App.DocumentManager.MdiActiveDocument, document))
          {
            throw new InvalidOperationException("another drawing is active now.");
          }
          CivilExecution.SaveDatabase(database);
          saved = new CivilExecution.SavedDrawing(document, database.Filename, database.FingerprintGuid.ToString());
          record.Saved = true;
          record.DbmodAfter = CivilExecution.TryReadDbmod();
          record.RecordFile(database.Filename);
        }
        catch (Exception ex)
        {
          failure = ex;
        }
        ActiveDrawingTracker.Refresh();
        UndoWatch.Publish();
      }).ConfigureAwait(false);
    }
    catch (Exception ex)
    {
      failure ??= ex;
    }
    if (saved == null)
    {
      progress?.RecordSave(false);
      throw new JsonRpcDispatchException("CIVIL3D.SAVE_FAILED",
        $"The write was undone in the open drawing, but saving the drawing failed: {failure?.Message}",
        operationCommitted: true);
    }
    progress?.RecordSave(true);
    progress?.SetStage(OperationStage.SettlingSave);
    record.SaveSettle = await CivilExecution.SettleSaveAsync(saved, record).ConfigureAwait(false);
  }
}
