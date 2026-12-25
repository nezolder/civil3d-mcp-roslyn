using System.Text.Json.Nodes;
using Autodesk.AutoCAD.ApplicationServices;

namespace Civil3DMcpPlugin;

internal static partial class PluginCoreTests
{
  private static string WriteStatusRequest(string key, string? instanceId = null)
  {
    var request = JsonNode.Parse(CreateHealthRequest("write-status"))!;
    request["params"] = new JsonObject
    {
      ["instanceId"] = instanceId ?? PluginRuntime.InstanceId, ["idempotencyKey"] = key,
    };
    return request.ToJsonString();
  }

  private static async Task<JsonObject> WriteStatusAsync(string key)
  {
    var response = await SendAsync(WriteStatusRequest(key)).WaitAsync(TimeSpan.FromSeconds(2));
    Assert(!response.Contains(key, StringComparison.Ordinal), "the status must not repeat the idempotency key");
    return JsonNode.Parse(response)!["result"]!["writeStatus"]!.AsObject();
  }

  private static async Task CollectionHoldAsync()
  {
    static bool Held() => System.Runtime.GCSettings.LatencyMode == System.Runtime.GCLatencyMode.NoGCRegion;
    static void Release() { if (Held()) GC.EndNoGCRegion(); }
    static List<string> Opens() => CurrentDatabase.TransactionManager.Opens;
    static void Corridors(params Autodesk.Civil.DatabaseServices.Corridor?[] corridors)
    {
      var collection = Autodesk.Civil.ApplicationServices.CivilApplication.ActiveDocument!.CorridorCollection;
      foreach (var corridor in corridors)
      {
        var id = new Autodesk.AutoCAD.DatabaseServices.ObjectId(new(0x500 + collection.Count));
        collection.Add(id);
        if (corridor != null) CurrentDatabase.TransactionManager.Objects[id] = corridor;
      }
    }
    var automatic = new Autodesk.Civil.DatabaseServices.Corridor { RebuildAutomatic = true };
    var manual = new Autodesk.Civil.DatabaseServices.Corridor();
    var referenced = new Autodesk.Civil.DatabaseServices.Corridor { RebuildAutomatic = true, IsReferenceObject = true };

    CollectionHold.BytesOverrideForTests = 16 * 1024 * 1024;
    CollectionHold.AvailableOverrideForTests = 8L * 1024 * 1024 * 1024;
    try
    {
      // How the call goes on after the script makes no difference: the script may have changed something.
      foreach (var kind in new[] { "write", "preview", "failed" })
      {
        ResetEnvironment();
        ClearSafetyFiles();
        Corridors(automatic, manual);
        RoslynExecutor.Handler = (_, _) =>
        {
          Assert(Opens().Count == 0, "the corridors are looked at after the script");
          Release();
          return kind == "failed" ? throw new InvalidOperationException("the script failed") : Task.FromResult<object?>("ok");
        };
        var request = JsonNode.Parse(CreateGuardedWriteRequest("hold", "body"))!;
        request["params"]!["preview"] = kind == "preview";
        var answer = JsonNode.Parse(await SendAsync(request.ToJsonString()))!;
        Assert((answer["error"] != null) == (kind == "failed"), $"{kind}: got {answer.ToJsonString()}");
        // What is read after the commit is the look whether the drawing can still be saved.
        Assert(Opens().Where(open => open.EndsWith(" 0 committed", StringComparison.Ordinal)).SequenceEqual(["ForRead, 1 open, 0 committed"]),
          $"{kind}: one automatic corridor is enough, seen before the transaction ends, got {string.Join("; ", Opens())}");
        var receipt = answer["receipt"] ?? answer["error"]!["data"]!["receipt"]!;
        Assert(!receipt.AsObject().ContainsKey("garbageCollectionHeld"), $"{kind}: a hold that is there needs no word in the receipt");
        Assert(JsonNode.Parse(ReadJournalLines().Single())!["garbageCollectionHeld"]!.GetValue<bool>(), $"{kind}: the journal notes the hold");
      }

      // The hold itself, without the host around it: the test host may use up the small amount.
      Release();
      Assert(CollectionHold.Begin() && Held(), "the collection is held");
      Assert(CollectionHold.Begin() && Held(), "a hold that is still there starts anew");
      Release();

      // A subassembly is enough, also without a corridor: Civil 3D builds it for its assembly.
      ResetEnvironment();
      ClearSafetyFiles();
      Corridors(manual);
      Autodesk.Civil.ApplicationServices.CivilApplication.ActiveDocument!.SubassemblyCollection.Add(new(new(0x600)));
      AssertResult(await SendAsync(CreateGuardedWriteRequest("hold-part", "body")), "ok");
      Assert(JsonNode.Parse(ReadJournalLines().Single())!["garbageCollectionHeld"]!.GetValue<bool>(), "held for a subassembly");
      Release();

      // Without either nothing is held; a corridor that cannot be read counts as such. A query does not even look.
      foreach (var unreadable in new[] { false, true })
      {
        ResetEnvironment();
        ClearSafetyFiles();
        Corridors(manual, referenced);
        if (unreadable) Corridors([null]);
        AssertResult(await SendAsync(CreateGuardedWriteRequest("hold-none", "body")), "ok");
        var held = JsonNode.Parse(ReadJournalLines().Single())!["garbageCollectionHeld"];
        Assert(unreadable ? held!.GetValue<bool>() : held == null && !Held(), $"unreadable {unreadable}: got {held?.ToJsonString()}");
        Release();
      }
      ResetEnvironment();
      Corridors(automatic);
      AssertResult(await SendAsync(CreateRequest("hold-query", readOnly: true, code: "body")), "ok");
      Assert(!Held() && Opens().Count == 0, "a query holds nothing");

      // Too little memory: the write is done all the same and the receipt says so. Never tried with an amount
      // that .NET cannot get: it takes all the memory of the computer before it says no.
      CollectionHold.AvailableOverrideForTests = 1024L * 1024 * 1024;
      ResetEnvironment();
      Corridors(automatic);
      var tight = JsonNode.Parse(await SendAsync(CreateGuardedWriteRequest("hold-tight", "body")))!["receipt"]!;
      Assert(!Held() && !tight["garbageCollectionHeld"]!.GetValue<bool>() && tight["committed"]!.GetValue<bool>(),
        $"a missing hold is named, got {tight.ToJsonString()}");
    }
    finally
    {
      Release();
      CollectionHold.BytesOverrideForTests = null;
      CollectionHold.AvailableOverrideForTests = null;
    }
  }

  /// <summary>
  /// A new corridor that nobody can read any more stops every save at an error window, so the save is not tried,
  /// and a write that asked for none says that the next one would fail.
  /// </summary>
  private static async Task UnsavableCorridorAsync()
  {
    static void Prepare(string? failure)
    {
      ResetEnvironment();
      var id = new Autodesk.AutoCAD.DatabaseServices.ObjectId(new(0x5A1));
      Autodesk.Civil.ApplicationServices.CivilApplication.ActiveDocument!.CorridorCollection.Add(id);
      if (failure == null) CurrentDatabase.TransactionManager.Objects[id] = new Autodesk.Civil.DatabaseServices.Corridor();
      else CurrentDatabase.TransactionManager.OpenFailures[id] = failure;
      RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    }

    Prepare("eAtMaxReaders");
    var refused = await SendAsync(CreateGuardedWriteRequest("unsavable", "body", saveDrawing: true));
    AssertError(refused, "CIVIL3D.SAVE_FAILED");
    Assert(refused.Contains("it was not tried", StringComparison.Ordinal) && refused.Contains("corridor 5A1", StringComparison.Ordinal)
      && refused.Contains("Rebuild()", StringComparison.Ordinal), $"the answer says why and what to do, got {refused}");
    Assert(CurrentDatabase.SaveAsCallCount == 0 && CurrentDatabase.TransactionManager.CommittedCount >= 1,
      "the write is committed and no save was started");

    Prepare("eAtMaxReaders");
    var receipt = JsonNode.Parse(await SendAsync(CreateGuardedWriteRequest("unsavable-later", "body")))!["receipt"]!.AsObject();
    Assert(receipt["saveWarning"]?.GetValue<string>().StartsWith("This drawing cannot be saved now. ", StringComparison.Ordinal) == true,
      $"a write without a save warns, got {receipt.ToJsonString()}");

    // Any other trouble with a corridor, or none at all, is no reason to hold a save back.
    foreach (var failure in new[] { null, "eWasErased" })
    {
      Prepare(failure);
      AssertResult(await SendAsync(CreateGuardedWriteRequest("savable", "body", saveDrawing: true)), "body");
      Assert(CurrentDatabase.SaveAsCallCount == 1, $"{failure ?? "a readable corridor"}: the drawing is saved");
      Prepare(failure);
      receipt = JsonNode.Parse(await SendAsync(CreateGuardedWriteRequest("savable-later", "body")))!["receipt"]!.AsObject();
      Assert(receipt["saveWarning"] == null, $"{failure ?? "a readable corridor"}: no warning");
    }
  }

  /// <summary>
  /// Left to itself, the collection came while Civil 3D was closing and ended it. It has to come while the
  /// drawing is there: once Civil 3D is at rest, or at the latest before a drawing closes.
  /// </summary>
  private static async Task CollectionCaughtUpAsync()
  {
    static bool Held() => System.Runtime.GCSettings.LatencyMode == System.Runtime.GCLatencyMode.NoGCRegion;
    var finalized = 0;
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    void LeaveObject() => _ = new Leftover(() => Interlocked.Increment(ref finalized));
    void Hold()
    {
      Assert(CollectionHold.Begin(), "the collection is held");
      finalized = 0;
      LeaveObject();
    }

    ResetEnvironment();
    CollectionHold.BytesOverrideForTests = 16 * 1024 * 1024;
    CollectionHold.AvailableOverrideForTests = 8L * 1024 * 1024 * 1024;
    CollectionHold.RestOverrideForTests = TimeSpan.FromMinutes(5);
    CollectionHold.Initialize();
    try
    {
      Hold();
      Application.RaiseIdle();
      Assert(Held() && finalized == 0, "nothing is collected while Civil 3D may still be building");

      // At rest, but only when neither a command nor a call is at work.
      CollectionHold.RestOverrideForTests = TimeSpan.Zero;
      CurrentDocument.Editor.IsQuiescent = false;
      Application.RaiseIdle();
      Assert(Held() && finalized == 0, "a command of the user is not disturbed");
      CurrentDocument.Editor.IsQuiescent = true;
      var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      RoslynExecutor.Handler = async (code, _) => { await release.Task; return code; };
      var running = Task.Run(() => SendAsync(CreateRequest("hold-running", readOnly: true, code: "body")));
      await WaitUntilAsync(() => RoslynExecutor.CallCount == 1);
      Application.RaiseIdle();
      Assert(finalized == 0, "a call at work is not disturbed");
      release.SetResult();
      AssertResult(await running, "body");
      Application.RaiseIdle();
      Assert(!Held() && finalized == 1, "at rest the hold ends and what was left is cleaned up before the main thread goes on");

      // Nothing is owed any more: closing a drawing costs nothing then.
      var collections = GC.CollectionCount(2);
      Application.DocumentManager.Destroy(CurrentDocument);
      Assert(GC.CollectionCount(2) == collections, "without a hold nothing is collected");

      // A drawing closed right after a write does not wait for the rest.
      CollectionHold.RestOverrideForTests = TimeSpan.FromMinutes(5);
      Hold();
      Application.DocumentManager.Destroy(CurrentDocument);
      Assert(!Held() && finalized == 1, "the clean-up comes before the drawing is gone");
    }
    finally
    {
      CollectionHold.Terminate();
      if (Held()) GC.EndNoGCRegion();
      CollectionHold.BytesOverrideForTests = null;
      CollectionHold.AvailableOverrideForTests = null;
      CollectionHold.RestOverrideForTests = null;
    }
  }

  private sealed class Leftover(Action finalized)
  {
    ~Leftover() => finalized();
  }

  private static async Task KeyedWriteStatusAsync()
  {
    ResetEnvironment();
    ClearSafetyFiles();
    const string key = "write:reconcile";
    AssertError(await SendAsync(WriteStatusRequest(key, Guid.NewGuid().ToString("N"))), "CIVIL3D.INVALID_INPUT");
    AssertError(await SendAsync(WriteStatusRequest("not valid")), "CIVIL3D.INVALID_INPUT");
    Assert((await WriteStatusAsync(key))["state"]!.GetValue<string>() == "notRetained", "unseen key");
    AssertNoCivilResourcesOpened();
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    RoslynExecutor.Handler = async (_, _) => { await release.Task; return "private-result"; };
    var request = CreateIdempotentWriteRequest("write-progress", key, "private-script", saveDrawing: true);
    var write = Task.Run(() => SendAsync(request));
    string id;
    try
    {
      await WaitUntilAsync(() => RoslynExecutor.CallCount == 1);
      var pending = await WriteStatusAsync(key);
      id = pending["writeId"]!.GetValue<string>();
      Assert(pending["state"]!.GetValue<string>() == "pending" && pending["committed"] == null
        && pending["saved"] == null && pending["finishedAtUtc"] == null && Guid.TryParseExact(id, "N", out _)
        && PluginRuntime.GetStatus().QueueDepth == 0, "a pending lookup cannot queue or infer an outcome");
    }
    finally { release.TrySetResult(); }
    var receipt = JsonNode.Parse(await write)!["receipt"]!;
    var journal = ReadJournalLines().Single();
    var done = await WriteStatusAsync(key);
    Assert(receipt["writeId"]!.GetValue<string>() == id && JsonNode.Parse(journal)!["writeId"]!.GetValue<string>() == id
      && !journal.Contains(key) && done["writeId"]!.GetValue<string>() == id,
      "the journal and receipt can be joined without writing the key to disk");
    Assert(done["state"]!.GetValue<string>() == "committed" && done["committed"]!.GetValue<bool>()
      && done["saved"]!.GetValue<bool>() && done["saveRequested"]!.GetValue<bool>() && !done["hadError"]!.GetValue<bool>()
      && done["finishedAtUtc"] != null && !done.ToJsonString().Contains("private-"), "only fixed completion fields survive");
    AssertError(await SendAsync(request), "CIVIL3D.IDEMPOTENCY_COMPLETED");
    Assert(JsonNode.DeepEquals(done, await WriteStatusAsync(key)), "duplicates cannot replace the original observation");
    Assert(JsonNode.Parse(await SendAsync(CreateHealthRequest("normal")))!["result"]!["writeStatus"] == null,
      "ordinary health retains no write details");
    Assert(CurrentDatabase.TransactionManager.CommittedCount == 1 && RoslynExecutor.CallCount == 1, "reads run no script");
  }

  private static async Task RejectWriteAsync()
  {
    foreach (var preview in new[] { false, true })
    {
      ResetEnvironment();
      ClearSafetyFiles();
      var request = JsonNode.Parse(CreateIdempotentWriteRequest(
        "reject", "refused-key", "example", saveDrawing: true))!;
      request["params"]!["preview"] = preview;
      var detailReads = 0;
      IEnumerable<int> ReadDetails()
      {
        Assert(CurrentDatabase.TransactionManager.ActiveCount == 1, "read rejection details in the transaction");
        detailReads++;
        yield return 7;
      }

      RoslynExecutor.Handler = (_, context) =>
      {
        context.ActivateDrawingAfterCall(Path.Combine(Plans, "Other.dwg"));
        return Task.FromResult<object?>(context.RejectWrite("No such corridor.",
          new { handle = "BAD", candidates = ReadDetails() }));
      };
      var failed = await SendAsync(request.ToJsonString());
      AssertError(failed, "CIVIL3D.WRITE_REJECTED");
      var response = JsonNode.Parse(failed)!;
      var error = response["error"]!;
      var receipt = response["receipt"]!;
      Assert(error["message"]!.GetValue<string>() == "No such corridor."
        && error["data"]!["handle"]!.GetValue<string>() == "BAD"
        && error["data"]!["candidates"]![0]!.GetValue<int>() == 7
        && detailReads == 1, "bounded diagnostics accompany the rejection");
      Assert(receipt["committed"]!.GetValue<bool>() == false && receipt["saved"]!.GetValue<bool>() == false
        && receipt["preview"]!.GetValue<bool>() == preview && receipt["changes"]!["rolledBack"]!.GetValue<bool>(),
        "rejection carries the actual transaction state");
      Assert(CurrentDatabase.TransactionManager.CommittedCount == 0 && CurrentDatabase.SaveAsCallCount == 0
        && DrawingSwitch.CallCount == 0 && DrawingChangeTracker.FailedCount == 1,
        "a refusal never reaches commit, switch or save");
      var journal = ReadJournalLines().Single();
      var entry = JsonNode.Parse(journal)!;
      Assert((await WriteStatusAsync("refused-key"))["state"]!.GetValue<string>() == "notRetained",
        "pre-commit rejection and preview do not retain the key");
      Assert(!entry["ok"]!.GetValue<bool>() && entry["errorCode"]!.GetValue<string>() == "CIVIL3D.WRITE_REJECTED"
        && !journal.Contains("candidates") && !journal.Contains("No such corridor."), "journal records no script data");

      // Reusing the key with a different body would conflict if the refusal used it up.
      // An arbitrary script owns the meaning of its fields, even one named success.
      RoslynExecutor.Handler = (_, _) => Task.FromResult<object?>(new { success = false, error = "measurement" });
      var ordinary = JsonNode.Parse(await SendAsync(CreateIdempotentWriteRequest("plain", "refused-key", "other")))!;
      Assert(ordinary["result"]!["success"]!.GetValue<bool>() == false
        && ordinary["receipt"]!["committed"]!.GetValue<bool>() && CurrentDatabase.TransactionManager.CommittedCount == 1,
        "a plain return value is not a rejection marker");
    }
  }

  private static async Task PostCommitFailureKeepsKeyAsync()
  {
    foreach (var save in new[] { false, true })
    {
      ResetEnvironment();
      var request = CreateIdempotentWriteRequest("host-completion", "post-commit", "body", save);
      Application.DocumentManager.CommandContextCompletionException = new InvalidOperationException("host completion failed");
      var result = JsonNode.Parse(await SendAsync(request))!;
      Application.DocumentManager.CommandContextCompletionException = null;
      Assert(result["error"] != null && result["receipt"]!["committed"]!.GetValue<bool>()
        && result["receipt"]!["saved"]!.GetValue<bool>() == save,
        "the host fault must not hide a successful commit or save");
      AssertError(await SendAsync(request), "CIVIL3D.IDEMPOTENCY_COMPLETED");
      Assert(CurrentDatabase.TransactionManager.CommittedCount == 1
        && CurrentDatabase.SaveAsCallCount == (save ? 1 : 0) && RoslynExecutor.CallCount == 1,
        "no repeat after a failed command completion");
    }
  }

  private static async Task UncertainCommitKeepsKeyAsync()
  {
    ResetEnvironment();
    ClearSafetyFiles();
    var request = CreateIdempotentWriteRequest("uncertain", "uncertain-commit", "body", saveDrawing: true);
    CurrentDatabase.TransactionManager.CommitException = new InvalidOperationException("commit broke off");
    var answer = await SendAsync(request);
    AssertError(answer, "CIVIL3D.COMMIT_UNCERTAIN");
    var receipt = JsonNode.Parse(answer)!["receipt"]!.AsObject();
    Assert(receipt.ContainsKey("committed") && receipt["committed"] == null
      && receipt["commitUncertain"]!.GetValue<bool>() && receipt["changes"]!["rolledBack"] == null,
      "a failed commit cannot prove rollback");
    var line = JsonNode.Parse(ReadJournalLines().Single())!.AsObject();
    Assert(line.ContainsKey("committed") && line["committed"] == null
      && line["errorCode"]!.GetValue<string>() == "CIVIL3D.COMMIT_UNCERTAIN", "journal preserves uncertainty");
    CurrentDatabase.TransactionManager.CommitException = null;
    var status = await WriteStatusAsync("uncertain-commit");
    Assert(status["state"]!.GetValue<string>() == "uncertain" && status["committed"] == null
      && status["hadError"]!.GetValue<bool>(), "lookup cannot turn uncertain into false");
    AssertError(await SendAsync(request), "CIVIL3D.IDEMPOTENCY_UNCERTAIN");
    AssertError(await SendAsync(CreateIdempotentWriteRequest("other", "uncertain-commit", "different")),
      "CIVIL3D.IDEMPOTENCY_CONFLICT");
    Assert(CurrentDatabase.TransactionManager.StartedCount == 1 && CurrentDatabase.SaveAsCallCount == 0,
      "no repeat or automatic save after an uncertain commit");
  }
}
