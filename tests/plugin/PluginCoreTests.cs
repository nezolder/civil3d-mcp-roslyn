using System.Text.Json.Nodes;
using System.Text.Json;
using System.Reflection;
using System.Reflection.Emit;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.Civil.ApplicationServices;

namespace Civil3DMcpPlugin;

internal static partial class PluginCoreTests
{
  private static ModalTestHost? _modalHost;
  // Exercise the real path checks with an absolute path on both test hosts.
  private static readonly string Plans = OperatingSystem.IsWindows() ? @"C:\Projects\Plans" : "/Projects/Plans";
  private static readonly string ActualPath = Path.Combine(Plans, "Target.dwg");
  private static readonly Guid ActualFingerprint =
    Guid.Parse("11111111-2222-4333-8444-555555555555");
  private static readonly string EndpointDirectory = Path.Combine(
    Path.GetTempPath(),
    $"civil3d-mcp-plugin-tests-{Guid.NewGuid():N}"
  );
  // Journal and backup files of the tests never go to the real user folders.
  private static readonly string SafetyDirectory = Path.Combine(
    Path.GetTempPath(),
    $"civil3d-mcp-plugin-safety-tests-{Guid.NewGuid():N}"
  );
  private static readonly string JournalDirectory = Path.Combine(SafetyDirectory, "journal");
  private static readonly string BackupDirectory = Path.Combine(SafetyDirectory, "backups");
  private static readonly string BackupIndexPath = Path.Combine(SafetyDirectory, "backup-index.jsonl");

  public static async Task Main()
  {
    Console.WriteLine($"Runtime: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
    var previousEndpointDirectory = Environment.GetEnvironmentVariable(
      EndpointRegistration.DirectoryEnvironmentVariable
    );
    Environment.SetEnvironmentVariable(
      EndpointRegistration.DirectoryEnvironmentVariable,
      EndpointDirectory
    );
    Environment.SetEnvironmentVariable(WriteJournal.DirectoryEnvironmentVariable, JournalDirectory);
    Environment.SetEnvironmentVariable(DrawingBackup.DirectoryEnvironmentVariable, BackupDirectory);
    Environment.SetEnvironmentVariable(DrawingBackup.IndexEnvironmentVariable, BackupIndexPath);
    var tests = new (string Name, Func<Task> Run)[]
    {
      ("compiled modal command registration preserves implied selection", ModalCommandRegistrationAsync),
      ("JSON-RPC method type validation returns structured errors", JsonRpcMethodTypeValidationAsync),
      ("JSON parameter types are validated consistently", JsonParameterTypeValidationAsync),
      ("JSON parameter extractors reject incorrect types", JsonParameterExtractorTypeValidationAsync),
      ("direct execute guard is required and malformed guards fail closed", DirectGuardContractAsync),
      ("modal dispatch preserves transaction, save, and gate through own host end", ModalDispatchAsync),
      ("modal admission rejects stale tokens, wrong documents, and unstarted work", ModalAdmissionSafetyAsync),
      ("reads run under their own command without an Undo step; a stuck operation can be released by hand", ModalReadCommandAndManualReleaseAsync),
      ("drawing identity is checked before lock, transaction, and Roslyn", DrawingIdentityOrderingAsync),
      ("private drawing identity is read without Roslyn or a commit", PrivateDrawingIdentityAsync),
      ("save runs after commit and releases transaction resources", SaveAfterCommitOrderingAsync),
      ("save rejects unsupported request states before Roslyn", SaveRequestValidationAsync),
      ("save into a read-only drawing is refused before the script runs", ReadOnlyDrawingSaveAsync),
      ("requireClean refuses a drawing with unsaved changes before the script runs", RequireCleanAsync),
      ("a clean status snapshot cannot satisfy a later requireClean or backup check", CachedCleanStatusAsync),
      ("a zoom in model space is no unsaved content; every other mark still is, and so is a zoom on a sheet", ViewOnlyChangesAsync),
      ("backup copies the saved drawing first and fails closed", BackupBeforeWriteAsync),
      ("an unchanged drawing is not copied again and older copies of the plugin are thinned", BackupReuseAndThinningAsync),
      ("a write returns a receipt next to its result and a query does not", WriteReceiptAsync),
      ("every write request leaves one journal line without code or result", WriteJournalAsync),
      ("the receipt lists what a write changed, read after the transaction closed", ChangeListReceiptAsync),
      ("a saved write saves again after its command until the drawing stays clean", SaveSettleAsync),
      ("API notes travel next to the result of a query, a write and a failed script", ApiNotesReplyAsync),
      ("a preview runs the script and keeps nothing: no commit, save, backup or used key", PreviewKeepsNothingAsync),
      ("a read of a saved drawing file binds the script to that file and names it in the reply", DrawingFileReadAsync),
      ("a write can ask for a drawing switch, which runs after its command and is reported in the receipt", DrawingSwitchAfterWriteAsync),
      ("a switch that never started is dropped when the wait ends, one that started is waited for", IdleHandoffAsync),
      ("the listener runs a request only with the session token from its endpoint record", SessionTokenAsync),
      ("the description is shown on the command line as plain text", DescriptionEchoAsync),
      ("health reports the cached active drawing and the build without a command", HealthActiveDrawingAsync),
      ("script time limit parameter is validated and forwarded", ScriptTimeLimitParameterAsync),
      ("save failure preserves committed idempotency state", SaveFailureCompletesIdempotencyAsync),
      ("idempotency survives a native completion fault after commit and save", PostCommitFailureKeepsKeyAsync),
      ("idempotency blocks replay after an uncertain commit", UncertainCommitKeepsKeyAsync),
      ("the window that waits for the user is told from palettes and helpers", HostWindowChoiceAsync),
      ("an open window is asked again for its text, one question at a time", WindowQuestionsAsync),
      ("health and the start timeout name the window or the question that holds Civil 3D", BlockingWindowInRepliesAsync),
      ("a call behind an operation that a window holds is refused early, not after its whole limit", CallBehindHeldOperationAsync),
      ("a write that never ends leaves its line for the journal", WriteTraceAsync),
      ("explicit rejection prevents commit, save, switch and key consumption", RejectWriteAsync),
      ("keyed write status outside the Civil queue", KeyedWriteStatusAsync),
      ("the garbage collection is held for what Civil 3D builds after a write", CollectionHoldAsync),
      ("a held garbage collection is caught up at rest or before a drawing closes", CollectionCaughtUpAsync),
      ("a corridor that nobody can read holds the save back", UnsavableCorridorAsync),
      ("failed listener start does not report running", FailedListenerStartDoesNotReportRunningAsync),
      ("listener fallback publishes and removes a per-instance endpoint", EndpointRegistrationLifecycleAsync),
      ("a new session removes endpoint records of processes that are gone", StaleEndpointRecordsAsync),
      ("parallel dispatch is serialized with exact waiting and active status", SerializedDispatchStatusAsync),
      ("native ExecutionResult bridge closes the lost continuation race", NativeExecutionResultBridgeAsync),
      ("completion diagnostics distinguish callback task and synchronization context", CallbackReturnDiagnosticsAsync),
      ("completion first-chance observer is bounded and data-free", CompletionFirstChanceObserverAsync),
      ("completion diagnostics retain a suppressed native continuation without fallback", CompletionDiagnosticsNoFallbackAsync),
      ("completion diagnostics record callback, commit, save, and GetResult outcomes", CompletionDiagnosticsOutcomesAsync),
      ("completion diagnostic sampling is bounded and stops safely", CompletionDiagnosticSamplingAsync),
      ("completion diagnostics are default-off without changing gate behavior", CompletionDiagnosticsDefaultOffAsync),
      ("unstarted command context times out without running stale Civil work", CommandContextAdmissionTimeoutAsync),
      ("command-context scheduler failures propagate and late faults are observed", CommandContextAdmissionFaultsAsync),
      ("progress reports a queued AutoCAD command context while health remains responsive", WaitingForCommandContextProgressAsync),
      ("progress keeps the gate through AutoCAD outer-task completion", WaitingForCommandContextCompletionProgressAsync),
      ("progress reports a running script and caller cancellation cannot free its gate", RunningScriptProgressAndCancellationAsync),
      ("progress returns to idle after successful and failed execution", ProgressCleanupAsync),
      ("health bypasses active and waiting Civil operations", HealthBypassesSerializedQueueAsync),
      ("api lookup is metadata-only and bypasses active Civil operations", ApiLookupBypassesSerializedQueueAsync),
      ("cancellation and execution errors release gate and counters", CancellationAndErrorCleanupAsync),
      ("operation gate lease disposal and cancellation preserve ownership", OperationGateLeaseDisposalAndCancellationAsync),
      ("serialized gate wait contributes to commandContextWaitMs", GateWaitMeasurementAsync),
      ("execute results use bounded serialization and structured failures", ExecuteResultSerializationAsync),
      ("an image file returned by a script travels next to the result", ScriptImageReplyAsync),
      ("result files are written only when the server asks for them", ResultFilesReplyAsync),
      ("result snapshots keep original rows, filtering, provenance and integrity", ResultPagesAsync),
      ("query parameters reach active and saved reads only", QueryInputsAsync),
      ("idempotency completes only after a successful committed write", IdempotencyFirstSuccessAndCompletedDuplicateAsync),
      ("idempotency rejects an in-progress duplicate before Civil execution", IdempotencyInProgressDuplicateAsync),
      ("idempotency rejects conflicting bindings before Civil execution", IdempotencyConflictAsync),
      ("failed idempotent writes release their reservation", IdempotencyFailureReleasesKeyAsync),
      ("idempotency completed capacity evicts oldest keys deterministically", IdempotencyCapacityEvictionAsync),
      ("idempotency key validation rejects invalid direct JSON-RPC input", IdempotencyInvalidKeyAsync),
    };

    var sharedTests = new HashSet<Func<Task>>
    {
      DirectGuardContractAsync, DrawingIdentityOrderingAsync, PrivateDrawingIdentityAsync,
      SaveAfterCommitOrderingAsync, SaveRequestValidationAsync, SaveFailureCompletesIdempotencyAsync,
      ReadOnlyDrawingSaveAsync, ScriptTimeLimitParameterAsync,
      RequireCleanAsync, CachedCleanStatusAsync, ViewOnlyChangesAsync, BackupBeforeWriteAsync, BackupReuseAndThinningAsync,
      WriteReceiptAsync, WriteJournalAsync, DescriptionEchoAsync, CallBehindHeldOperationAsync, WriteTraceAsync,
      ChangeListReceiptAsync, SaveSettleAsync, UnsavableCorridorAsync, ApiNotesReplyAsync, PreviewKeepsNothingAsync,
      DrawingFileReadAsync, DrawingSwitchAfterWriteAsync,
      SerializedDispatchStatusAsync, RunningScriptProgressAndCancellationAsync, ProgressCleanupAsync,
      HealthBypassesSerializedQueueAsync, ApiLookupBypassesSerializedQueueAsync,
      CancellationAndErrorCleanupAsync, GateWaitMeasurementAsync, ExecuteResultSerializationAsync,
      IdempotencyFirstSuccessAndCompletedDuplicateAsync, IdempotencyInProgressDuplicateAsync,
      UncertainCommitKeepsKeyAsync, RejectWriteAsync, KeyedWriteStatusAsync, CollectionHoldAsync,
      IdempotencyConflictAsync, IdempotencyFailureReleasesKeyAsync, IdempotencyCapacityEvictionAsync,
      IdempotencyInvalidKeyAsync, ScriptImageReplyAsync, ResultFilesReplyAsync, ResultPagesAsync, QueryInputsAsync,
    };

    // They need a host that runs AutoCAD's own commands too.
    var modalTests = new (string Name, Func<Task> Run)[]
    {
      ("an undo takes back exactly the last write and reports it", UndoOwnWriteAsync),
      ("several writes are undone from the last one back, with a save when asked", UndoSeveralAndSaveAsync),
      ("a failed save after an undo reports both", UndoSaveFailureAsync),
      ("an undo is refused once anything else happened in the drawing", UndoRefusedAfterOtherWorkAsync),
      ("a change of a surface is never undone, and says so", UndoSurfaceChangeAsync),
      ("an undo that does not find the write changes nothing", UndoNotFoundAsync),
      ("an undo sets back the values that Civil 3D does not", UndoKeptValuesAsync),
      ("a preview and a failed script set back what a rollback leaves", KeptValuesAfterRollbackAsync),
      ("another add-in's step on the same object is never taken for the write", UndoSharedObjectAsync),
      ("an undo refused at its start leaves the watch on", UndoRefusedAtStartAsync),
      ("a renamed block is a step of its own for an undo", UndoContainerStepsAsync),
      ("an undo does not run over a changed setting", UndoSettingStepAsync),
      ("an undo without a clear end is reported as unknown", UndoUncertainAsync),
      ("an undo checks its inputs and the drawing before anything is sent", UndoInputsAsync),
    };

    // Optional: run only the cases whose name contains this text.
    var filter = Environment.GetEnvironmentVariable("CIVIL3D_MCP_TEST_FILTER");
    if (!string.IsNullOrWhiteSpace(filter))
    {
      tests = tests.Where(test => test.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
      modalTests = modalTests.Where(test => test.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
      Console.WriteLine($"Filter '{filter}': {tests.Length} case(s); the serializer, lookup and cache suites still run.");
    }

    try
    {
      foreach (var (name, run) in tests)
      {
        await run();
        Console.WriteLine($"PASS {name}");
      }

      foreach (var (name, run) in tests.Where(test => sharedTests.Contains(test.Run)).Concat(modalTests))
      {
        using var host = new ModalTestHost();
        _modalHost = host;
        try
        {
          await run();
          Console.WriteLine($"PASS [modal] {name}");
        }
        finally { _modalHost = null; }
      }

      ResultSerializerTests.RunAll();
      ApiLookupRankingTests.RunAll();
      ScriptCacheTests.RunAll();
      ChangeListTests.RunAll();
    }
    catch (Exception ex)
    {
      Console.Error.WriteLine(ex);
      Environment.ExitCode = 1;
    }
    finally
    {
      PluginRuntime.StopServer();
      Environment.SetEnvironmentVariable(
        EndpointRegistration.DirectoryEnvironmentVariable,
        previousEndpointDirectory
      );
      if (Directory.Exists(EndpointDirectory))
      {
        Directory.Delete(EndpointDirectory, recursive: true);
      }
      Environment.SetEnvironmentVariable(WriteJournal.DirectoryEnvironmentVariable, null);
      Environment.SetEnvironmentVariable(DrawingBackup.DirectoryEnvironmentVariable, null);
      Environment.SetEnvironmentVariable(DrawingBackup.IndexEnvironmentVariable, null);
      if (Directory.Exists(SafetyDirectory))
      {
        Directory.Delete(SafetyDirectory, recursive: true);
      }
    }
  }

  private static Task ModalCommandRegistrationAsync()
  {
    var registration = typeof(PluginEntry).GetMethod(nameof(PluginEntry.RunModalCommand))!
      .GetCustomAttribute<Autodesk.AutoCAD.Runtime.CommandMethodAttribute>();
    Assert(registration?.GlobalName == ModalCommandAdmission.CommandName,
      "the production entry method must register the internal command name");
    var required = Autodesk.AutoCAD.Runtime.CommandFlags.NoHistory
      | Autodesk.AutoCAD.Runtime.CommandFlags.UsePickSet | Autodesk.AutoCAD.Runtime.CommandFlags.Redraw;
    var forbidden = Autodesk.AutoCAD.Runtime.CommandFlags.Transparent
      | Autodesk.AutoCAD.Runtime.CommandFlags.Session | Autodesk.AutoCAD.Runtime.CommandFlags.NoUndoMarker;
    Assert((registration!.Flags & required) == required,
      "the modal command must preserve implied selection and remain outside repeat history");
    Assert((registration.Flags & forbidden) == 0,
      "the shared writer must stay modal, document-scoped, and preserve normal Undo behavior");

    // Reads have their own command: the same flags plus "no Undo marker".
    var read = typeof(PluginEntry).GetMethod(nameof(PluginEntry.RunModalReadCommand))!
      .GetCustomAttribute<Autodesk.AutoCAD.Runtime.CommandMethodAttribute>();
    Assert(read?.GlobalName == ModalCommandAdmission.ReadCommandName
      && read.GlobalName != ModalCommandAdmission.CommandName,
      "reads must register their own internal command name");
    Assert((read!.Flags & (required | Autodesk.AutoCAD.Runtime.CommandFlags.NoUndoMarker))
      == (required | Autodesk.AutoCAD.Runtime.CommandFlags.NoUndoMarker),
      "the read command keeps the selection flags and leaves no Undo marker");
    Assert((read.Flags & (Autodesk.AutoCAD.Runtime.CommandFlags.Transparent
      | Autodesk.AutoCAD.Runtime.CommandFlags.Session)) == 0,
      "the read command stays modal and document-scoped");
    Assert(typeof(PluginEntry).GetMethod(nameof(PluginEntry.ResetCommand))!
      .GetCustomAttribute<Autodesk.AutoCAD.Runtime.CommandMethodAttribute>()?.GlobalName == "C3DMCPRESET",
      "the manual release command must be registered");
    return Task.CompletedTask;
  }

  private static async Task ModalReadCommandAndManualReleaseAsync()
  {
    ResetEnvironment();
    ModalCommandAdmission.Initialize();
    var document = CurrentDocument;
    var calls = 0;

    // A write token given to the read command does nothing, and the reverse.
    var write = ModalCommandAdmission.ExecuteAsync(() => calls++, CancellationToken.None, () => true);
    Application.RaiseIdle();
    Assert(document.LastQueuedCommand == ModalCommandAdmission.CommandName, "a write is queued under the write command");
    ModalCommandAdmission.RunReadCommand();
    document.EndCommand(ModalCommandAdmission.ReadCommandName);
    Assert(calls == 0 && !write.IsCompleted, "a write must never run inside the command without an Undo step");
    ModalCommandAdmission.RunCommand();
    document.EndCommand(ModalCommandAdmission.ReadCommandName);
    Assert(calls == 1 && !write.IsCompleted, "only the end of its own command finishes a request");
    document.EndCommand(ModalCommandAdmission.CommandName);
    await write.WaitAsync(TimeSpan.FromSeconds(2));

    var read = ModalCommandAdmission.ExecuteAsync(() => calls++, CancellationToken.None, () => false, readOnly: true);
    Application.RaiseIdle();
    Assert(document.LastQueuedCommand == ModalCommandAdmission.ReadCommandName, "a read is queued under the read command");
    ModalCommandAdmission.RunCommand();
    Assert(calls == 1, "a read token does not run under the write command");
    ModalCommandAdmission.RunReadCommand();
    document.EndCommand(ModalCommandAdmission.ReadCommandName);
    await read.WaitAsync(TimeSpan.FromSeconds(2));
    Assert(calls == 2, "the read ran once under its own command");

    // Nothing stuck: the manual release reports nothing and changes nothing.
    var idle = ModalCommandAdmission.ReleaseByOperator();
    Assert(idle is { NotStarted: 0, Finished: 0, StillRunning: 0 }, "nothing to release when nothing waits");

    // A body that finished without the host ever reporting the command end:
    // the manual release completes it with an error that keeps the commit fact.
    var stuck = ModalCommandAdmission.ExecuteAsync(() => calls++, CancellationToken.None, () => true);
    Application.RaiseIdle();
    ModalCommandAdmission.RunCommand();
    Assert(calls == 3 && !stuck.IsCompleted, "without the command end the operation stays held");
    var released = ModalCommandAdmission.ReleaseByOperator();
    Assert(released is { NotStarted: 0, Finished: 1, StillRunning: 0 }, "the finished body is released");
    try { await stuck.WaitAsync(TimeSpan.FromSeconds(2)); throw new Exception("Expected a released operation to fail"); }
    catch (JsonRpcDispatchException ex)
    {
      Assert(ex.Code == "CIVIL3D.COMMAND_FAILED" && ex.OperationCommitted && ex.Message.Contains("C3DMCPRESET"),
        "a released operation reports that it ran, that it committed, and how it was released");
    }
    Application.RaiseIdle();
    Assert(document.CommandHandlerCount == 0, "a released operation detaches its handlers");
    document.EndCommand(ModalCommandAdmission.CommandName);

    // A body that failed keeps its own error.
    var failed = ModalCommandAdmission.ExecuteAsync(
      () => throw new InvalidOperationException("body"), CancellationToken.None, () => false);
    Application.RaiseIdle();
    ModalCommandAdmission.RunCommand();
    Assert(ModalCommandAdmission.ReleaseByOperator().Finished == 1, "a failed body is released too");
    try { await failed.WaitAsync(TimeSpan.FromSeconds(2)); throw new Exception("Expected the body error"); }
    catch (InvalidOperationException) { }
    Application.RaiseIdle();

    // A request that never started is released as "did not run", and its
    // token is dead afterwards.
    var waiting = ModalCommandAdmission.ExecuteAsync(() => calls++, CancellationToken.None, () => false);
    Application.RaiseIdle();
    var waitingRelease = ModalCommandAdmission.ReleaseByOperator();
    Assert(waitingRelease is { NotStarted: 1, Finished: 0, StillRunning: 0 }, "a waiting request is released as not started");
    try { await waiting.WaitAsync(TimeSpan.FromSeconds(2)); throw new Exception("Expected a not-started error"); }
    catch (JsonRpcDispatchException ex)
    {
      Assert(ex.Code == "CIVIL3D.COMMAND_CONTEXT_TIMEOUT" && !ex.OperationCommitted && ex.Message.Contains("did not run"),
        "a released waiting request says that nothing ran");
    }
    ModalCommandAdmission.RunCommand();
    Assert(calls == 3, "a released token can never run later");
    Application.RaiseIdle();
    Assert(document.CommandHandlerCount == 0, "released requests leave no handlers");

    // The start timeout says what the host was doing.
    ModalCommandAdmission.StartDeadlineOverrideForTests = TimeSpan.FromMilliseconds(30);
    try
    {
      var noIdle = ModalCommandAdmission.ExecuteAsync(() => calls++, CancellationToken.None, () => false);
      try { await noIdle; throw new Exception("Expected a start timeout"); }
      catch (JsonRpcDispatchException ex)
      {
        Assert(ex.Code == "CIVIL3D.COMMAND_CONTEXT_TIMEOUT" && ex.Message.Contains("did not become idle")
          && ex.Message.Contains("let it finish") && ex.Message.Contains("click once into its window"),
          "without an idle event the message names both possible causes");
      }
      document.Editor.IsQuiescent = false;
      var busy = ModalCommandAdmission.ExecuteAsync(() => calls++, CancellationToken.None, () => false);
      Application.RaiseIdle();
      try { await busy; throw new Exception("Expected a start timeout"); }
      catch (JsonRpcDispatchException ex)
      {
        Assert(ex.Message.Contains("A command or prompt was waiting for input in Civil 3D: finish it there"),
          "a busy command line is named as the reason");
      }
      // The command that holds the command line is named when AutoCAD tells it.
      Application.CmdNames = "PLINE";
      var named = ModalCommandAdmission.ExecuteAsync(() => calls++, CancellationToken.None, () => false);
      Application.RaiseIdle();
      try { await named; throw new Exception("Expected a start timeout"); }
      catch (JsonRpcDispatchException ex)
      {
        Assert(ex.Message.Contains("waiting for input in Civil 3D (active command: PLINE): finish it there"),
          "the active command is named in the refusal");
      }
      finally { Application.CmdNames = string.Empty; }
      document.Editor.IsQuiescent = true;
      var handed = ModalCommandAdmission.ExecuteAsync(() => calls++, CancellationToken.None, () => false);
      Application.RaiseIdle();
      try { await handed; throw new Exception("Expected a start timeout"); }
      catch (JsonRpcDispatchException ex)
      {
        Assert(ex.Message.Contains("was handed to Civil 3D but did not begin"),
          "a queued command that never began is named as such");
      }
    }
    finally
    {
      document.Editor.IsQuiescent = true;
      ModalCommandAdmission.StartDeadlineOverrideForTests = null;
    }
    Application.RaiseIdle();
    Assert(calls == 3 && document.CommandHandlerCount == 0, "timeouts leave no work and no handlers");
    ModalCommandAdmission.Terminate();
  }

  private static async Task ModalDispatchAsync()
  {
    ResetEnvironment();
    CivilExecution.UseNativeBackendOverrideForTests = false;
    ModalCommandAdmission.Initialize();
    var nativeCalls = Application.DocumentManager.CommandContextCallCount;
    using var stop = new CancellationTokenSource();
    var write = PluginRuntime.HandleRawRequestAsync(CreateGuardedWriteRequest("modal-write", "modal-body", saveDrawing: true), stop.Token);
    Application.RaiseIdle();
    ModalCommandAdmission.RunCommand();
    Assert(CurrentDatabase.TransactionManager.CommittedCount == 1 && CurrentDatabase.SaveAsCallCount == 1,
      "modal body must retain original commit and save behavior");
    Assert(CurrentDatabase.TransactionManager.ActiveCount == 0 && CurrentDocument.ActiveLockCount == 0,
      "body resources must be disposed before command end");
    Assert(!write.IsCompleted && PluginRuntime.GetStatus().OperationInProgress,
      "body exit cannot release the existing operation gate");
    stop.Cancel();
    CurrentDocument.EndCommand("UNRELATED");
    Assert(!write.IsCompleted, "neither cancellation nor unrelated command end can free started work");
    var read = SendAsync(CreateRequest("modal-read", readOnly: true));
    Assert(PluginRuntime.GetStatus().QueueDepth == 1, "next operation must wait behind the same gate");
    CurrentDocument.EndCommand(ModalCommandAdmission.CommandName);
    AssertResult(await write.WaitAsync(TimeSpan.FromSeconds(2)), "ok");
    // The gate continuation queues the next request asynchronously.
    var readRan = false;
    for (var i = 0; i < 100 && !read.IsCompleted; i++)
    {
      Application.RaiseIdle();
      // The write command must not run a read request, whatever token it is given.
      ModalCommandAdmission.RunCommand();
      CurrentDocument.EndCommand(ModalCommandAdmission.CommandName);
      if (!readRan)
      {
        Assert(RoslynExecutor.CallCount == 1, "a read request must not run under the write command");
        if (CurrentDocument.LastQueuedCommand == ModalCommandAdmission.ReadCommandName)
        {
          ModalCommandAdmission.RunReadCommand();
          CurrentDocument.EndCommand(ModalCommandAdmission.ReadCommandName);
          readRan = true;
        }
      }
      await Task.Delay(1);
    }
    AssertResult(await read.WaitAsync(TimeSpan.FromSeconds(2)), "ok");
    Assert(CurrentDocument.LastQueuedCommand == ModalCommandAdmission.ReadCommandName,
      "a read is queued under the command that leaves no Undo step");
    Application.RaiseIdle();
    Assert(Application.DocumentManager.CommandContextCallCount == nativeCalls,
      "modal dispatch must never call ExecuteInCommandContextAsync");
    Assert(CurrentDocument.CommandHandlerCount == 0 && RoslynExecutor.CallCount == 2,
      "both operations run once and detach their handlers");
    ModalCommandAdmission.Terminate();
    AssertCleanStatus();
  }

  private static async Task ModalAdmissionSafetyAsync()
  {
    ResetEnvironment();
    ModalCommandAdmission.Initialize();
    var calls = 0;
    using var cancel = new CancellationTokenSource();
    var stale = ModalCommandAdmission.ExecuteAsync(() => calls++, cancel.Token, () => false);
    Application.RaiseIdle();
    var staleToken = CurrentDocument.Editor.CommandToken;
    cancel.Cancel();
    try { await stale; throw new Exception("Expected cancellation"); } catch (OperationCanceledException) { }
    var next = ModalCommandAdmission.ExecuteAsync(() => calls++, CancellationToken.None, () => false);
    Application.RaiseIdle();
    var token = CurrentDocument.Editor.CommandToken;
    CurrentDocument.Editor.CommandToken = staleToken;
    ModalCommandAdmission.RunCommand();
    CurrentDocument.EndCommand(ModalCommandAdmission.CommandName);
    Assert(calls == 0 && !next.IsCompleted, "late abandoned token must not consume or finish a newer request");
    CurrentDocument.Editor.CommandToken = token;
    ModalCommandAdmission.RunCommand();
    CurrentDocument.EndCommand(ModalCommandAdmission.CommandName);
    await next;
    Assert(calls == 1, "current token executes once");

    var original = CurrentDocument;
    var wrong = ModalCommandAdmission.ExecuteAsync(() => calls++, CancellationToken.None, () => false);
    Application.RaiseIdle();
    var other = new Document(new Database());
    other.Editor.CommandToken = original.Editor.CommandToken;
    Application.DocumentManager.MdiActiveDocument = other;
    ModalCommandAdmission.RunCommand();
    try { await wrong; throw new Exception("Expected wrong-document rejection"); }
    catch (JsonRpcDispatchException ex) { Assert(ex.Code == "CIVIL3D.DRAWING_MISMATCH", "wrong document error"); }
    Application.DocumentManager.MdiActiveDocument = original;
    Application.RaiseIdle();
    Assert(calls == 1, "wrong document must never execute");

    ModalCommandAdmission.StartDeadlineOverrideForTests = TimeSpan.FromMilliseconds(10);
    var timedOut = ModalCommandAdmission.ExecuteAsync(() => calls++, CancellationToken.None, () => false);
    try { await timedOut; throw new Exception("Expected admission timeout"); }
    catch (JsonRpcDispatchException ex) { Assert(ex.Code == "CIVIL3D.COMMAND_CONTEXT_TIMEOUT", "start deadline error"); }
    Application.RaiseIdle();
    Assert(calls == 1 && original.CommandHandlerCount == 0, "timeout must leave no executable work or handlers");
    ModalCommandAdmission.StartDeadlineOverrideForTests = null;

    var bodyError = ModalCommandAdmission.ExecuteAsync(() => throw new InvalidOperationException("body"), CancellationToken.None, () => false);
    Application.RaiseIdle();
    ModalCommandAdmission.RunCommand();
    Assert(!bodyError.IsCompleted, "a body error still needs the real host end");
    original.EndCommand(ModalCommandAdmission.CommandName);
    try { await bodyError; throw new Exception("Expected body failure"); } catch (InvalidOperationException) { }
    Application.RaiseIdle();
    var committedCancel = ModalCommandAdmission.ExecuteAsync(() => { }, CancellationToken.None, () => true);
    Application.RaiseIdle();
    ModalCommandAdmission.RunCommand();
    original.CancelCommand(ModalCommandAdmission.CommandName);
    try { await committedCancel; throw new Exception("Expected host cancellation"); }
    catch (JsonRpcDispatchException ex) { Assert(ex.OperationCommitted, "host cancellation must preserve a completed commit"); }
    Application.RaiseIdle();
    Assert(original.CommandHandlerCount == 0, "error paths must detach once");
    ModalCommandAdmission.Terminate();
  }

  private static async Task PrivateDrawingIdentityAsync()
  {
    ResetEnvironment();
    var response = JsonNode.Parse(await SendAsync(new JsonObject
    {
      ["jsonrpc"] = "2.0",
      ["method"] = "getActiveDrawingIdentity",
      ["id"] = "private-drawing-identity",
    }.ToJsonString()))?.AsObject();
    var identity = response?["result"]?.AsObject();

    Assert(identity != null, "private identity must return a result");
    Assert(identity!["instanceId"]?.GetValue<string>() == PluginRuntime.InstanceId,
      "private identity must belong to the current plugin instance");
    Assert(identity["databaseFilename"]?.GetValue<string>() == ActualPath,
      "private identity must return the complete Database.Filename");
    Assert(identity["fingerprintGuid"]?.GetValue<string>() == ActualFingerprint.ToString("B").ToUpperInvariant(),
      "private identity must return Database.FingerprintGuid without formatting assumptions");
    Assert(RoslynExecutor.CallCount == 0, "private identity must not run caller C#");
    Assert(CurrentDocument.LockCount == 1, "private identity must use one document lock");
    Assert(CurrentDatabase.TransactionManager.StartedCount == 1,
      "private identity must use one read transaction");
    Assert(CurrentDatabase.TransactionManager.CommittedCount == 0,
      "private identity must not commit a transaction");
  }

  private static async Task QueryInputsAsync()
  {
    ClearSafetyFiles();
    var file = CreateTestDrawingFile("SideInput.dwg");
    ResetEnvironment();
    RoslynExecutor.Handler = (code, context) =>
    {
      Assert(code == "var x = 7; return x;", "no wire rewrite, the original code remains available for logging its hash");
      return Task.FromResult<object?>(context.QueryNames?.Single() ?? "literal");
    };
    foreach (var mode in new[] { "active", "saved", "write", "invalid" })
    {
      const string source = "var x = 7; return x;";
      var request = JsonNode.Parse(mode == "write"
        ? CreateGuardedWriteRequest("binding", source)
        : CreateRequest("binding", readOnly: true, code: source))!;
      request["params"]!["queryParameters"] = mode == "invalid" ? new JsonArray(4) : new JsonArray("x");
      if (mode == "saved") request["params"]!["drawingFile"] = file;
      var answer = JsonNode.Parse(await SendAsync(request.ToJsonString()))!;
      Assert((string?)answer["result"] == (mode is "write" or "invalid" ? "literal" : "x"),
        $"parameter cache hint on {mode}: {answer.ToJsonString()}");
    }
  }

  private static async Task ResultFilesReplyAsync()
  {
    ResetEnvironment();
    var folder = Path.Combine(Path.GetTempPath(), "civil3d-mcp-result-test-" + Guid.NewGuid().ToString("N"));
    var previous = Environment.GetEnvironmentVariable(ResultFiles.DirectoryEnvironmentVariable);
    Environment.SetEnvironmentVariable(ResultFiles.DirectoryEnvironmentVariable, folder);
    try
    {
      RoslynExecutor.Handler = (_, context) => Task.FromResult<object?>(new
      {
        Table = context.SaveTable("rows", Enumerable.Range(0, 60).Select(index => new { index })),
        Values = Enumerable.Range(0, 3000).ToList(),
      });

      // Without the server's request: today's reply, and no file at all.
      var inline = JsonNode.Parse(await SendAsync(CreateRequest("result-inline", readOnly: true)))!.AsObject();
      Assert(inline["result"]?["fullResult"] == null
        && inline["result"]?["result"]?["table"]?["file"] == null
        && inline["result"]?["result"]?["table"]?["items"]?.AsArray().Count == 60
        && inline["result"]?["truncated"]?[0]?["path"]?.GetValue<string>() == "$.values",
        $"without result files the rows come back inline: {inline.ToJsonString()[..Math.Min(400, inline.ToJsonString().Length)]}");
      Assert(!Directory.Exists(folder), "nothing is written without the server's request");

      var withFiles = JsonNode.Parse(
        await SendAsync(CreateRequest("result-files", readOnly: true, resultFiles: true)))!.AsObject();
      var result = withFiles["result"]!.AsObject();
      var tableFile = result["result"]?["table"]?["file"]?.GetValue<string>();
      var fullFile = result["fullResult"]?["file"]?.GetValue<string>();
      Assert(tableFile != null && File.ReadAllLines(tableFile).Length == 60, "the table goes to its file");
      Assert(fullFile != null && JsonNode.Parse(File.ReadAllText(fullFile))!["values"]!.AsArray().Count == 3000,
        "the cut result is written whole");
      Assert(result["result"]?["values"]?.AsArray().Count == ResultSerializer.MaxCollectionItems,
        "the reply keeps its limit");
    }
    finally
    {
      RoslynExecutor.Handler = (_, _) => Task.FromResult<object?>("ok");
      Environment.SetEnvironmentVariable(ResultFiles.DirectoryEnvironmentVariable, previous);
      if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }
  }

  private static async Task ScriptImageReplyAsync()
  {
    ResetEnvironment();
    var folder = Path.Combine(Path.GetTempPath(), "civil3d-mcp-image-test-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    var previous = Environment.GetEnvironmentVariable(ScriptImages.DirectoryEnvironmentVariable);
    Environment.SetEnvironmentVariable(ScriptImages.DirectoryEnvironmentVariable, folder);
    try
    {
      var file = ScriptImages.NewPath("png", DateTime.Now);
      var bytes = ResultSerializerTests.PngBytes(1600, 1280, 500);
      File.WriteAllBytes(file, bytes);
      RoslynExecutor.Handler = (_, context) => Task.FromResult<object?>(
        new { Sheet = "KSZ-01", Picture = context.ImageFile(file) });

      var response = JsonNode.Parse(await SendAsync(CreateRequest("image-read", readOnly: true)))!.AsObject();
      var picture = response["result"]?["picture"]?.AsObject();
      Assert(response["result"]?["sheet"]?.GetValue<string>() == "KSZ-01"
        && picture?["image"]?.GetValue<int>() == 1
        && picture["mimeType"]?.GetValue<string>() == "image/png"
        && picture["bytes"]?.GetValue<int>() == bytes.Length
        && picture["width"]?.GetValue<int>() == 1600 && picture["height"]?.GetValue<int>() == 1280,
        "the result keeps a numbered reference with type, size and pixel dimensions");
      var images = response[PluginRuntime.ImagesPropertyName]?.AsArray();
      Assert(images?.Count == 1
        && images[0]?["mimeType"]?.GetValue<string>() == "image/png"
        && Convert.FromBase64String(images[0]!["data"]!.GetValue<string>()).SequenceEqual(bytes),
        "the image travels next to the result, byte for byte");
      Assert(!response["result"]!.ToJsonString().Contains(Convert.ToBase64String(bytes)[..40]),
        "the image data never sits inside the JSON result");

      string? generated = null;
      RoslynExecutor.Handler = (_, context) =>
      {
        generated = context.NewImagePath();
        File.WriteAllBytes(generated, bytes);
        return Task.FromResult<object?>(context.ImageFile(generated));
      };
      var plotted = JsonNode.Parse(await SendAsync(CreateRequest("image-plotted", readOnly: true)))!.AsObject();
      Assert(plotted["result"]?["image"]?.GetValue<int>() == 1 && File.Exists(generated), "a newly plotted image is returned");
      ScriptImages.Prune(folder, DateTime.Now.AddDays(2));
      Assert(!File.Exists(generated) && File.Exists(file), "only NewImagePath grants ownership, ImageFile does not");

      // A reply without an image has no images field at all.
      RoslynExecutor.Handler = (_, _) => Task.FromResult<object?>("ok");
      var plain = JsonNode.Parse(await SendAsync(CreateRequest("image-none", readOnly: true)))!.AsObject();
      Assert(!plain.ContainsKey(PluginRuntime.ImagesPropertyName), "no image, no images field");

      // A file that is not an image fails the result and sends nothing.
      var notImage = Path.Combine(folder, "notes.png");
      File.WriteAllText(notImage, "not an image");
      RoslynExecutor.Handler = (_, context) => Task.FromResult<object?>(new { Picture = context.ImageFile(notImage) });
      var refused = JsonNode.Parse(await SendAsync(CreateRequest("image-refused", readOnly: true)))!.AsObject();
      Assert(refused["error"]?["code"]?.GetValue<string>() == "CIVIL3D.RESULT_SERIALIZATION_FAILED"
        && !refused.ContainsKey(PluginRuntime.ImagesPropertyName),
        "a refused image is a serialization error without image data");
    }
    finally
    {
      Environment.SetEnvironmentVariable(ScriptImages.DirectoryEnvironmentVariable, previous);
      RoslynExecutor.Handler = (_, _) => Task.FromResult<object?>("ok");
      Directory.Delete(folder, recursive: true);
    }
  }

  private static async Task ExecuteResultSerializationAsync()
  {
    ResetEnvironment();
    RoslynExecutor.Handler = (_, _) => Task.FromResult<object?>(new
    {
      DisplayName = "serialized",
      Values = new List<int> { 1, 2, 3 },
    });

    var success = JsonNode.Parse(
      await SendAsync(CreateRequest("serialized-result", readOnly: true))
    )?.AsObject();
    Assert(success?["result"]?["displayName"]?.GetValue<string>() == "serialized",
      "anonymous execute result must use camel-case JSON properties");
    Assert(success?["result"]?["values"]?.AsArray().Count == 3,
      "nested execute result list must be preserved");

    ResetEnvironment();
    RoslynExecutor.Handler = (_, _) => Task.FromResult<object?>(new object());
    AssertError(
      await SendAsync(CreateGuardedWriteRequest("unsupported-result", "unsupported-result")),
      "CIVIL3D.RESULT_SERIALIZATION_FAILED"
    );
    Assert(RoslynExecutor.CallCount == 1, "script must run before result serialization fails");
    Assert(CurrentDocument.LockCount == 1, "failed result serialization must acquire one lock");
    Assert(CurrentDocument.ActiveLockCount == 0, "failed result serialization must release the lock");
    Assert(CurrentDatabase.TransactionManager.StartedCount == 1,
      "failed result serialization must start one transaction");
    Assert(CurrentDatabase.TransactionManager.CommittedCount == 0,
      "failed result serialization must not commit the write transaction");
    Assert(CurrentDatabase.TransactionManager.ActiveCount == 0,
      "failed result serialization must dispose the transaction");
  }

  private static async Task DirectGuardContractAsync()
  {
    ResetEnvironment();
    AssertError(
      await SendAsync(CreateRequest("missing-write", readOnly: false)),
      "CIVIL3D.DRAWING_GUARD_REQUIRED"
    );
    AssertNoCivilResourcesOpened();

    var malformedGuards = new JsonNode?[]
    {
      null,
      JsonValue.Create("not-an-object"),
      new JsonObject { ["databaseFilename"] = ActualPath },
      new JsonObject
      {
        ["databaseFilename"] = @"relative\Target.dwg",
        ["fingerprintGuid"] = ActualFingerprint.ToString("D"),
      },
      new JsonObject
      {
        ["databaseFilename"] = ActualPath,
        ["fingerprintGuid"] = "not-a-guid",
      },
      new JsonObject
      {
        ["databaseFilename"] = ActualPath,
        ["fingerprintGuid"] = ActualFingerprint.ToString("D"),
        ["unexpected"] = true,
      },
    };

    for (var index = 0; index < malformedGuards.Length; index++)
    {
      ResetEnvironment();
      AssertError(
        await SendAsync(CreateRequest(
          $"invalid-{index}",
          readOnly: false,
          includeExpectedDrawing: true,
          expectedDrawing: malformedGuards[index]
        )),
        "CIVIL3D.DRAWING_GUARD_INVALID"
      );
      AssertNoCivilResourcesOpened();
    }

    ResetEnvironment();
    AssertResult(await SendAsync(CreateRequest("query-bootstrap", readOnly: true)), "ok");
    Assert(CurrentDocument.LockCount == 1, "unguarded query must remain bootstrap-capable");
    Assert(CurrentDatabase.TransactionManager.StartedCount == 1, "bootstrap query must open one transaction");
    Assert(CurrentDatabase.TransactionManager.CommittedCount == 0, "query transaction must not commit");
    Assert(RoslynExecutor.CallCount == 1, "bootstrap query must reach Roslyn");

    ResetEnvironment();
    AssertError(
      await SendAsync(CreateRequest(
        "query-invalid-guard",
        readOnly: true,
        includeExpectedDrawing: true,
        expectedDrawing: new JsonObject
        {
          ["databaseFilename"] = ActualPath,
          ["fingerprintGuid"] = 7,
        }
      )),
      "CIVIL3D.DRAWING_GUARD_INVALID"
    );
    AssertNoCivilResourcesOpened();
  }

  private static async Task JsonRpcMethodTypeValidationAsync()
  {
    var invalidMethods = new JsonNode?[]
    {
      JsonValue.Create(42),
      JsonValue.Create(true),
      new JsonObject(),
      new JsonArray(),
      null,
    };

    foreach (var (method, index) in invalidMethods.Select((method, index) => (method, index)))
    {
      ResetEnvironment();
      var request = new JsonObject
      {
        ["jsonrpc"] = "2.0",
        ["id"] = $"invalid-method-{index}",
        ["method"] = method?.DeepClone(),
      };

      string? responseText = null;
      Exception? failure = null;
      try
      {
        responseText = await SendAsync(request.ToJsonString());
      }
      catch (Exception ex)
      {
        failure = ex;
      }

      Assert(failure == null, "a malformed method must return a JSON-RPC error instead of throwing");
      AssertError(responseText!, "CIVIL3D.INVALID_INPUT");
      var response = JsonNode.Parse(responseText!)!.AsObject();
      Assert(response["id"]?.GetValue<string>() == $"invalid-method-{index}",
        "the invalid-method response must preserve its request id");
      AssertNoCivilResourcesOpened();
      AssertCleanStatus();
    }

    ResetEnvironment();
    AssertError(
      await SendAsync(new JsonObject
      {
        ["jsonrpc"] = "2.0",
        ["id"] = "missing-method",
      }.ToJsonString()),
      "CIVIL3D.INVALID_INPUT"
    );
    AssertError(
      await SendAsync(new JsonObject
      {
        ["jsonrpc"] = "2.0",
        ["method"] = " ",
        ["id"] = "blank-method",
      }.ToJsonString()),
      "CIVIL3D.INVALID_INPUT"
    );
  }

  private static async Task JsonParameterTypeValidationAsync()
  {
    var invalidParameters = new JsonNode?[]
    {
      JsonValue.Create(42),
      JsonValue.Create("not-an-object"),
      JsonValue.Create(true),
      new JsonArray(JsonValue.Create("positional")),
    };

    foreach (var (parameters, index) in invalidParameters.Select((parameters, index) => (parameters, index)))
    {
      ResetEnvironment();
      var request = new JsonObject
      {
        ["jsonrpc"] = "2.0",
        ["method"] = "getCivil3DHealth",
        ["id"] = $"invalid-params-{index}",
      };
      request["params"] = parameters?.DeepClone();

      AssertError(await SendAsync(request.ToJsonString()), "CIVIL3D.INVALID_INPUT");
      AssertNoCivilResourcesOpened();
      AssertCleanStatus();
    }

    ResetEnvironment();
    Assert(
      JsonNode.Parse(await SendAsync(CreateHealthRequest("params-omitted")))!["result"] != null,
      "omitted optional params must remain valid"
    );
    var nullParameters = new JsonObject
    {
      ["jsonrpc"] = "2.0",
      ["method"] = "getCivil3DHealth",
      ["params"] = null,
      ["id"] = "params-null",
    };
    Assert(
      JsonNode.Parse(await SendAsync(nullParameters.ToJsonString()))!["result"] != null,
      "null optional params must remain valid"
    );
    var objectParameters = new JsonObject
    {
      ["jsonrpc"] = "2.0",
      ["method"] = "getCivil3DHealth",
      ["params"] = new JsonObject(),
      ["id"] = "params-object",
    };
    Assert(
      JsonNode.Parse(await SendAsync(objectParameters.ToJsonString()))!["result"] != null,
      "object params must remain valid"
    );

    ResetEnvironment();
    var invalidCode = JsonNode.Parse(CreateGuardedWriteRequest("invalid-code-type", "valid-code"))!.AsObject();
    invalidCode["params"]!["code"] = 42;
    AssertError(await SendAsync(invalidCode.ToJsonString()), "CIVIL3D.INVALID_INPUT");
    AssertNoCivilResourcesOpened();
    AssertCleanStatus();

    ResetEnvironment();
    var nullOptional = JsonNode.Parse(CreateGuardedWriteRequest("null-read-only", "null-read-only"))!.AsObject();
    nullOptional["params"]!["readOnly"] = null;
    var nullOptionalResponse = await SendAsync(nullOptional.ToJsonString());
    AssertResult(nullOptionalResponse, "ok");
    Assert(RoslynExecutor.LastReadOnly == false, "null optional booleans must retain their default behavior");
    AssertCleanStatus();
  }

  private static Task JsonParameterExtractorTypeValidationAsync()
  {
    AssertDispatchError(
      () => PluginRuntime.GetRequiredString(new JsonObject { ["value"] = 42 }, "value"),
      "CIVIL3D.INVALID_INPUT"
    );
    AssertDispatchError(
      () => PluginRuntime.GetRequiredDouble(new JsonObject { ["value"] = "1.5" }, "value"),
      "CIVIL3D.INVALID_INPUT"
    );
    AssertDispatchError(
      () => PluginRuntime.GetRequiredInt(new JsonObject { ["value"] = true }, "value"),
      "CIVIL3D.INVALID_INPUT"
    );
    AssertDispatchError(
      () => PluginRuntime.GetOptionalString(new JsonObject { ["value"] = new JsonObject() }, "value"),
      "CIVIL3D.INVALID_INPUT"
    );
    AssertDispatchError(
      () => PluginRuntime.GetOptionalDouble(new JsonObject { ["value"] = "1.5" }, "value"),
      "CIVIL3D.INVALID_INPUT"
    );
    AssertDispatchError(
      () => PluginRuntime.GetOptionalInt(new JsonObject { ["value"] = 1.5 }, "value"),
      "CIVIL3D.INVALID_INPUT"
    );
    Assert(PluginRuntime.GetOptionalString(new JsonObject(), "value") == null,
      "missing optional strings must remain null");
    Assert(PluginRuntime.GetOptionalDouble(new JsonObject { ["value"] = null }, "value") == null,
      "null optional numbers must remain null");
    Assert(PluginRuntime.GetOptionalInt(new JsonObject { ["value"] = null }, "value") == null,
      "null optional integers must remain null");
    return Task.CompletedTask;
  }

  private static async Task DrawingIdentityOrderingAsync()
  {
    ResetEnvironment(actualPath: ActualPath.ToLowerInvariant());
    var normalizedCaseVariant = Guard(
      Path.Combine(Plans, "Archive", "..", "Target.dwg"),
      ActualFingerprint
    );
    AssertResult(
      await SendAsync(CreateRequest(
        "matching-write",
        readOnly: false,
        includeExpectedDrawing: true,
        expectedDrawing: normalizedCaseVariant
      )),
      "ok"
    );
    Assert(CurrentDocument.LockCount == 1, "matching guard must allow the document lock");
    Assert(CurrentDatabase.TransactionManager.StartedCount == 1, "matching guard must allow the transaction");
    Assert(CurrentDatabase.TransactionManager.CommittedCount == 1, "matching write must commit");
    Assert(RoslynExecutor.CallCount == 1, "matching guard must allow Roslyn");

    ResetEnvironment();
    AssertError(
      await SendAsync(CreateRequest(
        "wrong-path",
        readOnly: false,
        includeExpectedDrawing: true,
        expectedDrawing: Guard(Path.Combine(Plans, "Other.dwg"), ActualFingerprint)
      )),
      "CIVIL3D.DRAWING_MISMATCH"
    );
    AssertNoCivilResourcesOpened();

    ResetEnvironment();
    AssertError(
      await SendAsync(CreateRequest(
        "wrong-fingerprint",
        readOnly: false,
        includeExpectedDrawing: true,
        expectedDrawing: Guard(ActualPath, Guid.Parse("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee"))
      )),
      "CIVIL3D.DRAWING_MISMATCH"
    );
    AssertNoCivilResourcesOpened();

    ResetEnvironment();
    AssertError(
      await SendAsync(CreateRequest(
        "guarded-query-mismatch",
        readOnly: true,
        includeExpectedDrawing: true,
        expectedDrawing: Guard(ActualPath, Guid.Parse("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee"))
      )),
      "CIVIL3D.DRAWING_MISMATCH"
    );
    AssertNoCivilResourcesOpened();

    ResetEnvironment(actualPath: string.Empty);
    AssertResult(
      await SendAsync(CreateRequest(
        "unsaved-match",
        readOnly: true,
        includeExpectedDrawing: true,
        expectedDrawing: Guard(string.Empty, ActualFingerprint)
      )),
      "ok"
    );

    ResetEnvironment();
    AssertError(
      await SendAsync(CreateRequest(
        "empty-only-matches-empty",
        readOnly: true,
        includeExpectedDrawing: true,
        expectedDrawing: Guard(string.Empty, ActualFingerprint)
      )),
      "CIVIL3D.DRAWING_MISMATCH"
    );
    AssertNoCivilResourcesOpened();
  }

  private static async Task SerializedDispatchStatusAsync()
  {
    ResetEnvironment();
    var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    RoslynExecutor.Handler = async (code, _) =>
    {
      if (code == "first") await releaseFirst.Task;
      return code;
    };

    var first = Task.Run(() => SendAsync(CreateGuardedWriteRequest("parallel-first", "first")));
    await WaitUntilAsync(() => RoslynExecutor.CallCount == 1);

    var waiters = Enumerable.Range(2, 3)
      .Select(index => Task.Run(() => SendAsync(CreateGuardedWriteRequest(
        $"parallel-{index}",
        $"waiter-{index}"
      ))))
      .ToArray();
    await WaitUntilAsync(() => PluginRuntime.GetStatus().QueueDepth == waiters.Length);

    var heldStatus = PluginRuntime.GetStatus();
    Assert(heldStatus.OperationInProgress, "first operation must be active");
    Assert(heldStatus.CurrentOperation == "executeCode", "active method must be reported");
    Assert(heldStatus.QueueDepth == waiters.Length, "all waiting operations must be counted exactly");
    Assert(RoslynExecutor.CallCount == 1, "waiting operations must not reach Roslyn");
    Assert(CurrentDocument.LockCount == 1, "waiters must not acquire document locks");
    Assert(CurrentDatabase.TransactionManager.StartedCount == 1, "waiters must not open transactions");

    releaseFirst.SetResult();
    AssertResult(await first, "first");
    for (var index = 0; index < waiters.Length; index++)
    {
      AssertResult(await waiters[index], $"waiter-{index + 2}");
    }
    Assert(RoslynExecutor.MaxActiveCount == 1, "maxConcurrency must remain one");
    AssertCleanStatus();
  }

  private static async Task NativeExecutionResultBridgeAsync()
  {
    using var diagnostics = SetCompletionDiagnostics("1");
    ResetEnvironment();
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    AssertResult(
      await SendAsync(CreateGuardedWriteRequest("execution-result-complete-before-await", "complete-before-await")),
      "complete-before-await"
    );
    Assert(RoslynExecutor.CallCount == 1,
      "an already-complete native result must run its callback exactly once");
    Assert(CurrentDocument.LockCount == 1,
      "an already-complete native result must take one document lock");
    Assert(CurrentDatabase.TransactionManager.StartedCount == 1,
      "an already-complete native result must start one transaction");
    AssertCleanStatus();

    ResetEnvironment();
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    Application.DocumentManager.CompleteDuringOnCompletedRegistration = true;
    AssertResult(
      await SendAsync(
        CreateGuardedWriteRequest("execution-result-registration-race", "registration-race")
      ).WaitAsync(TimeSpan.FromSeconds(1)),
      "registration-race"
    );
    Assert(RoslynExecutor.CallCount == 1,
      "completion during OnCompleted registration must still run the callback exactly once");
    Assert(CurrentDocument.LockCount == 1,
      "completion during OnCompleted registration must take one document lock");
    Assert(CurrentDatabase.TransactionManager.StartedCount == 1,
      "completion during OnCompleted registration must start one transaction");
    var registrationRace = PluginRuntime.GetStatus().LastCompletionDiagnostics
      ?? throw new InvalidOperationException("registration-race diagnostics must be retained");
    Assert(registrationRace.PostRegistrationNativeIsCompleted == true,
      "registration-race diagnostics must preserve the native post-registration completion read");
    Assert(registrationRace.ContinuationInvocations == 0,
      "a managed fallback must not be recorded as a native continuation invocation");
    AssertCleanStatus();
  }

  private static async Task CallbackReturnDiagnosticsAsync()
  {
    using var diagnostics = SetCompletionDiagnostics("1");
    ResetEnvironment();
    var originalContext = SynchronizationContext.Current;
    try
    {
      SynchronizationContext.SetSynchronizationContext(null);
      var nullContextProgress = new OperationProgress();
      await CommandContextAdmission.ExecuteAsync(
        Application.DocumentManager,
        _ => Task.CompletedTask,
        null,
        CancellationToken.None,
        nullContextProgress
      );
      var nullContextStatus = nullContextProgress.GetStatus();
      var nullContext = nullContextStatus.CompletionDiagnostics
        ?? throw new InvalidOperationException("enabled callback diagnostics must be retained");
      Assert(nullContext.CallbackSynchronizationContextBefore == "Null" &&
        nullContext.CallbackSynchronizationContextAfter == "Null" &&
        nullContext.ReturnedCallbackTaskStatus == "RanToCompletion" &&
        nullContext.CallbackReturnTaskScheduler == "DefaultThreadPool" &&
        nullContext.ReturnedCallbackTaskObservedElapsedMs is double callbackTaskObservedElapsedMs &&
        callbackTaskObservedElapsedMs >= 0 &&
        callbackTaskObservedElapsedMs <= nullContextStatus.OperationElapsedMs,
        "a synchronous callback must record only fixed null-context and completed-task scalars");

      SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
      var otherContextProgress = new OperationProgress();
      await CommandContextAdmission.ExecuteAsync(
        Application.DocumentManager,
        _ => Task.CompletedTask,
        null,
        CancellationToken.None,
        otherContextProgress
      );
      var otherContext = otherContextProgress.GetStatus().CompletionDiagnostics
        ?? throw new InvalidOperationException("enabled callback diagnostics must be retained");
      Assert(otherContext.CallbackSynchronizationContextBefore == "Other" &&
        otherContext.CallbackSynchronizationContextAfter == "Other",
        "a non-Autodesk synchronization context must remain a fixed Other classification");

      SynchronizationContext.SetSynchronizationContext(
        new TestAutodeskNamespaceSynchronizationContext()
      );
      var namespaceContextProgress = new OperationProgress();
      await CommandContextAdmission.ExecuteAsync(
        Application.DocumentManager,
        _ => Task.CompletedTask,
        null,
        CancellationToken.None,
        namespaceContextProgress
      );
      var namespaceContext = namespaceContextProgress.GetStatus().CompletionDiagnostics
        ?? throw new InvalidOperationException("enabled callback diagnostics must be retained");
      Assert(namespaceContext.CallbackSynchronizationContextBefore == "Other" &&
        namespaceContext.CallbackSynchronizationContextAfter == "Other",
        "an unrelated Autodesk namespace context must remain Other");

      SynchronizationContext.SetSynchronizationContext(
        new Autodesk.AutoCAD.Runtime.SynchronizationContext()
      );
      var autodeskContextProgress = new OperationProgress();
      await CommandContextAdmission.ExecuteAsync(
        Application.DocumentManager,
        _ => Task.CompletedTask,
        null,
        CancellationToken.None,
        autodeskContextProgress
      );
      var autodeskContext = autodeskContextProgress.GetStatus().CompletionDiagnostics
        ?? throw new InvalidOperationException("enabled callback diagnostics must be retained");
      Assert(autodeskContext.CallbackSynchronizationContextBefore == "AutodeskAutoCAD" &&
        autodeskContext.CallbackSynchronizationContextAfter == "AutodeskAutoCAD",
        "an Autodesk synchronization context must not expose its implementation type");

      SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
      var changedContextProgress = new OperationProgress();
      await CommandContextAdmission.ExecuteAsync(
        Application.DocumentManager,
        _ =>
        {
          SynchronizationContext.SetSynchronizationContext(
            new Autodesk.AutoCAD.Runtime.SynchronizationContext()
          );
          return Task.CompletedTask;
        },
        null,
        CancellationToken.None,
        changedContextProgress
      );
      var changedContext = changedContextProgress.GetStatus().CompletionDiagnostics
        ?? throw new InvalidOperationException("enabled callback diagnostics must be retained");
      Assert(changedContext.CallbackSynchronizationContextBefore == "Other" &&
        changedContext.CallbackSynchronizationContextAfter == "AutodeskAutoCAD",
        "callback context diagnostics must capture the immediate post-return context");

      SynchronizationContext.SetSynchronizationContext(null);
      var pendingCallback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var pendingProgress = new OperationProgress();
      var pendingOperation = CommandContextAdmission.ExecuteAsync(
        Application.DocumentManager,
        _ => pendingCallback.Task,
        null,
        CancellationToken.None,
        pendingProgress
      );
      await WaitUntilAsync(() => ReferenceEquals(
        Application.DocumentManager.LastCallbackTask,
        pendingCallback.Task
      ));
      var pendingSnapshot = pendingProgress.GetStatus().CompletionDiagnostics
        ?? throw new InvalidOperationException("enabled callback diagnostics must be retained");
      Assert(!pendingOperation.IsCompleted &&
        pendingSnapshot.InitialNativeIsCompleted == false &&
        pendingSnapshot.PostRegistrationNativeIsCompleted == false &&
        pendingSnapshot.ReturnedCallbackTaskStatus == "WaitingForActivation",
        "the original pending callback task must remain native-pending without a wrapper");
      pendingCallback.SetResult();
      await pendingOperation;

      var nullTaskProgress = new OperationProgress();
      var nullTaskOperation = CommandContextAdmission.ExecuteAsync(
        Application.DocumentManager,
        _ => null!,
        null,
        CancellationToken.None,
        nullTaskProgress
      );
      var nullTaskThrew = false;
      try
      {
        await nullTaskOperation;
      }
      catch (NullReferenceException)
      {
        nullTaskThrew = true;
      }
      var nullTaskSnapshot = nullTaskProgress.GetStatus().CompletionDiagnostics
        ?? throw new InvalidOperationException("enabled callback diagnostics must be retained");
      Assert(nullTaskThrew && Application.DocumentManager.LastCallbackTask == null &&
        nullTaskSnapshot.ReturnedCallbackTaskStatus == "Null",
        "diagnostics must return a callback null unchanged instead of masking it");

      var expectedCallbackException = new InvalidOperationException("expected callback failure");
      Exception? observedCallbackException = null;
      try
      {
        await CommandContextAdmission.ExecuteAsync(
          Application.DocumentManager,
          _ => throw expectedCallbackException,
          null,
          CancellationToken.None,
          new OperationProgress()
        );
      }
      catch (Exception exception)
      {
        observedCallbackException = exception;
      }
      Assert(ReferenceEquals(observedCallbackException, expectedCallbackException),
        "enabled diagnostics must preserve callback exception identity");

      var disabledProgress = new OperationProgress(false);
      await CommandContextAdmission.ExecuteAsync(
        Application.DocumentManager,
        _ => Task.CompletedTask,
        null,
        CancellationToken.None,
        disabledProgress
      );
      Assert(disabledProgress.GetStatus().CompletionDiagnostics == null,
        "the default-off path must not create callback task or context diagnostics");
    }
    finally
    {
      SynchronizationContext.SetSynchronizationContext(originalContext);
    }
  }

  private static async Task CompletionFirstChanceObserverAsync()
  {
    using var diagnostics = SetCompletionDiagnostics("1");
    ResetEnvironment();
    Assert(FirstChanceCompletionObserver.ActiveSubscriptionsForTests == 0,
      "first-chance tests must begin without a process-global subscription");

    var progress = new OperationProgress();
    using var observer = FirstChanceCompletionObserver.Start(progress)
      ?? throw new InvalidOperationException("enabled diagnostics must subscribe");
    Assert(FirstChanceCompletionObserver.ActiveSubscriptionsForTests == 1,
      "enabled diagnostics must install exactly one short-lived observer");
    try
    {
      throw new InvalidOperationException("unrelated-first-chance-marker");
    }
    catch (InvalidOperationException)
    {
      // Deliberately unrelated to the exact Autodesk continuation/Post frames.
    }
    Assert(progress.GetStatus().CompletionDiagnostics?.MatchingFirstChanceExceptionCount == 0 &&
      progress.GetStatus().CompletionDiagnostics?.FirstChanceObserverState == "Running" &&
      FirstChanceCompletionObserver.ActiveSubscriptionsForTests == 1,
      "unrelated first-chance exceptions must leave the bounded observer active");
    try
    {
      new Autodesk.AutoCAD.Runtime.SynchronizationContext().Post(null!, null);
    }
    catch (InvalidOperationException)
    {
      // The observer only sees this first-chance exception; normal propagation is unchanged.
    }
    var detected = progress.GetStatus().CompletionDiagnostics
      ?? throw new InvalidOperationException("enabled diagnostics must retain a snapshot");
    Assert(detected.MatchingFirstChanceExceptionCount == 1,
      "the exact Autodesk continuation/Post path must record one first-chance event");
    Assert(detected.FirstMatchingFirstChanceExceptionCategory == "InvalidOperation",
      "the observer must retain the fixed exception category only");
    Assert(detected.FirstMatchingSynchronizationContext == "Null" &&
      detected.FirstMatchingTaskScheduler == "DefaultThreadPool",
      "the observer must retain fixed event-time context and scheduler categories only");
    Assert(detected.FirstMatchingStackHasExecutionResultContinuation == true &&
      detected.FirstMatchingStackHasSynchronizationContextPost == true,
      "the observer must classify both exact Autodesk stack frames");
    Assert(detected.FirstMatchingFirstChanceExceptionElapsedMs >= 0,
      "the observer must record an operation-relative timestamp");
    Assert(FirstChanceCompletionObserver.ActiveSubscriptionsForTests == 0,
      "the first matching event must immediately unsubscribe the observer");
    Assert(detected.FirstChanceObserverState == "Matched",
      "the first matching event must publish the fixed matched observer state");
    Assert(!JsonSerializer.Serialize(detected).Contains("firstchance-private-marker", StringComparison.Ordinal),
      "first-chance diagnostics must not retain exception messages or stack text");
    observer.Dispose();
    Assert(FirstChanceCompletionObserver.ActiveSubscriptionsForTests == 0,
      "disposing the observer must unsubscribe it immediately");

    FirstChanceCompletionObserver.LifetimeOverrideForTests = TimeSpan.FromMilliseconds(10);
    try
    {
      var expiringProgress = new OperationProgress();
      var expiring = FirstChanceCompletionObserver.Start(expiringProgress)
        ?? throw new InvalidOperationException("enabled diagnostics must subscribe");
      await WaitUntilAsync(() => FirstChanceCompletionObserver.ActiveSubscriptionsForTests == 0);
      Assert(expiringProgress.GetStatus().CompletionDiagnostics?.FirstChanceObserverState == "Expired",
        "the hard deadline must publish the fixed expired observer state");
      expiring.Dispose();
    }
    finally
    {
      FirstChanceCompletionObserver.LifetimeOverrideForTests = null;
    }

    FirstChanceCompletionObserver.LifetimeOverrideForTests = TimeSpan.FromMilliseconds(-2);
    try
    {
      var failedProgress = new OperationProgress();
      Assert(FirstChanceCompletionObserver.Start(failedProgress) == null &&
        FirstChanceCompletionObserver.ActiveSubscriptionsForTests == 0 &&
        failedProgress.GetStatus().CompletionDiagnostics?.FirstChanceObserverState == "Failed",
        "observer setup failure must clean up and leave native scheduling available");
    }
    finally
    {
      FirstChanceCompletionObserver.LifetimeOverrideForTests = null;
    }

    var disabled = new OperationProgress(false);
    Assert(FirstChanceCompletionObserver.Start(disabled) == null &&
      FirstChanceCompletionObserver.ActiveSubscriptionsForTests == 0,
      "default-off diagnostics must not subscribe to process-global first-chance events");

    var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var integrationProgress = new OperationProgress();
    var operation = CommandContextAdmission.ExecuteAsync(
      Application.DocumentManager,
      _ => pending.Task,
      null,
      CancellationToken.None,
      integrationProgress
    );
    await WaitUntilAsync(() => ReferenceEquals(Application.DocumentManager.LastCallbackTask, pending.Task));
    Assert(ReferenceEquals(Application.DocumentManager.LastCallbackTask, pending.Task),
      "the observer must not wrap or replace the callback task");
    pending.SetResult();
    await operation;
    Assert(FirstChanceCompletionObserver.ActiveSubscriptionsForTests == 0,
      "native scheduling completion must unsubscribe the observer");
    Assert(integrationProgress.GetStatus().CompletionDiagnostics?.FirstChanceObserverState == "Stopped",
      "native scheduling completion must publish the fixed stopped observer state");
  }

  private static async Task CompletionDiagnosticsNoFallbackAsync()
  {
    using var diagnostics = SetCompletionDiagnostics("1");
    ResetEnvironment();
    CommandContextAdmission.NativeSampleOffsetsOverrideForTests =
      [TimeSpan.Zero, TimeSpan.FromMilliseconds(250)];
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    Application.DocumentManager.SuppressCompletionContinuation = true;
    var callbackExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var releaseNativeCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    Task<string>? first = null;
    Task<string>? second = null;
    Application.DocumentManager.AfterCommandContextAsync = async () =>
    {
      callbackExited.TrySetResult();
      await releaseNativeCompletion.Task;
    };

    try
    {
      first = Task.Run(() => SendAsync(CreateGuardedWriteRequest(
        "completion-suppressed-first",
        "completion-suppressed-first"
      )));
      await callbackExited.Task;
      await WaitUntilAsync(() =>
        PluginRuntime.GetStatus().CompletionDiagnostics?.PostRegistrationNativeIsCompleted == false);

      var beforeNativeCompletion = await GetHealthAsync();
      var beforeDiagnostic = beforeNativeCompletion["completionDiagnostics"]?.AsObject();
      var beforeStatusDiagnostic = PluginRuntime.GetStatus().CompletionDiagnostics
        ?? throw new InvalidOperationException("active completion diagnostics must be retained");
      Assert(beforeDiagnostic != null,
        "active health must expose a data-free completion diagnostic snapshot");
      Assert(beforeStatusDiagnostic.InitialNativeIsCompleted == false,
        "the native result must initially be incomplete before the held outer task finishes");
      Assert(beforeStatusDiagnostic.PostRegistrationNativeIsCompleted == false,
        "the post-registration recheck must remain false before native completion");
      Assert(beforeStatusDiagnostic.ContinuationInvocations == 0,
        "no native continuation may be invented before completion");
      Assert(beforeStatusDiagnostic.GetResultOutcome == "NotStarted",
        "GetResult must wait for native notification");
      Assert(beforeStatusDiagnostic.CallbackEnteredElapsedMs != null &&
        beforeStatusDiagnostic.CallbackExitedElapsedMs is double callbackExitedElapsedMs &&
        beforeStatusDiagnostic.ReturnedCallbackTaskObservedElapsedMs is double callbackTaskObservedElapsedMs &&
        callbackTaskObservedElapsedMs >= callbackExitedElapsedMs,
        "callback entry, exit, and returned-task observation must use operation-relative timing");
      // The remembered active drawing and the list of open drawings are
      // deliberate health fields of their own; everything else, the
      // diagnostics above all, stays free of drawing data.
      var withoutActiveDrawing = beforeNativeCompletion.DeepClone().AsObject();
      withoutActiveDrawing.Remove("activeDrawing");
      withoutActiveDrawing.Remove("openDrawings");
      var healthJson = withoutActiveDrawing.ToJsonString();
      Assert(!healthJson.Contains("Target.dwg", StringComparison.Ordinal) &&
        !healthJson.Contains(ActualFingerprint.ToString("D"), StringComparison.OrdinalIgnoreCase) &&
        !healthJson.Contains("completion-suppressed-first", StringComparison.Ordinal),
        "health diagnostics must not expose drawing identity or caller code");

      second = Task.Run(() => SendAsync(CreateGuardedWriteRequest(
        "completion-suppressed-second",
        "completion-suppressed-second"
      )));
      await WaitUntilAsync(() => PluginRuntime.GetStatus().QueueDepth == 1);

      releaseNativeCompletion.SetResult();
      await WaitUntilAsync(() =>
        PluginRuntime.GetStatus().CompletionDiagnostics?.LastSampledNativeIsCompleted == true);
      var heldHealth = await GetHealthAsync();
      var heldDiagnostic = PluginRuntime.GetStatus().CompletionDiagnostics;
      Assert(!first.IsCompleted,
        "observing a native completed state without its continuation must not finish the operation");
      Assert(PluginRuntime.GetStatus().OperationInProgress && PluginRuntime.GetStatus().QueueDepth == 1,
        "a missing native continuation must retain the serialized gate and its waiter");
      Assert(heldDiagnostic?.ContinuationInvocations == 0,
        "sampled completion must not fabricate a native continuation");
      Assert(heldDiagnostic?.GetResultOutcome == "NotStarted",
        "sampled completion must not call GetResult as a fallback");
      Assert(heldDiagnostic?.LastSampledNativeIsCompleted == true,
        "the bounded observer must record the native completed state as data only");

      Application.DocumentManager.SuppressCompletionContinuation = false;
      Assert(Application.DocumentManager.DeliverSuppressedCompletionContinuation(),
        "the test stub must explicitly release the suppressed native continuation for cleanup");
      AssertResult(await first, "completion-suppressed-first");
      AssertResult(await second, "completion-suppressed-second");
    }
    finally
    {
      Application.DocumentManager.SuppressCompletionContinuation = false;
      releaseNativeCompletion.TrySetResult();
      Application.DocumentManager.DeliverSuppressedCompletionContinuation();
      if (first != null && !first.IsCompleted) await first.WaitAsync(TimeSpan.FromSeconds(1));
      if (second != null && !second.IsCompleted) await second.WaitAsync(TimeSpan.FromSeconds(1));
      Application.DocumentManager.AfterCommandContextAsync = null;
      CommandContextAdmission.NativeSampleOffsetsOverrideForTests = null;
    }

    AssertCleanStatus();
  }

  private static async Task CompletionDiagnosticsOutcomesAsync()
  {
    using var diagnostics = SetCompletionDiagnostics("1");
    ResetEnvironment();
    CommandContextAdmission.NativeSampleOffsetsOverrideForTests = [TimeSpan.FromSeconds(1)];
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    var callbackExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var releaseNativeCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    Application.DocumentManager.AfterCommandContextAsync = async () =>
    {
      callbackExited.TrySetResult();
      await releaseNativeCompletion.Task;
    };
    var successfulSave = Task.Run(() => SendAsync(CreateGuardedWriteRequest(
      "completion-outcome-success",
      "completion-outcome-success",
      saveDrawing: true
    )));
    await callbackExited.Task;
    await WaitUntilAsync(() =>
      PluginRuntime.GetStatus().CompletionDiagnostics is
      {
        ContinuationRegisteredElapsedMs: not null,
        PostRegistrationNativeIsCompleted: false,
      });
    var active = PluginRuntime.GetStatus().CompletionDiagnostics
      ?? throw new InvalidOperationException("active completion diagnostics must be retained");
    Assert(active.CapturedException == false,
      "a completed callback with successful commit and save must not report a captured exception");
    Assert(active.CommitOutcome == "Succeeded" && active.SaveOutcome == "Succeeded",
      "diagnostics must distinguish a successful commit and save before native completion");
    Assert(active.GetResultOutcome == "NotStarted" && active.ContinuationInvocations == 0,
      "GetResult must remain pending until the actual native continuation arrives");
    releaseNativeCompletion.SetResult();
    AssertResult(await successfulSave, "completion-outcome-success");
    var successfulSnapshot = PluginRuntime.GetStatus().LastCompletionDiagnostics
      ?? throw new InvalidOperationException("successful completion diagnostics must be retained");
    Assert(successfulSnapshot.ContinuationInvocations == 1 &&
      successfulSnapshot.GetResultOutcome == "Succeeded",
      "a delivered native continuation must lead to successful GetResult exactly once");
    Assert(successfulSnapshot.SamplingState == "Stopped",
      "the sparse observer must stop when the native continuation completes the bridge");

    ResetEnvironment();
    RoslynExecutor.Handler = (_, _) => throw new InvalidOperationException("expected action failure");
    AssertError(
      await SendAsync(CreateGuardedWriteRequest("completion-outcome-action", "action-failure")),
      "CIVIL3D.TRANSACTION_FAILED"
    );
    var actionFailure = PluginRuntime.GetStatus().LastCompletionDiagnostics;
    Assert(actionFailure?.CapturedException == true &&
      actionFailure.CommitOutcome == "NotStarted" && actionFailure.SaveOutcome == "NotRequested",
      "a captured action exception must be separated from commit and save outcomes");

    ResetEnvironment();
    CurrentDatabase.TransactionManager.CommitException = new InvalidOperationException("expected commit failure");
    AssertError(
      await SendAsync(CreateGuardedWriteRequest("completion-outcome-commit", "commit-failure")),
      "CIVIL3D.COMMIT_UNCERTAIN"
    );
    var commitFailure = PluginRuntime.GetStatus().LastCompletionDiagnostics;
    Assert(commitFailure?.CapturedException == true &&
      commitFailure.CommitOutcome == "Threw" && commitFailure.SaveOutcome == "NotRequested",
      "a commit failure must be recorded separately from a captured script exception");

    ResetEnvironment();
    CurrentDatabase.SaveAsException = new InvalidOperationException("expected save failure");
    AssertError(
      await SendAsync(CreateGuardedWriteRequest(
        "completion-outcome-save",
        "save-failure",
        saveDrawing: true
      )),
      "CIVIL3D.SAVE_FAILED"
    );
    var saveFailure = PluginRuntime.GetStatus().LastCompletionDiagnostics;
    Assert(saveFailure?.CapturedException == true &&
      saveFailure.CommitOutcome == "Succeeded" && saveFailure.SaveOutcome == "Threw",
      "a save failure must retain the completed in-memory commit outcome");

    ResetEnvironment();
    CommandContextAdmission.NativeSampleOffsetsOverrideForTests = [TimeSpan.FromSeconds(1)];
    callbackExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    releaseNativeCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    Application.DocumentManager.AfterCommandContextAsync = async () =>
    {
      callbackExited.TrySetResult();
      await releaseNativeCompletion.Task;
    };
    Application.DocumentManager.CommandContextCompletionException =
      new InvalidOperationException("expected native completion fault");
    var nativeFault = Task.Run(() => SendAsync(CreateGuardedWriteRequest(
      "completion-outcome-native-fault",
      "native-fault"
    )));
    await callbackExited.Task;
    await WaitUntilAsync(() =>
      PluginRuntime.GetStatus().CompletionDiagnostics is
      {
        ContinuationRegisteredElapsedMs: not null,
        PostRegistrationNativeIsCompleted: false,
      });
    releaseNativeCompletion.SetResult();
    AssertError(await nativeFault, "CIVIL3D.COMMAND_FAILED");
    var nativeFaultSnapshot = PluginRuntime.GetStatus().LastCompletionDiagnostics;
    Assert(nativeFaultSnapshot?.CapturedException == false &&
      nativeFaultSnapshot.ContinuationInvocations == 1 &&
      nativeFaultSnapshot.GetResultOutcome == "Threw",
      "a native completion fault must be observed through continuation and GetResult, not as callback failure");
    Application.DocumentManager.AfterCommandContextAsync = null;
    CommandContextAdmission.NativeSampleOffsetsOverrideForTests = null;
    FirstChanceCompletionObserver.LifetimeOverrideForTests = null;
    AssertCleanStatus();
  }

  private static async Task CompletionDiagnosticSamplingAsync()
  {
    using var diagnostics = SetCompletionDiagnostics("1");
    ResetEnvironment();
    CommandContextAdmission.NativeSampleOffsetsOverrideForTests =
      [TimeSpan.Zero, TimeSpan.Zero];
    var exhaustedProgress = new OperationProgress();
    await CommandContextAdmission.SampleNativeCompletionAsync(
      () => false,
      exhaustedProgress,
      CancellationToken.None
    );
    var exhausted = exhaustedProgress.GetStatus().CompletionDiagnostics
      ?? throw new InvalidOperationException("opt-in sampler must retain diagnostics");
    Assert(exhausted.SampleCount == 2 && exhausted.LastSampledNativeIsCompleted == false &&
      exhausted.SamplingState == "Exhausted",
      "a false native state must use the configured sparse sample budget and then stop");

    var abandonedProgress = new OperationProgress();
    using var abandoned = new CancellationTokenSource();
    abandoned.Cancel();
    await CommandContextAdmission.SampleNativeCompletionAsync(
      () => throw new InvalidOperationException("abandoned sampler must not read native state"),
      abandonedProgress,
      abandoned.Token
    );
    var abandonedSnapshot = abandonedProgress.GetStatus().CompletionDiagnostics
      ?? throw new InvalidOperationException("opt-in sampler must retain diagnostics");
    Assert(abandonedSnapshot.SampleCount == 0 && abandonedSnapshot.SamplingState == "Stopped",
      "an abandoned observer start must stop without reading native state or surfacing an exception");

    var readFaultProgress = new OperationProgress();
    await CommandContextAdmission.SampleNativeCompletionAsync(
      () => throw new InvalidOperationException("private sampler read fault"),
      readFaultProgress,
      CancellationToken.None
    );
    var readFault = readFaultProgress.GetStatus().CompletionDiagnostics
      ?? throw new InvalidOperationException("opt-in sampler must retain diagnostics");
    Assert(readFault.SampleCount == 0 && readFault.SamplingState == "ReadFailed" &&
      !JsonSerializer.Serialize(readFault).Contains("private sampler read fault", StringComparison.Ordinal),
      "a sampler read fault must be data-free and must not affect execution");
    CommandContextAdmission.NativeSampleOffsetsOverrideForTests = null;
  }

  private static async Task CompletionDiagnosticsDefaultOffAsync()
  {
    using var diagnostics = SetCompletionDiagnostics(null);
    ResetEnvironment();
    CommandContextAdmission.NativeSampleOffsetsOverrideForTests = [TimeSpan.Zero];
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    AssertResult(
      await SendAsync(CreateGuardedWriteRequest("completion-disabled-complete", "completion-disabled-complete")),
      "completion-disabled-complete"
    );
    var completedStatus = PluginRuntime.GetStatus();
    Assert(completedStatus.CompletionDiagnostics == null &&
      completedStatus.LastCompletionDiagnostics == null,
      "a default-off operation must create and retain no completion diagnostic snapshot");

    ResetEnvironment();
    CommandContextAdmission.NativeSampleOffsetsOverrideForTests = [TimeSpan.Zero];
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    Application.DocumentManager.SuppressCompletionContinuation = true;
    var callbackExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var releaseNativeCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    Task<string>? first = null;
    Task<string>? second = null;
    Application.DocumentManager.AfterCommandContextAsync = async () =>
    {
      callbackExited.TrySetResult();
      await releaseNativeCompletion.Task;
    };

    try
    {
      first = Task.Run(() => SendAsync(CreateGuardedWriteRequest(
        "completion-disabled-held",
        "completion-disabled-held"
      )));
      await callbackExited.Task;
      second = Task.Run(() => SendAsync(CreateGuardedWriteRequest(
        "completion-disabled-waiter",
        "completion-disabled-waiter"
      )));
      await WaitUntilAsync(() => PluginRuntime.GetStatus().QueueDepth == 1);
      releaseNativeCompletion.SetResult();
      await Task.Delay(25);

      var heldStatus = PluginRuntime.GetStatus();
      Assert(!first.IsCompleted && heldStatus.OperationInProgress && heldStatus.QueueDepth == 1,
        "default-off diagnostics must not release a native operation that is still missing its continuation");
      Assert(heldStatus.CompletionDiagnostics == null && heldStatus.LastCompletionDiagnostics == null,
        "a default-off held operation must not allocate snapshots or start an observer");

      Application.DocumentManager.SuppressCompletionContinuation = false;
      Assert(Application.DocumentManager.DeliverSuppressedCompletionContinuation(),
        "the suppressed native continuation must remain explicitly deliverable for cleanup");
      AssertResult(await first, "completion-disabled-held");
      AssertResult(await second, "completion-disabled-waiter");
    }
    finally
    {
      Application.DocumentManager.SuppressCompletionContinuation = false;
      releaseNativeCompletion.TrySetResult();
      Application.DocumentManager.DeliverSuppressedCompletionContinuation();
      if (first != null && !first.IsCompleted) await first.WaitAsync(TimeSpan.FromSeconds(1));
      if (second != null && !second.IsCompleted) await second.WaitAsync(TimeSpan.FromSeconds(1));
      Application.DocumentManager.AfterCommandContextAsync = null;
      CommandContextAdmission.NativeSampleOffsetsOverrideForTests = null;
    }

    AssertCleanStatus();
  }

  private static async Task CommandContextAdmissionTimeoutAsync()
  {
    ResetEnvironment();
    CommandContextAdmission.StartDeadlineOverrideForTests = TimeSpan.FromMilliseconds(25);
    var commandContextQueued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var releaseStaleCallback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var staleCallbackFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var lateFaultObserved = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
    Application.DocumentManager.BeforeCommandContextAsync = async () =>
    {
      commandContextQueued.TrySetResult();
      await releaseStaleCallback.Task;
    };
    CommandContextAdmission.LateFaultObserverForTests = exception =>
      lateFaultObserved.TrySetResult(exception);

    try
    {
      var timedOut = Task.Run(() => SendAsync(CreateGuardedWriteRequest(
        "command-context-timeout",
        "must-not-run"
      )));
      await commandContextQueued.Task;
      AssertError(await timedOut, "CIVIL3D.COMMAND_CONTEXT_TIMEOUT");
      Assert(RoslynExecutor.CallCount == 0, "an unstarted command context must not enter Roslyn");
      Assert(CurrentDocument.LockCount == 0, "an unstarted command context must not take a document lock");
      Assert(CurrentDatabase.TransactionManager.StartedCount == 0,
        "an unstarted command context must not start a transaction");
      AssertCleanStatus();

      // The serialized gate is available before the stale native callback is
      // released. A later manual request can therefore run independently.
      Application.DocumentManager.BeforeCommandContextAsync = null;
      RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
      AssertResult(
        await SendAsync(CreateGuardedWriteRequest("after-command-context-timeout", "after-timeout")),
        "after-timeout"
      );
      Assert(RoslynExecutor.CallCount == 1,
        "the subsequent request must be the first and only script execution");

      Application.DocumentManager.AfterCommandContextAsync = () =>
      {
        staleCallbackFinished.TrySetResult();
        throw new InvalidOperationException("expected late command-context fault");
      };
      releaseStaleCallback.SetResult();
      await staleCallbackFinished.Task;
      var observedFault = await lateFaultObserved.Task;
      Assert(observedFault.ToString().Contains("expected late command-context fault", StringComparison.Ordinal),
        "a late scheduler fault after abandonment must be observed");
      Assert(RoslynExecutor.CallCount == 1,
        "the stale callback must return before Roslyn or caller code executes");
      Assert(CurrentDocument.LockCount == 1,
        "the stale callback must not acquire an additional document lock");
      Assert(CurrentDatabase.TransactionManager.StartedCount == 1,
        "the stale callback must not start an additional transaction");
      AssertCleanStatus();
    }
    finally
    {
      releaseStaleCallback.TrySetResult();
      Application.DocumentManager.BeforeCommandContextAsync = null;
      Application.DocumentManager.AfterCommandContextAsync = null;
      CommandContextAdmission.LateFaultObserverForTests = null;
      CommandContextAdmission.StartDeadlineOverrideForTests = null;
    }
  }

  private static async Task CommandContextAdmissionFaultsAsync()
  {
    ResetEnvironment();
    var releaseLateCallback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var lateCallbackReturned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    Application.DocumentManager.CommandContextScheduleOverrideAsync = (callback, userData) =>
    {
      _ = Task.Run(async () =>
      {
        await releaseLateCallback.Task;
        await callback(userData);
        lateCallbackReturned.TrySetResult();
      });
      return Task.FromException(new InvalidOperationException("expected command-context scheduling failure"));
    };
    AssertError(
      await SendAsync(CreateGuardedWriteRequest("command-context-schedule-failure", "must-not-run")),
      "CIVIL3D.TRANSACTION_FAILED"
    );
    Assert(RoslynExecutor.CallCount == 0, "a scheduler failure must propagate before Roslyn");
    AssertNoCivilResourcesOpened();
    AssertCleanStatus();

    releaseLateCallback.SetResult();
    await lateCallbackReturned.Task;
    Assert(RoslynExecutor.CallCount == 0,
      "a callback arriving after scheduler failure must be abandoned before Roslyn");
    AssertNoCivilResourcesOpened();
    AssertCleanStatus();
  }

  private static async Task WaitingForCommandContextProgressAsync()
  {
    ResetEnvironment();
    var enteredBeforeCallback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var releaseBeforeCallback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    Task<string>? execution = null;
    Application.DocumentManager.BeforeCommandContextAsync = async () =>
    {
      enteredBeforeCallback.TrySetResult();
      await releaseBeforeCallback.Task;
    };

    try
    {
      execution = Task.Run(() => SendAsync(CreateGuardedWriteRequest(
        "waiting-command-context",
        "waiting-command-context"
      )));
      await enteredBeforeCallback.Task;

      AssertActiveHealth(
        await GetHealthAsync(),
        "WaitingForCommandContext",
        "health must report an operation queued before the AutoCAD callback starts"
      );
      Assert(RoslynExecutor.CallCount == 0,
        "the script must not run before the AutoCAD command-context callback starts");
      Assert(CurrentDocument.ActiveLockCount == 0,
        "the document lock must not be acquired before the command-context callback starts");
    }
    finally
    {
      releaseBeforeCallback.TrySetResult();
      if (execution != null) await execution;
      Application.DocumentManager.BeforeCommandContextAsync = null;
    }

    AssertIdleHealth(await GetHealthAsync(), "completed command-context operation must return to idle");
  }

  private static async Task WaitingForCommandContextCompletionProgressAsync()
  {
    ResetEnvironment();
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    var afterCallbackEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var releaseOuterCommandContextTask = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var afterCallbackVisits = 0;
    Task<string>? first = null;
    Task<string>? second = null;
    Application.DocumentManager.AfterCommandContextAsync = async () =>
    {
      if (Interlocked.Increment(ref afterCallbackVisits) == 1)
      {
        afterCallbackEntered.TrySetResult();
        await releaseOuterCommandContextTask.Task;
      }
    };

    try
    {
      first = Task.Run(() => SendAsync(CreateGuardedWriteRequest(
        "outer-completion-first",
        "outer-completion-first"
      )));
      await afterCallbackEntered.Task;

      AssertActiveHealth(
        await GetHealthAsync(),
        "WaitingForCommandContextCompletion",
        "health must keep the active lease until AutoCAD completes the outer command-context task"
      );
      Assert(RoslynExecutor.CallCount == 1,
        "the first callback must have completed its script before the outer task is held");

      second = Task.Run(() => SendAsync(CreateGuardedWriteRequest(
        "outer-completion-second",
        "outer-completion-second"
      )));
      await WaitUntilAsync(() => PluginRuntime.GetStatus().QueueDepth == 1);
      Assert(RoslynExecutor.CallCount == 1,
        "a second operation must not enter while the first AutoCAD outer task is still pending");
    }
    finally
    {
      releaseOuterCommandContextTask.TrySetResult();
      if (first != null) AssertResult(await first, "outer-completion-first");
      if (second != null) AssertResult(await second, "outer-completion-second");
      Application.DocumentManager.AfterCommandContextAsync = null;
    }

    AssertIdleHealth(await GetHealthAsync(), "completed outer command-context task must return to idle");
  }

  private static async Task RunningScriptProgressAndCancellationAsync()
  {
    ResetEnvironment();
    CommandContextAdmission.StartDeadlineOverrideForTests = TimeSpan.Zero;
    var releaseScript = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    RoslynExecutor.Handler = async (code, _) =>
    {
      if (code == "hold-running-script") await releaseScript.Task;
      return code;
    };

    using var activeCancellation = new CancellationTokenSource();
    var first = Task.Run(() => SendAsync(
      CreateGuardedWriteRequest("running-script-first", "hold-running-script"),
      activeCancellation.Token
    ));
    await WaitForHealthStageAsync("RunningScript");

    var second = Task.Run(() => SendAsync(CreateGuardedWriteRequest(
      "running-script-second",
      "running-script-second"
    )));
    await WaitUntilAsync(() => PluginRuntime.GetStatus().QueueDepth == 1);
    activeCancellation.Cancel();

    Assert(!first.IsCompleted,
      "cancelling a caller token after execution starts must not release the running Civil operation");
    AssertActiveHealth(
      await GetHealthAsync(),
      "RunningScript",
      "caller cancellation must not clear the active running-script stage"
    );
    Assert(RoslynExecutor.CallCount == 1,
      "a queued operation must not overlap the still-running script after caller cancellation");

    releaseScript.SetResult();
    AssertResult(await first, "hold-running-script");
    AssertResult(await second, "running-script-second");
    AssertIdleHealth(await GetHealthAsync(), "released running script must return to idle");
  }

  private static async Task ProgressCleanupAsync()
  {
    ResetEnvironment();
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    AssertResult(
      await SendAsync(CreateGuardedWriteRequest("progress-success", "progress-success")),
      "progress-success"
    );
    AssertIdleHealth(await GetHealthAsync(), "successful execution must clear progress");

    ResetEnvironment();
    RoslynExecutor.Handler = (_, _) => throw new InvalidOperationException("expected progress failure");
    AssertError(
      await SendAsync(CreateGuardedWriteRequest("progress-error", "progress-error")),
      "CIVIL3D.TRANSACTION_FAILED"
    );
    AssertIdleHealth(await GetHealthAsync(), "failed execution must clear progress");
  }

  private static async Task SaveAfterCommitOrderingAsync()
  {
    ResetEnvironment();
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    var transactionCountAtSave = -1;
    var documentLockCountAtSave = -1;
    CurrentDatabase.BeforeSaveAs = () =>
    {
      transactionCountAtSave = CurrentDatabase.TransactionManager.ActiveCount;
      documentLockCountAtSave = CurrentDocument.ActiveLockCount;
    };

    AssertResult(
      await SendAsync(CreateGuardedWriteRequest("save-after-commit", "save-result", saveDrawing: true)),
      "save-result"
    );

    Assert(CurrentDatabase.TransactionManager.CommittedCount == 1,
      "save request must commit the write transaction exactly once");
    Assert(CurrentDatabase.SaveAsCallCount == 1,
      "save request must save the drawing exactly once");
    Assert(CurrentDatabase.LastSavedFilename == ActualPath,
      "save request must use the guarded active drawing path");
    Assert(transactionCountAtSave == 0,
      "save must start only after the script transaction is disposed");
    Assert(documentLockCountAtSave == 0,
      "save must start only after the script document lock is disposed");
  }

  private static async Task SaveRequestValidationAsync()
  {
    var templatePath = Path.Combine(Plans, "C3D 2025", "Template", "mt_2025.dwt");
    ResetEnvironment(actualPath: templatePath, dwgTitled: false);
    AssertError(
      await SendAsync(CreateRequest(
        "save-unnamed",
        readOnly: false,
        includeExpectedDrawing: true,
        expectedDrawing: Guard(templatePath, ActualFingerprint),
        code: "must-not-run",
        saveDrawing: true
      )),
      "CIVIL3D.SAVE_PATH_REQUIRED"
    );
    AssertNoCivilResourcesOpened();
    Assert(CurrentDatabase.SaveAsCallCount == 0,
      "unnamed drawing rejection must not attempt a save");

    ResetEnvironment();
    AssertError(
      await SendAsync(CreateRequest(
        "save-read-only",
        readOnly: true,
        code: "must-not-run",
        saveDrawing: true
      )),
      "CIVIL3D.INVALID_INPUT"
    );
    AssertNoCivilResourcesOpened();
  }

  private static async Task ReadOnlyDrawingSaveAsync()
  {
    // Without this check the write would commit in memory and only the save
    // at the very end would fail.
    ResetEnvironment();
    CurrentDocument.IsReadOnly = true;
    var refused = await SendAsync(CreateGuardedWriteRequest("save-into-read-only", "must-not-run", saveDrawing: true));
    AssertError(refused, "CIVIL3D.DRAWING_READ_ONLY");
    AssertNoCivilResourcesOpened();
    Assert(CurrentDatabase.SaveAsCallCount == 0, "a read-only drawing must not be saved");
    Assert(CurrentDatabase.TransactionManager.CommittedCount == 0, "nothing may be committed before the refusal");

    // The same key can be used again after the drawing is reopened for writing.
    ResetEnvironment();
    CurrentDocument.IsReadOnly = true;
    AssertError(
      await SendAsync(CreateIdempotentWriteRequest("read-only-first", "write:read-only", "value", saveDrawing: true)),
      "CIVIL3D.DRAWING_READ_ONLY"
    );
    CurrentDocument.IsReadOnly = false;
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    AssertResult(
      await SendAsync(CreateIdempotentWriteRequest("read-only-second", "write:read-only", "value", saveDrawing: true)),
      "value"
    );
    Assert(CurrentDatabase.SaveAsCallCount == 1, "the writable drawing must be saved once");

    // In-memory edits of a read-only drawing stay possible when no save is asked for.
    ResetEnvironment();
    CurrentDocument.IsReadOnly = true;
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    AssertResult(await SendAsync(CreateGuardedWriteRequest("memory-only", "memory-only")), "memory-only");
    Assert(CurrentDatabase.TransactionManager.CommittedCount == 1, "a write without save must still commit");
    Assert(CurrentDatabase.SaveAsCallCount == 0, "no save was requested");
  }

  private static string CreateSafetyWriteRequest(
    string id,
    string code,
    string path,
    Action<JsonObject> configure)
  {
    var request = JsonNode.Parse(CreateRequest(
      id,
      readOnly: false,
      includeExpectedDrawing: true,
      expectedDrawing: Guard(path, ActualFingerprint),
      code: code
    ))!.AsObject();
    configure(request["params"]!.AsObject());
    return request.ToJsonString();
  }

  private static async Task SaveSettleAsync()
  {
    ClearSafetyFiles();
    var drawingPath = CreateTestDrawingFile("Settle.dwg");
    var settleOn = new CivilExecution.SaveSettleOptions(3, TimeSpan.Zero);

    // Sends one saved write; every save of the drawing runs onSave(saveNumber).
    async Task<JsonObject> SavedWrite(string id, Action<int> onSave, bool saveDrawing = true)
    {
      ResetEnvironment(actualPath: drawingPath);
      CivilExecution.SaveSettleOverrideForTests = settleOn;
      RoslynExecutor.Handler = (code, _) =>
      {
        Application.DbMod = 1;
        return Task.FromResult<object?>(code);
      };
      var saves = 0;
      CurrentDatabase.BeforeSaveAs = () => onSave(++saves);
      return JsonNode.Parse(await SendAsync(CreateRequest(
        id,
        readOnly: false,
        includeExpectedDrawing: true,
        expectedDrawing: Guard(drawingPath, ActualFingerprint),
        code: id,
        saveDrawing: saveDrawing)))!.AsObject();
    }

    // Civil 3D marks the drawing modified again after the first save; the
    // second save leaves it clean.
    ClearSafetyFiles();
    drawingPath = CreateTestDrawingFile("Settle.dwg");
    var remarked = await SavedWrite("settle-remarked", save => Application.DbMod = save == 1 ? 1 : 0);
    Assert(remarked["result"]?.GetValue<string>() == "settle-remarked" && remarked["error"] == null,
      "a settled save is still a plain successful write");
    var receipt = remarked["receipt"]!.AsObject();
    var settle = receipt["saveSettle"]!.AsObject();
    Assert(CurrentDatabase.SaveAsCallCount == 2, $"one extra save expected, got {CurrentDatabase.SaveAsCallCount - 1}");
    Assert(receipt["saved"]?.GetValue<bool>() == true && receipt["dbmodAfter"]?.GetValue<int>() == 0,
      "the receipt reports the final, clean state");
    Assert(settle["clean"]?.GetValue<bool>() == true && settle["checks"]?.GetValue<int>() == 2
      && settle["extraSaves"]?.GetValue<int>() == 1 && settle["dbmodAfterFirstSave"]?.GetValue<int>() == 1
      && settle["stopped"] == null,
      $"the receipt says how the save settled, got: {settle.ToJsonString()}");
    Assert(_modalHost == null || CurrentDocument.LastQueuedCommand == ModalCommandAdmission.ReadCommandName,
      "the extra save changes no object, so it runs under the command without an Undo step");
    var line = JsonNode.Parse(ReadJournalLines().Single())!.AsObject();
    Assert(line["extraSaves"]?.GetValue<int>() == 1 && line["settledClean"]?.GetValue<bool>() == true
      && line["dbmodAfter"]?.GetValue<int>() == 0,
      "the journal line has the final state and the extra saves");
    AssertCleanStatus();

    // Clean at the first look: no extra save.
    ClearSafetyFiles();
    drawingPath = CreateTestDrawingFile("Settle.dwg");
    var clean = await SavedWrite("settle-clean", _ => Application.DbMod = 0);
    settle = clean["receipt"]!["saveSettle"]!.AsObject();
    Assert(CurrentDatabase.SaveAsCallCount == 1 && settle["clean"]?.GetValue<bool>() == true
      && settle["checks"]?.GetValue<int>() == 1 && settle["extraSaves"]?.GetValue<int>() == 0,
      $"a drawing that stays clean is saved once, got: {settle.ToJsonString()}");

    // Never clean: three extra saves, then the receipt says it is still marked.
    ClearSafetyFiles();
    drawingPath = CreateTestDrawingFile("Settle.dwg");
    var stubborn = await SavedWrite("settle-stubborn", _ => Application.DbMod = 1);
    receipt = stubborn["receipt"]!.AsObject();
    settle = receipt["saveSettle"]!.AsObject();
    Assert(stubborn["error"] == null && CurrentDatabase.SaveAsCallCount == 4,
      $"at most three extra saves, and the write stays successful; saves: {CurrentDatabase.SaveAsCallCount}");
    Assert(settle["clean"]?.GetValue<bool>() == false && settle["checks"]?.GetValue<int>() == 4
      && settle["stopped"]?.GetValue<string>() == "extraSaveLimitReached"
      && receipt["dbmodAfter"]?.GetValue<int>() == 1,
      $"the receipt says the drawing did not stay clean, got: {settle.ToJsonString()}");

    // A failing extra save does not turn the saved write into an error.
    ClearSafetyFiles();
    drawingPath = CreateTestDrawingFile("Settle.dwg");
    var failing = await SavedWrite("settle-failing", save =>
    {
      Application.DbMod = 1;
      if (save == 2) throw new InvalidOperationException("file locked");
    });
    receipt = failing["receipt"]!.AsObject();
    settle = receipt["saveSettle"]!.AsObject();
    Assert(failing["error"] == null && receipt["saved"]?.GetValue<bool>() == true
      && settle["stopped"]?.GetValue<string>() == "extraSaveFailed"
      && settle["saveError"]?.GetValue<string>() == "file locked"
      && settle["extraSaves"]?.GetValue<int>() == 0 && receipt["dbmodAfter"]?.GetValue<int>() == 1,
      $"a failed extra save is reported and stops the settle, got: {settle.ToJsonString()}");

    // The user switched to another drawing: that one is never saved.
    ClearSafetyFiles();
    drawingPath = CreateTestDrawingFile("Settle.dwg");
    var other = new Document(new Database { Filename = CreateTestDrawingFile("Other.dwg"), FingerprintGuid = Guid.NewGuid().ToString("B") });
    Document? written = null;
    var switched = await SavedWrite("settle-switched", _ =>
    {
      Application.DbMod = 1;
      written = CurrentDocument;
      Application.DocumentManager.MdiActiveDocument = other;
      _modalHost?.Attach(other);
    });
    settle = switched["receipt"]!["saveSettle"]!.AsObject();
    Assert(written!.Database.SaveAsCallCount == 1 && other.Database.SaveAsCallCount == 0,
      "only the written drawing was saved, and only once");
    Assert(settle["stopped"]?.GetValue<string>() == "activeDrawingChanged" && settle["extraSaves"]?.GetValue<int>() == 0,
      $"the receipt says the active drawing changed, got: {settle.ToJsonString()}");
    Application.DocumentManager.MdiActiveDocument = written;

    // Without saveDrawing nothing is settled.
    ClearSafetyFiles();
    drawingPath = CreateTestDrawingFile("Settle.dwg");
    var unsaved = await SavedWrite("settle-unsaved", _ => { }, saveDrawing: false);
    Assert(unsaved["receipt"]!["saveSettle"] == null && CurrentDatabase.SaveAsCallCount == 0,
      "a write without saveDrawing is not saved afterwards either");
    AssertCleanStatus();
  }

  private static async Task ApiNotesReplyAsync()
  {
    ClearSafetyFiles();
    var drawingPath = CreateTestDrawingFile("Notes.dwg");
    var note = new ApiNote("bounded-volumes-raw", "Autodesk.Civil.DatabaseServices.Surface.GetBoundedVolumes", 3,
      "live", "raw values", null);

    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.NoteHandler = code => code.Contains("noted", StringComparison.Ordinal) ? new[] { note } : Array.Empty<ApiNote>();
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    var query = JsonNode.Parse(await SendAsync(CreateRequest("notes-query", readOnly: true, code: "noted-query")))!.AsObject();
    var notes = query["apiNotes"]?.AsArray();
    Assert(query["result"]?.GetValue<string>() == "noted-query" && notes?.Count == 1,
      "a query reply carries its notes next to the result, which keeps its shape");
    Assert(notes![0]!["id"]?.GetValue<string>() == "bounded-volumes-raw"
      && notes[0]!["member"]?.GetValue<string>() == "Autodesk.Civil.DatabaseServices.Surface.GetBoundedVolumes"
      && notes[0]!["line"]?.GetValue<int>() == 3 && notes[0]!["source"]?.GetValue<string>() == "live"
      && notes[0]!["note"]?.GetValue<string>() == "raw values" && notes[0]!.AsObject().ContainsKey("guideTopic"),
      $"a note names its member, line, source and text, got: {notes.ToJsonString()}");

    var plain = JsonNode.Parse(await SendAsync(CreateRequest("notes-none", readOnly: true, code: "plain")))!.AsObject();
    Assert(!plain.ContainsKey("apiNotes"), "a script without noted members gets no notes block");

    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.NoteHandler = _ => new[] { note };
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    var write = JsonNode.Parse(await SendAsync(CreateRequest("notes-write", readOnly: false,
      includeExpectedDrawing: true, expectedDrawing: Guard(drawingPath, ActualFingerprint), code: "noted-write")))!.AsObject();
    Assert(write["apiNotes"]?.AsArray().Count == 1 && write["receipt"] != null,
      "a write reply carries notes and receipt side by side");

    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.NoteHandler = _ => new[] { note };
    RoslynExecutor.Handler = (_, _) => throw new InvalidOperationException("eNotOpenForWrite");
    var failed = JsonNode.Parse(await SendAsync(CreateRequest("notes-failed", readOnly: true, code: "noted-failure")))!.AsObject();
    Assert(failed["error"] != null && failed["apiNotes"]?.AsArray().Count == 1,
      "a failed script still gets its notes: the failure is often what the note is about");
    AssertCleanStatus();
  }

  private static string CreateDrawingFileRequest(string id, JsonNode? drawingFile, bool readOnly = true, string code = "side")
  {
    var request = JsonNode.Parse(CreateRequest(id, readOnly: readOnly, code: code))!.AsObject();
    request["params"]!.AsObject()["drawingFile"] = drawingFile?.DeepClone();
    return request.ToJsonString();
  }

  private static async Task DrawingFileReadAsync()
  {
    ClearSafetyFiles();
    var sidePath = CreateTestDrawingFile("Side.dwg");
    ResetEnvironment();
    ScriptContext? seen = null;
    RoslynExecutor.Handler = (_, context) =>
    {
      seen = context;
      return Task.FromResult<object?>($"{context.Database.Filename}|{context.DrawingFile}");
    };

    var read = JsonNode.Parse(await SendAsync(CreateDrawingFileRequest("side-read", sidePath)))!.AsObject();
    Assert(read["result"]?.GetValue<string>() == $"{sidePath}|{sidePath}",
      $"the script's Database is the file's own database, got: {read.ToJsonString()}");
    var info = read["drawingFile"]?.AsObject();
    Assert(info?["path"]?.GetValue<string>() == sidePath
      && info["fingerprintGuid"]?.GetValue<string>() == "side-fingerprint"
      && info["state"]?.GetValue<string>().StartsWith("saved file", StringComparison.Ordinal) == true
      && info.ContainsKey("openInThisCivil") && info["openInThisCivil"] == null,
      $"the reply names the file it read, as it was read, got: {info?.ToJsonString()}");
    Assert(!read.ContainsKey("receipt"), "a read has no receipt");
    Assert(SideDrawing.OpenCount == 1 && SideDrawing.Last?.Disposed == true,
      "the file is read once and closed again before the reply");
    Assert(ReferenceEquals(seen!.Transaction, SideDrawing.Last!.Transaction)
      && ReferenceEquals(seen.CivilDoc, SideDrawing.Last.CivilDocument),
      "Transaction and CivilDoc belong to the file's database too");
    Assert(CurrentDatabase.TransactionManager.CommittedCount == 0, "nothing is committed in the active drawing");
    foreach (var (member, access) in new (string, Action)[]
    {
      ("Document", () => _ = seen.Document),
      ("Editor", () => _ = seen.Editor),
    })
    {
      try
      {
        access();
        Assert(false, $"{member} must not be reachable when the call reads a file");
      }
      catch (InvalidOperationException ex)
      {
        Assert(ex.Message.Contains("drawingFile", StringComparison.Ordinal), $"{member} names the reason");
      }
    }
    try
    {
      seen.ActivateDrawingAfterCall(sidePath);
      Assert(false, "a read must not ask for a drawing switch");
    }
    catch (InvalidOperationException ex)
    {
      Assert(ex.Message.Contains("civil3d_execute", StringComparison.Ordinal), "the refusal names the write tool");
    }

    // Without drawingFile nothing changes: the active drawing, and no file block.
    ResetEnvironment();
    RoslynExecutor.Handler = (_, context) =>
    {
      seen = context;
      return Task.FromResult<object?>("active");
    };
    var plain = JsonNode.Parse(await SendAsync(CreateRequest("side-plain", readOnly: true)))!.AsObject();
    Assert(plain["result"]?.GetValue<string>() == "active" && !plain.ContainsKey("drawingFile")
      && seen!.DrawingFile == null && ReferenceEquals(seen.Document, CurrentDocument) && SideDrawing.OpenCount == 0,
      "a read without drawingFile works on the active drawing as before");

    // A file that is open in this Civil 3D as well is marked, with what that means.
    ResetEnvironment();
    Application.DocumentManager.OpenDocuments.AddRange(new[]
    {
      CurrentDocument,
      new Document(new Database { Filename = sidePath, FingerprintGuid = "{open}" }),
    });
    ActiveDrawingTracker.Refresh();
    var open = JsonNode.Parse(await SendAsync(CreateDrawingFileRequest("side-open", sidePath)))!.AsObject();
    Assert(open["drawingFile"]?["openInThisCivil"]?.GetValue<bool>() == true
      && open["drawingFile"]?["state"]?.GetValue<string>().Contains("unsaved changes", StringComparison.Ordinal) == true,
      $"a file open in this Civil 3D says that its unsaved changes are not in the read, got: {open.ToJsonString()}");
    ActiveDrawingTracker.Refresh();
    Application.DocumentManager.OpenDocuments.RemoveAt(1);
    ActiveDrawingTracker.Refresh();
    var closed = JsonNode.Parse(await SendAsync(CreateDrawingFileRequest("side-closed", sidePath)))!.AsObject();
    Assert(closed["drawingFile"]?["openInThisCivil"]?.GetValue<bool>() == false,
      "a file that is not open is marked so");

    // Refusals come before anything runs.
    foreach (var (id, value, readOnly) in new (string, JsonNode?, bool)[]
    {
      ("side-write", sidePath, false),
      ("side-relative", "Side.dwg", true),
      ("side-extension", Path.ChangeExtension(sidePath, ".txt"), true),
      ("side-missing", Path.Combine(Path.GetDirectoryName(sidePath)!, "Missing.dwg"), true),
      ("side-number", 5, true),
      ("side-empty", " ", true),
    })
    {
      ResetEnvironment();
      var refused = await SendAsync(CreateDrawingFileRequest(id, value, readOnly));
      AssertError(refused, "CIVIL3D.INVALID_INPUT");
      Assert(RoslynExecutor.CallCount == 0 && SideDrawing.OpenCount == 0 && CurrentDocument.LockCount == 0,
        $"{id}: a refused drawingFile must stop the call before anything runs");
    }
    Assert(JsonNode.Parse(await SendAsync(CreateDrawingFileRequest("side-write-message", sidePath, readOnly: false)))!
      ["error"]!["message"]!.GetValue<string>().Contains("civil3d_query", StringComparison.Ordinal),
      "the write refusal says where drawingFile belongs");

    // A file Civil 3D cannot read stops the call before the script.
    ResetEnvironment();
    SideDrawing.Failure = new JsonRpcDispatchException("CIVIL3D.DRAWING_FILE_UNREADABLE", "not a drawing");
    var unreadable = await SendAsync(CreateDrawingFileRequest("side-unreadable", sidePath));
    AssertError(unreadable, "CIVIL3D.DRAWING_FILE_UNREADABLE");
    Assert(RoslynExecutor.CallCount == 0 && !JsonNode.Parse(unreadable)!.AsObject().ContainsKey("drawingFile"),
      "an unreadable file runs no script and names no file state");

    // A failing script still closes the file, and the error names the file it read.
    ResetEnvironment();
    RoslynExecutor.Handler = (_, _) => throw new InvalidOperationException("script failed");
    var failed = JsonNode.Parse(await SendAsync(CreateDrawingFileRequest("side-failed", sidePath)))!.AsObject();
    Assert(failed["error"] != null && failed["drawingFile"]?["path"]?.GetValue<string>() == sidePath
      && SideDrawing.Last?.Disposed == true,
      "a failed script closes the file and its error says which file was read");
    AssertCleanStatus();
  }

  private static async Task IdleHandoffAsync()
  {
    var handoff = new IdleHandoff<string, string>();

    // Civil 3D becomes idle in time: the work runs once and answers.
    var quick = handoff.SubmitAsync("a", TimeSpan.FromSeconds(5));
    handoff.RunWaiting(request => request + "-done");
    Assert(await quick == "a-done", "work handed to an idle Civil 3D runs and answers");

    // Not idle within the wait: the work is dropped and never runs at a later
    // idle, when the caller no longer holds the operation gate.
    var runs = 0;
    var dropped = await handoff.SubmitAsync("b", TimeSpan.FromMilliseconds(50));
    Assert(dropped == null, "work that never started is dropped when the wait ends");
    handoff.RunWaiting(request =>
    {
      runs++;
      return request;
    });
    Assert(runs == 0, "dropped work never runs later");

    // Started in time but slow: the caller waits past its limit for the end.
    using var started = new ManualResetEventSlim();
    using var release = new ManualResetEventSlim();
    var slow = handoff.SubmitAsync("c", TimeSpan.FromMilliseconds(100));
    var idle = Task.Run(() => handoff.RunWaiting(request =>
    {
      started.Set();
      release.Wait(TimeSpan.FromSeconds(5));
      return request + "-slow";
    }));
    Assert(started.Wait(TimeSpan.FromSeconds(5)), "the slow work starts");
    await Task.Delay(300);
    Assert(!slow.IsCompleted, "work that has started is waited for past the limit");
    release.Set();
    Assert(await slow == "c-slow", "the started work answers with its own result");
    await idle;

    // A failure inside the work reaches the caller.
    var failing = handoff.SubmitAsync("d", TimeSpan.FromSeconds(5));
    handoff.RunWaiting(_ => throw new InvalidOperationException("switch failed"));
    var failure = "";
    try
    {
      await failing;
    }
    catch (InvalidOperationException ex)
    {
      failure = ex.Message;
    }
    Assert(failure == "switch failed", $"the failure reaches the caller, got: '{failure}'");

    // The receipt of a dropped switch says that nothing happened and nothing will.
    var notStarted = DrawingSwitchReport.NotStarted(
      new DrawingSwitchRequest(@"C:\Drawings\Other.dwg", true), TimeSpan.FromSeconds(60)).ToJson();
    Assert(notStarted["done"]?.GetValue<bool>() == false && notStarted["opened"]?.GetValue<bool>() == false
      && notStarted["skipped"]?.GetValue<string>() == DrawingSwitchReport.SkippedNotIdle
      && notStarted["error"]?.GetValue<string>().Contains("nothing is left pending", StringComparison.Ordinal) == true
      && !notStarted.ContainsKey("finished"),
      $"a dropped switch is reported as not done and not pending, got: {notStarted.ToJsonString()}");
  }

  private static async Task DrawingSwitchAfterWriteAsync()
  {
    ClearSafetyFiles();
    var drawingPath = CreateTestDrawingFile("SwitchFrom.dwg");
    var target = Path.Combine(Path.GetDirectoryName(drawingPath)!, "SwitchTo.dwg");
    string Write(string id) => CreateSafetyWriteRequest(id, "switch", drawingPath, _ => { });

    ResetEnvironment(actualPath: drawingPath);
    int? switchesDuringScript = null;
    RoslynExecutor.Handler = (_, context) =>
    {
      context.ActivateDrawingAfterCall(target);
      switchesDuringScript = DrawingSwitch.CallCount;
      return Task.FromResult<object?>("written");
    };
    var switched = JsonNode.Parse(await SendAsync(Write("switch-run")))!.AsObject();
    Assert(switched["result"]?.GetValue<string>() == "written", $"the write answers as usual, got: {switched.ToJsonString()}");
    Assert(switchesDuringScript == 0 && DrawingSwitch.CallCount == 1 && DrawingSwitch.GateHeldDuringSwitch == true,
      "the switch runs once, after the script, while the call still holds the operation gate");
    Assert(CurrentDatabase.TransactionManager.CommittedCount == 1, "the write is committed in the drawing it started on");
    var report = switched["receipt"]?["drawingSwitch"]?.AsObject();
    Assert(report?["requested"]?.GetValue<string>() == target && report["openReadOnly"]?.GetValue<bool>() == true
      && report["done"]?.GetValue<bool>() == true
      && report["opened"]?.GetValue<bool>() == true
      && report["activeDrawing"]?["databaseFilename"]?.GetValue<string>() == target
      && switched["receipt"]?["drawing"]?["databaseFilename"]?.GetValue<string>() == drawingPath,
      $"the receipt names the written drawing and, apart, the one active afterwards, got: {switched["receipt"]?.ToJsonString()}");

    // openReadOnly false is passed on as asked.
    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (_, context) => Task.FromResult<object?>(context.ActivateDrawingAfterCall(target, openReadOnly: false));
    var writable = JsonNode.Parse(await SendAsync(Write("switch-writable")))!.AsObject();
    Assert(DrawingSwitch.LastRequest?.OpenReadOnly == false
      && writable["result"]?.GetValue<string>().Contains("once this call has ended", StringComparison.Ordinal) == true,
      "the request keeps openReadOnly and the script gets a plain answer");

    // A failed switch does not undo the write; the receipt says what went wrong.
    ResetEnvironment(actualPath: drawingPath);
    DrawingSwitch.Handler = request => DrawingSwitchReport.Failed(request, "The drawing is not open and its file does not exist.");
    RoslynExecutor.Handler = (_, context) => Task.FromResult<object?>(context.ActivateDrawingAfterCall(target));
    var failedSwitch = JsonNode.Parse(await SendAsync(Write("switch-failed")))!.AsObject();
    Assert(failedSwitch["result"] != null && failedSwitch["receipt"]?["committed"]?.GetValue<bool>() == true
      && failedSwitch["receipt"]?["drawingSwitch"]?["done"]?.GetValue<bool>() == false
      && failedSwitch["receipt"]?["drawingSwitch"]?["error"]?.GetValue<string>().Contains("does not exist", StringComparison.Ordinal) == true,
      $"a failed switch is reported next to a kept write, got: {failedSwitch.ToJsonString()}");

    // Invalid asks fail the script, so nothing is kept and nothing switches.
    foreach (var (id, ask) in new (string, Action<ScriptContext>)[]
    {
      ("switch-twice", context => { context.ActivateDrawingAfterCall(target); context.ActivateDrawingAfterCall(target); }),
      ("switch-relative", context => context.ActivateDrawingAfterCall("SwitchTo.dwg")),
      ("switch-template", context => context.ActivateDrawingAfterCall(Path.ChangeExtension(target, ".dwt"))),
      ("switch-then-fail", context => { context.ActivateDrawingAfterCall(target); throw new InvalidOperationException("late"); }),
    })
    {
      ResetEnvironment(actualPath: drawingPath);
      RoslynExecutor.Handler = (_, context) =>
      {
        ask(context);
        return Task.FromResult<object?>("must-not-answer");
      };
      var refused = JsonNode.Parse(await SendAsync(Write(id)))!.AsObject();
      Assert(refused["error"] != null && DrawingSwitch.CallCount == 0
        && CurrentDatabase.TransactionManager.CommittedCount == 0,
        $"{id}: a failed script neither commits nor switches");
    }

    // A preview keeps nothing and switches nothing; the receipt says it was skipped.
    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (_, context) => Task.FromResult<object?>(context.ActivateDrawingAfterCall(target));
    var preview = JsonNode.Parse(await SendAsync(CreateSafetyWriteRequest("switch-preview", "switch", drawingPath,
      p => p["preview"] = true)))!.AsObject();
    Assert(DrawingSwitch.CallCount == 0 && preview["receipt"]?["drawingSwitch"]?["skipped"]?.GetValue<string>() == "preview"
      && preview["receipt"]?["drawingSwitch"]?["done"]?.GetValue<bool>() == false,
      $"a preview does not switch, got: {preview["receipt"]?.ToJsonString()}");

    // A write that asks for nothing has no switch in its receipt.
    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    var plain = JsonNode.Parse(await SendAsync(Write("switch-none")))!.AsObject();
    Assert(plain["receipt"] != null && !plain["receipt"]!.AsObject().ContainsKey("drawingSwitch") && DrawingSwitch.CallCount == 0,
      "a write without a switch keeps its receipt shape");
    AssertCleanStatus();
  }

  private static string[] ReadJournalLines()
    => Directory.Exists(JournalDirectory)
      ? Directory.GetFiles(JournalDirectory, "*.jsonl").SelectMany(File.ReadAllLines).ToArray()
      : Array.Empty<string>();

  /// <summary>A small file standing in for a saved drawing, at a path valid on this machine.</summary>
  private static string CreateTestDrawingFile(string name)
  {
    var directory = Path.Combine(SafetyDirectory, "drawings");
    Directory.CreateDirectory(directory);
    var path = Path.Combine(directory, name);
    File.WriteAllText(path, "saved drawing content");
    return path;
  }

  private static void ClearSafetyFiles()
  {
    if (Directory.Exists(SafetyDirectory)) Directory.Delete(SafetyDirectory, recursive: true);
  }

  private static async Task RequireCleanAsync()
  {
    ResetEnvironment();
    Application.DbMod = 5;
    var refused = await SendAsync(CreateSafetyWriteRequest(
      "clean-refused", "must-not-run", ActualPath, p => p["requireClean"] = true));
    AssertError(refused, "CIVIL3D.DRAWING_NOT_CLEAN");
    Assert(JsonNode.Parse(refused)!["error"]!["message"]!.GetValue<string>()
      .Contains("without requireClean", StringComparison.Ordinal),
      "the refusal must name the switch the caller set");
    AssertNoCivilResourcesOpened();
    var refusedReceipt = JsonNode.Parse(refused)!["receipt"]?.AsObject();
    Assert(refusedReceipt?["dbmodBefore"]?.GetValue<int>() == 5 && refusedReceipt["committed"]?.GetValue<bool>() == false,
      "a refusal must still say what state the drawing was found in");

    // The same drawing is written when the caller does not ask for the check.
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    AssertResult(await SendAsync(CreateGuardedWriteRequest("clean-not-asked", "written")), "written");

    ResetEnvironment();
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    AssertResult(
      await SendAsync(CreateSafetyWriteRequest("clean-ok", "clean-ok", ActualPath, p => p["requireClean"] = true)),
      "clean-ok");
    Assert(CurrentDatabase.TransactionManager.CommittedCount == 1, "a clean drawing must be written");

    // The switches belong to writes only, and are validated before anything runs.
    ResetEnvironment();
    foreach (var name in new[] { "requireClean", "backup" })
    {
      var query = JsonNode.Parse(CreateRequest("clean-query", readOnly: true, code: "must-not-run"))!.AsObject();
      query["params"]!.AsObject()[name] = true;
      AssertError(await SendAsync(query.ToJsonString()), "CIVIL3D.INVALID_INPUT");
    }
    AssertError(
      await SendAsync(CreateSafetyWriteRequest("clean-text", "must-not-run", ActualPath, p => p["requireClean"] = "yes")),
      "CIVIL3D.INVALID_INPUT");
    AssertNoCivilResourcesOpened();
  }

  private static async Task CachedCleanStatusAsync()
  {
    // X4 on 20428f9 observed a clean snapshot and then DBMOD 1 on entry to
    // the next script. Model the two observations without assuming a cause.
    ClearSafetyFiles();
    var path = CreateTestDrawingFile("Reactivated.dwg");
    foreach (var guard in new[] { "requireClean", "backup" })
    {
      ResetEnvironment(actualPath: path);
      ActiveDrawingTracker.Refresh();
      Application.DbMod = 1;
      var snapshot = (await GetHealthAsync())["activeDrawing"];
      Assert(snapshot?["databaseFilename"]?.GetValue<string>() == path
        && snapshot["dbmod"]?.GetValue<int>() == 0, "health still reports the last clean observation");

      var reply = await SendAsync(CreateSafetyWriteRequest("cached-" + guard, "must-not-run", path, p =>
      {
        p[guard] = true;
        p["saveDrawing"] = true;
      }));
      AssertError(reply, "CIVIL3D.DRAWING_NOT_CLEAN");
      AssertNoCivilResourcesOpened();
      var receipt = JsonNode.Parse(reply)!["receipt"];
      Assert(receipt?["dbmodBefore"]?.GetValue<int>() == 1
        && receipt["committed"]?.GetValue<bool>() == false && receipt["saved"]?.GetValue<bool>() == false,
        $"{guard} checks the drawing in the write command");
      Assert(CurrentDatabase.SaveAsCallCount == 0 && DrawingModifiedFlag.SetCount == 0
        && (!Directory.Exists(BackupDirectory) || !Directory.EnumerateFiles(BackupDirectory).Any()),
        "the refused write leaves the drawing and backup folder alone");
      Assert((await GetHealthAsync())["activeDrawing"]?["dbmod"]?.GetValue<int>() == 1,
        "the refusal refreshes status with the modified state");
    }
  }

  private static async Task ViewOnlyChangesAsync()
  {
    Assert(!UnsavedContent.Has(0, true) && !UnsavedContent.Has(0, false) && !UnsavedContent.Has(16, true), "a view in model space is no content");
    Assert(new int?[] { null, -1, 1, 2, 4, 8, 32, 64, 9, 17, 24, 25, 12, 28, 48 }.All(mark => UnsavedContent.Has(mark, true)),
      "every other mark counts, and so does one that is unknown or could not be read");
    Assert(new int?[] { null, 1, 8, 16, 24 }.All(mark => UnsavedContent.Has(mark, false)), "on a sheet a zoom can have changed a viewport");

    // The mark is read in the write command: what status said before does not matter.
    foreach (var guard in new[] { "requireClean", "backup" })
    {
      // The tab is the one of the write's own moment as well: 1 the Model tab, 0 a sheet, null unknown.
      foreach (var (seen, now, tab, runs) in new (int, int, int?, bool)[]
      {
        (0, 0, 1, true), (0, 16, 1, true), (16, 16, 1, true), (0, 0, 0, true), (0, 0, null, true),
        (16, 17, 1, false), (0, 1, 1, false), (0, 2, 1, false), (0, 4, 1, false), (0, 8, 1, false), (0, 32, 1, false),
        (0, 24, 1, false), (0, 64, 1, false), (16, 16, 0, false), (0, 24, 0, false), (16, 16, null, false),
      })
      {
        ClearSafetyFiles();
        var path = CreateTestDrawingFile("View.dwg");
        ResetEnvironment(actualPath: path);
        Application.DbMod = seen;
        ActiveDrawingTracker.Refresh();
        Application.DbMod = now;
        Application.TileMode = tab;
        RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
        var reply = await SendAsync(CreateSafetyWriteRequest($"view-{guard}-{now}-{tab}", "written", path, p => p[guard] = true));
        var receipt = JsonNode.Parse(reply)!["receipt"]!;
        Assert(receipt["dbmodBefore"]?.GetValue<int>() == now, "the receipt names the mark the write was let through with");
        if (runs)
        {
          AssertResult(reply, "written");
          Assert((receipt["backupPath"] != null) == (guard == "backup"), "a backup is still made when it was asked for");
          continue;
        }
        AssertError(reply, "CIVIL3D.DRAWING_NOT_CLEAN");
        AssertNoCivilResourcesOpened();
        Assert(!Directory.Exists(BackupDirectory) || !Directory.EnumerateFiles(BackupDirectory).Any(), "a refused write makes no backup");
      }
    }

    // A preview and a failed script put the mark back as it was, so the real write is let through.
    var drawingPath = CreateTestDrawingFile("View.dwg");
    foreach (var fails in new[] { false, true })
    {
      ResetEnvironment(actualPath: drawingPath);
      Application.DbMod = 16;
      RoslynExecutor.Handler = (code, _) =>
      {
        Application.DbMod = 17;
        return fails ? throw new InvalidOperationException("script failed") : Task.FromResult<object?>(code);
      };
      var tried = JsonNode.Parse(await SendAsync(CreateSafetyWriteRequest($"view-tried-{fails}", "tried", drawingPath, p =>
      {
        p["requireClean"] = true;
        if (!fails) p["preview"] = true;
      })))!["receipt"]!;
      Assert(tried["dbmodBefore"]?.GetValue<int>() == 16 && tried["dbmodAfter"]?.GetValue<int>() == 16
        && DrawingModifiedFlag.SetCount == 1, $"the mark is the view again, got: {tried.ToJsonString()}");
      RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
      AssertResult(await SendAsync(CreateSafetyWriteRequest($"view-real-{fails}", "real", drawingPath, p => p["requireClean"] = true)), "real");
    }

    // On a sheet the view may be content, so a preview that kept nothing takes no mark off.
    ResetEnvironment(actualPath: drawingPath);
    (Application.DbMod, Application.TileMode) = (16, 0);
    RoslynExecutor.Handler = (code, _) =>
    {
      Application.DbMod = 17;
      return Task.FromResult<object?>(code);
    };
    var onSheet = JsonNode.Parse(await SendAsync(CreateSafetyWriteRequest("view-sheet", "tried", drawingPath, p => p["preview"] = true)))!["receipt"]!;
    Assert(onSheet["dbmodBefore"]?.GetValue<int>() == 16 && onSheet["dbmodAfter"]?.GetValue<int>() == 17 && DrawingModifiedFlag.SetCount == 0,
      $"the mark stays, got: {onSheet.ToJsonString()}");

    // A zoom after the save is no reason to write the file again, except on a sheet.
    foreach (var (tab, saves) in new[] { (1, 1), (0, 4) })
    {
      const int mark = 16;
      ResetEnvironment(actualPath: drawingPath);
      Application.TileMode = tab;
      CivilExecution.SaveSettleOverrideForTests = new CivilExecution.SaveSettleOptions(3, TimeSpan.Zero);
      RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
      CurrentDatabase.BeforeSaveAs = () => Application.DbMod = mark;
      var saved = JsonNode.Parse(await SendAsync(CreateSafetyWriteRequest($"view-saved-{tab}", "saved", drawingPath,
        p => p["saveDrawing"] = true)))!["receipt"]!;
      Assert(CurrentDatabase.SaveAsCallCount == saves && saved["saved"]!.GetValue<bool>() && saved["dbmodAfter"]?.GetValue<int>() == mark
        && saved["saveSettle"]!["clean"]!.GetValue<bool>() == (tab == 1) && saved["saveSettle"]!["extraSaves"]?.GetValue<int>() == saves - 1,
        $"saved {saves} time(s), got: {saved.ToJsonString()}");
    }
    ResetEnvironment();
  }

  private static async Task BackupBeforeWriteAsync()
  {
    ClearSafetyFiles();
    var drawingDirectory = Path.Combine(SafetyDirectory, "drawings");
    Directory.CreateDirectory(drawingDirectory);
    var drawingPath = Path.Combine(drawingDirectory, "Út terv.dwg");
    File.WriteAllText(drawingPath, "saved drawing content");

    // The copy exists before the script runs, in the configured default folder.
    ResetEnvironment(actualPath: drawingPath);
    string? copySeenByScript = null;
    RoslynExecutor.Handler = (code, _) =>
    {
      copySeenByScript = Directory.Exists(BackupDirectory)
        ? Directory.GetFiles(BackupDirectory).SingleOrDefault()
        : null;
      return Task.FromResult<object?>(code);
    };
    var written = JsonNode.Parse(await SendAsync(CreateSafetyWriteRequest(
      "backup-default", "backup-default", drawingPath, p => p["backup"] = true)))!.AsObject();
    Assert(written["result"]?.GetValue<string>() == "backup-default", "the write must run after the backup");
    var backupPath = written["receipt"]?["backupPath"]?.GetValue<string>();
    Assert(backupPath != null && backupPath == copySeenByScript, "the receipt must name the copy made before the script");
    Assert(Path.GetDirectoryName(backupPath) == BackupDirectory, "the default folder comes from the setting");
    Assert(Path.GetFileName(backupPath)!.StartsWith("Út terv.", StringComparison.Ordinal)
      && backupPath!.EndsWith(".dwg", StringComparison.Ordinal),
      "the copy keeps the drawing name and extension around a time stamp");
    Assert(File.ReadAllText(backupPath!) == "saved drawing content", "the copy must equal the saved file");

    // A second copy in the same second gets its own name; nothing is overwritten.
    var first = DrawingBackup.Create(drawingPath, null, new DateTime(2026, 11, 11, 9, 30, 0));
    var second = DrawingBackup.Create(drawingPath, null, new DateTime(2026, 11, 11, 9, 30, 0));
    Assert(Path.GetFileName(first) == "Út terv.20261111-093000.dwg", "the stamp is fixed-format local time");
    Assert(Path.GetFileName(second) == "Út terv.20261111-093000-2.dwg", "a name that is taken is never reused");

    // A requested folder wins over the setting.
    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    var requestedDirectory = Path.Combine(SafetyDirectory, "requested");
    var requested = JsonNode.Parse(await SendAsync(CreateSafetyWriteRequest(
      "backup-requested", "backup-requested", drawingPath, p =>
      {
        p["backup"] = true;
        p["backupDirectory"] = requestedDirectory;
      })))!.AsObject();
    Assert(Path.GetDirectoryName(requested["receipt"]?["backupPath"]?.GetValue<string>()) == requestedDirectory,
      "backupDirectory must choose the folder of the copy");

    // The copy is taken from the saved file, so unsaved changes refuse it by default.
    ResetEnvironment(actualPath: drawingPath);
    Application.DbMod = 1;
    var copiesBefore = Directory.GetFiles(BackupDirectory).Length;
    var dirtyBackup = await SendAsync(
      CreateSafetyWriteRequest("backup-dirty", "must-not-run", drawingPath, p => p["backup"] = true));
    AssertError(dirtyBackup, "CIVIL3D.DRAWING_NOT_CLEAN");
    var dirtyBackupMessage = JsonNode.Parse(dirtyBackup)!["error"]!["message"]!.GetValue<string>();
    Assert(dirtyBackupMessage.Contains("requireClean: false", StringComparison.Ordinal)
      && !dirtyBackupMessage.Contains("without requireClean", StringComparison.Ordinal),
      "the refusal must name the way out for a caller who only asked for a backup");
    AssertNoCivilResourcesOpened();
    Assert(Directory.GetFiles(BackupDirectory).Length == copiesBefore, "a refused call must not leave a copy");

    // The caller may knowingly take the copy of the last saved state anyway.
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    var knowingly = JsonNode.Parse(await SendAsync(CreateSafetyWriteRequest(
      "backup-dirty-allowed", "backup-dirty-allowed", drawingPath, p =>
      {
        p["backup"] = true;
        p["requireClean"] = false;
      })))!.AsObject();
    Assert(knowingly["receipt"]?["backupPath"] != null && knowingly["receipt"]?["dbmodBefore"]?.GetValue<int>() == 1,
      "an explicit requireClean=false keeps the backup and reports the unsaved state");

    // No file, no backup, no write.
    ResetEnvironment(actualPath: drawingPath, dwgTitled: false);
    AssertError(
      await SendAsync(CreateSafetyWriteRequest("backup-unnamed", "must-not-run", drawingPath, p => p["backup"] = true)),
      "CIVIL3D.SAVE_PATH_REQUIRED");
    AssertNoCivilResourcesOpened();

    var missingPath = Path.Combine(drawingDirectory, "missing.dwg");
    ResetEnvironment(actualPath: missingPath);
    var failed = await SendAsync(CreateSafetyWriteRequest(
      "backup-missing", "must-not-run", missingPath, p => p["backup"] = true));
    AssertError(failed, "CIVIL3D.BACKUP_FAILED");
    AssertNoCivilResourcesOpened();
    Assert(JsonNode.Parse(failed)!["receipt"]?["backupPath"] == null, "a failed copy must not be named");

    ResetEnvironment(actualPath: drawingPath);
    AssertError(
      await SendAsync(CreateSafetyWriteRequest("backup-relative", "must-not-run", drawingPath, p =>
      {
        p["backup"] = true;
        p["backupDirectory"] = "relative-folder";
      })),
      "CIVIL3D.INVALID_INPUT");
    AssertError(
      await SendAsync(CreateSafetyWriteRequest("backup-folder-only", "must-not-run", drawingPath,
        p => p["backupDirectory"] = requestedDirectory)),
      "CIVIL3D.INVALID_INPUT");
    AssertNoCivilResourcesOpened();
  }

  private static async Task BackupReuseAndThinningAsync()
  {
    ClearSafetyFiles();
    var drawingPath = CreateTestDrawingFile("Reuse.dwg");
    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    async Task<JsonObject> BackedUpWriteAsync(string id)
      => JsonNode.Parse(await SendAsync(CreateSafetyWriteRequest(id, id, drawingPath, p => p["backup"] = true)))!
        ["receipt"]!.AsObject();

    // A file that has not changed since its copy is not copied again.
    var first = await BackedUpWriteAsync("reuse-first");
    var firstPath = first["backupPath"]!.GetValue<string>();
    Assert(first["backupReused"]?.GetValue<bool>() == false && File.Exists(firstPath),
      "the first request makes a copy and says it is new");
    var second = await BackedUpWriteAsync("reuse-second");
    Assert(second["backupPath"]?.GetValue<string>() == firstPath && second["backupReused"]?.GetValue<bool>() == true,
      "an unchanged file names its existing copy again");
    Assert(Directory.GetFiles(BackupDirectory).Length == 1, "no second copy of an unchanged file");
    var reusedLine = JsonNode.Parse(ReadJournalLines().Last())!.AsObject();
    Assert(reusedLine["backupPath"]?.GetValue<string>() == firstPath && reusedLine["backupReused"]?.GetValue<bool>() == true,
      "the journal says that the copy was reused");

    // A saved change brings a new copy.
    File.WriteAllText(drawingPath, "saved drawing content after a change");
    var third = await BackedUpWriteAsync("reuse-third");
    var thirdPath = third["backupPath"]!.GetValue<string>();
    Assert(thirdPath != firstPath && third["backupReused"]?.GetValue<bool>() == false
      && File.ReadAllText(thirdPath) == "saved drawing content after a change",
      "a changed file is copied again");
    Assert(third["backupThinning"] == null, "nothing was removed, so the receipt has no thinning block");

    // A copy somebody changed is no longer trusted as the backup.
    File.AppendAllText(thirdPath, "!");
    var fourth = await BackedUpWriteAsync("reuse-fourth");
    Assert(fourth["backupPath"]?.GetValue<string>() != thirdPath && fourth["backupReused"]?.GetValue<bool>() == false,
      "a copy that was changed afterwards is not reused");
    Assert(first.ContainsKey("backupReused") && !JsonNode.Parse(await SendAsync(CreateSafetyWriteRequest(
      "reuse-none", "reuse-none", drawingPath, _ => { })))!["receipt"]!.AsObject().ContainsKey("backupReused"),
      "a write without a backup says nothing about reuse");

    // The rule: the newest copies and the first copy of each recent day stay.
    ClearSafetyFiles();
    drawingPath = CreateTestDrawingFile("Rule.dwg");
    Directory.CreateDirectory(BackupDirectory);
    var byHand = new[]
    {
      Path.Combine(BackupDirectory, "Rule.20261117-070000.dwg"),
      Path.Combine(BackupDirectory, "Rule kézi másolat.dwg"),
    };
    foreach (var path in byHand) File.WriteAllText(path, "made by hand");
    var rule = new DrawingBackup.Settings(
      DrawingBackup.ThinningScope.All, KeepLatest: 2, KeepAllDays: 0, KeepDailyDays: 3, MaxBytes: 0);
    var saves = 0;
    DrawingBackup.Outcome CopyAt(string path, DateTime when, DrawingBackup.Settings settings, string? directory = null)
    {
      // Every copy follows a save: new content and a new file time.
      saves++;
      File.WriteAllText(path, $"saved state {saves.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
      File.SetLastWriteTimeUtc(path, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(saves));
      return DrawingBackup.Ensure(path, directory, when, settings);
    }
    CopyAt(drawingPath, new DateTime(2026, 11, 17, 8, 0, 0), rule);
    var changedLater = CopyAt(drawingPath, new DateTime(2026, 11, 17, 9, 0, 0), rule).Path;
    File.AppendAllText(changedLater, " edited by hand");
    CopyAt(drawingPath, new DateTime(2026, 11, 17, 10, 0, 0), rule);
    CopyAt(drawingPath, new DateTime(2026, 11, 18, 8, 0, 0), rule);
    CopyAt(drawingPath, new DateTime(2026, 11, 18, 9, 0, 0), rule);
    CopyAt(drawingPath, new DateTime(2026, 11, 20, 8, 0, 0), rule);
    var beforeLast = CopyAt(drawingPath, new DateTime(2026, 11, 20, 9, 0, 0), rule);
    var last = CopyAt(drawingPath, new DateTime(2026, 11, 20, 10, 0, 0), rule);
    var remaining = Directory.GetFiles(BackupDirectory).Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal).ToArray();
    var expectedRemaining = new[]
    {
      "Rule kézi másolat.dwg",       // not on the plugin's list
      "Rule.20261117-070000.dwg",    // made by hand with the plugin's name pattern: not on the list either
      "Rule.20261117-090000.dwg",    // on the list, but changed afterwards: left alone
      "Rule.20261118-080000.dwg",    // first copy of a day inside the window
      "Rule.20261120-080000.dwg",    // first copy of the newest day
      "Rule.20261120-090000.dwg",    // one of the newest two
      "Rule.20261120-100000.dwg",    // the newest
    }.OrderBy(name => name, StringComparer.Ordinal).ToArray();
    Assert(remaining.SequenceEqual(expectedRemaining), $"unexpected copies after thinning: {string.Join(", ", remaining)}");
    Assert(beforeLast.Thinning is { RemovedCount: 1, Kept: 3 } removedOne
      && removedOne.Removed.Single() == Path.Combine(BackupDirectory, "Rule.20261118-090000.dwg")
      && removedOne.RemovedBytes > 0,
      "the report names what was removed");
    Assert(last is { Reused: false, Thinning: { RemovedCount: 0, Kept: 4 } }, "the last copy found nothing left to remove");
    Assert(byHand.All(path => File.ReadAllText(path) == "made by hand"), "files the plugin did not make are never touched");

    // A copy rewritten with the same length is no longer the plugin's: its time gave it away.
    ClearSafetyFiles();
    drawingPath = CreateTestDrawingFile("Edited.dwg");
    var onlyNewest = new DrawingBackup.Settings(
      DrawingBackup.ThinningScope.All, KeepLatest: 1, KeepAllDays: 0, KeepDailyDays: 0, MaxBytes: 0);
    CopyAt(drawingPath, new DateTime(2026, 11, 19, 7, 0, 0), onlyNewest);
    var rewritten = CopyAt(drawingPath, new DateTime(2026, 11, 19, 8, 0, 0), onlyNewest).Path;
    var rewrittenTime = File.GetLastWriteTimeUtc(rewritten);
    File.WriteAllText(rewritten, new string('x', (int)new FileInfo(rewritten).Length));
    File.SetLastWriteTimeUtc(rewritten, rewrittenTime.AddSeconds(1));
    Assert(DrawingBackup.Ensure(drawingPath, null, new DateTime(2026, 11, 19, 8, 30, 0), onlyNewest) is { Reused: false },
      "a rewritten copy of the same length is not offered as the backup");
    Assert(File.Exists(rewritten) && Directory.GetFiles(BackupDirectory).Length == 3,
      "and it is not removed either, although the rule keeps only the day's first copy and the newest");

    // When the clock goes back, the copy just made does not sort as the newest; it stays all the same.
    ClearSafetyFiles();
    drawingPath = CreateTestDrawingFile("Clock.dwg");
    var newestThree = new DrawingBackup.Settings(
      DrawingBackup.ThinningScope.All, KeepLatest: 3, KeepAllDays: 0, KeepDailyDays: 14, MaxBytes: 0);
    CopyAt(drawingPath, new DateTime(2026, 10, 25, 1, 0, 0), newestThree);
    foreach (var minute in new[] { 30, 40, 50 }) CopyAt(drawingPath, new DateTime(2026, 10, 25, 2, minute, 0), newestThree);
    var afterClockWentBack = CopyAt(drawingPath, new DateTime(2026, 10, 25, 2, 10, 0), newestThree);
    Assert(File.Exists(afterClockWentBack.Path) && afterClockWentBack.Thinning is { RemovedCount: 0, Kept: 5 },
      "the copy of the write that is about to run is never thinned away");

    // The default rule, without files: the last three days stay whole, an older day keeps its first copy.
    var crowded = Enumerable.Range(0, 27)
      .Select(i => new DrawingBackup.Entry(
        $"copy-{i:00}", "source", 1, DateTime.UtcNow, DateTime.UtcNow, new DateTime(2026, 11, 23, 8, 0, 0).AddMinutes(i)))
      .ToList();
    Assert(DrawingBackup.SelectRemovals(crowded, new DateTime(2026, 11, 25, 23, 0, 0), 3, 3, 0).Count == 0,
      "copies of the last three days all stay");
    var afterThreeDays = DrawingBackup.SelectRemovals(crowded, new DateTime(2026, 11, 26, 0, 30, 0), 3, 3, 0);
    Assert(afterThreeDays.Count == 23
      && !afterThreeDays.Any(entry => entry.Path is "copy-00" or "copy-24" or "copy-25" or "copy-26"),
      "after three days a day keeps its first copy; the newest three stay whatever their age");
    var history = new[] { (Day: 1, Copies: 5), (Day: 10, Copies: 4), (Day: 18, Copies: 3), (Day: 19, Copies: 2), (Day: 20, Copies: 6) }
      .SelectMany(day => Enumerable.Range(0, day.Copies).Select(i => new DrawingBackup.Entry(
        $"day-{day.Day:00}-{i}", "source", 1, DateTime.UtcNow, DateTime.UtcNow, new DateTime(2026, 11, day.Day, 8, i, 0))))
      .ToList();
    var thinned = DrawingBackup.SelectRemovals(history, new DateTime(2026, 11, 20, 18, 0, 0), 3, 3, 0);
    Assert(thinned.Count == 7 && thinned.All(entry => entry.Path.StartsWith("day-01-", StringComparison.Ordinal)
        || entry.Path.StartsWith("day-10-", StringComparison.Ordinal))
      && !thinned.Any(entry => entry.Path is "day-01-0" or "day-10-0"),
      "older days keep one copy each, for good; the last three days keep all");
    Assert(DrawingBackup.SelectRemovals(history, new DateTime(2027, 11, 20, 8, 0, 0), 3, 3, 0).Count == 20 - 5 - 3,
      "a year later every day still has its first copy, next to the newest three");
    Assert(DrawingBackup.SelectRemovals(history, new DateTime(2027, 11, 20, 8, 0, 0), 3, 3, 30).Count == 20 - 3,
      "with a limit on the daily copies only the newest stay after it");

    // "own" thins the plugin's default folder only; "off" removes nothing.
    ClearSafetyFiles();
    drawingPath = CreateTestDrawingFile("Scope.dwg");
    var elsewhere = Path.Combine(SafetyDirectory, "project-archive");
    // With this rule a day keeps its first copy and the newest one.
    var ownOnly = new DrawingBackup.Settings(
      DrawingBackup.ThinningScope.Own, KeepLatest: 1, KeepAllDays: 0, KeepDailyDays: 0, MaxBytes: 0);
    for (var hour = 8; hour <= 10; hour++)
    {
      Assert(CopyAt(drawingPath, new DateTime(2026, 11, 21, hour, 0, 0), ownOnly, elsewhere).Thinning == null,
        "outside the own folder the scope 'own' looks for nothing");
      CopyAt(drawingPath, new DateTime(2026, 11, 21, hour, 30, 0), ownOnly);
    }
    Assert(Directory.GetFiles(elsewhere).Length == 3 && Directory.GetFiles(BackupDirectory).Length == 2,
      "'own' leaves a requested folder alone and thins the default one");
    var off = ownOnly with { Scope = DrawingBackup.ThinningScope.Off };
    CopyAt(drawingPath, new DateTime(2026, 11, 21, 11, 0, 0), off);
    CopyAt(drawingPath, new DateTime(2026, 11, 21, 12, 0, 0), off);
    Assert(Directory.GetFiles(BackupDirectory).Length == 4, "'off' removes nothing");
    var all = ownOnly with { Scope = DrawingBackup.ThinningScope.All };
    Assert(CopyAt(drawingPath, new DateTime(2026, 11, 21, 13, 0, 0), all, elsewhere).Thinning is { RemovedCount: 2, Kept: 2 }
      && Directory.GetFiles(elsewhere).Length == 2,
      "'all' thins the plugin's copies in a requested folder too");

    // The size limit of the own folder lets the oldest copies go, whichever drawing they belong to.
    ClearSafetyFiles();
    var drawingA = CreateTestDrawingFile("LimitA.dwg");
    var drawingB = CreateTestDrawingFile("LimitB.dwg");
    File.WriteAllText(drawingA, "saved state 0");
    var copyBytes = new FileInfo(drawingA).Length;
    var limited = new DrawingBackup.Settings(
      DrawingBackup.ThinningScope.All, KeepLatest: 10, KeepAllDays: 0, KeepDailyDays: 0, MaxBytes: copyBytes * 2 + 1);
    saves = 0;
    var oldestA = CopyAt(drawingA, new DateTime(2026, 11, 22, 8, 0, 0), limited).Path;
    var onlyB = CopyAt(drawingB, new DateTime(2026, 11, 22, 9, 0, 0), limited).Path;
    var newestA = CopyAt(drawingA, new DateTime(2026, 11, 22, 10, 0, 0), limited);
    Assert(!File.Exists(oldestA) && File.Exists(onlyB) && File.Exists(newestA.Path)
      && newestA.Thinning is { RemovedCount: 1 },
      "over the size limit the oldest copy in the own folder goes first");

    // Settings: unreadable values fall back to the defaults, they never widen what is removed.
    try
    {
      Environment.SetEnvironmentVariable(DrawingBackup.KeepLatestEnvironmentVariable, "0");
      Environment.SetEnvironmentVariable(DrawingBackup.KeepDailyDaysEnvironmentVariable, "many");
      Environment.SetEnvironmentVariable(DrawingBackup.KeepAllDaysEnvironmentVariable, "-1");
      Environment.SetEnvironmentVariable(DrawingBackup.MaxMegabytesEnvironmentVariable, "-5");
      Environment.SetEnvironmentVariable(DrawingBackup.ThinningEnvironmentVariable, "own");
      var read = DrawingBackup.Settings.FromEnvironment();
      Assert(read is { Scope: DrawingBackup.ThinningScope.Own, KeepLatest: DrawingBackup.DefaultKeepLatest,
          KeepAllDays: DrawingBackup.DefaultKeepAllDays, KeepDailyDays: DrawingBackup.DefaultKeepDailyDays }
        && read.MaxBytes == DrawingBackup.DefaultMaxMegabytes * 1024L * 1024L,
        "invalid numbers fall back to the defaults");
      Environment.SetEnvironmentVariable(DrawingBackup.ThinningEnvironmentVariable, "off");
      Environment.SetEnvironmentVariable(DrawingBackup.KeepLatestEnvironmentVariable, "5");
      Environment.SetEnvironmentVariable(DrawingBackup.KeepAllDaysEnvironmentVariable, "7");
      Environment.SetEnvironmentVariable(DrawingBackup.KeepDailyDaysEnvironmentVariable, "365");
      Assert(DrawingBackup.Settings.FromEnvironment() is
          { Scope: DrawingBackup.ThinningScope.Off, KeepLatest: 5, KeepAllDays: 7, KeepDailyDays: 365 },
        "valid settings are read");
    }
    finally
    {
      foreach (var name in new[]
      {
        DrawingBackup.KeepLatestEnvironmentVariable, DrawingBackup.KeepAllDaysEnvironmentVariable,
        DrawingBackup.KeepDailyDaysEnvironmentVariable,
        DrawingBackup.MaxMegabytesEnvironmentVariable, DrawingBackup.ThinningEnvironmentVariable,
      })
      {
        Environment.SetEnvironmentVariable(name, null);
      }
    }
    Assert(DrawingBackup.Settings.FromEnvironment() is
      { Scope: DrawingBackup.ThinningScope.All, KeepLatest: 3, KeepAllDays: 3, KeepDailyDays: 0 },
      "the defaults: every folder, newest three, three whole days, then one copy a day without a time limit");
  }

  private static async Task WriteReceiptAsync()
  {
    ClearSafetyFiles();
    var drawingDirectory = Path.Combine(SafetyDirectory, "drawings");
    Directory.CreateDirectory(drawingDirectory);
    var drawingPath = Path.Combine(drawingDirectory, "Receipt.dwg");
    File.WriteAllText(drawingPath, "12345");

    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (code, _) =>
    {
      Application.DbMod = 1;
      return Task.FromResult<object?>(code);
    };
    var saved = JsonNode.Parse(await SendAsync(CreateRequest(
      "receipt-saved",
      readOnly: false,
      includeExpectedDrawing: true,
      expectedDrawing: Guard(drawingPath, ActualFingerprint),
      code: "receipt-saved",
      saveDrawing: true)))!.AsObject();
    Assert(saved["result"]?.GetValue<string>() == "receipt-saved", "the result keeps its own place and shape");
    var receipt = saved["receipt"]?.AsObject();
    Assert(receipt != null, "a write must return a receipt next to the result");
    Assert(receipt!["drawing"]?["databaseFilename"]?.GetValue<string>() == drawingPath
      && receipt["drawing"]?["fingerprintGuid"]?.GetValue<string>() == ActualFingerprint.ToString("B").ToUpperInvariant(),
      "the receipt names the drawing that was written");
    Assert(receipt["dbmodBefore"]?.GetValue<int>() == 0 && receipt["dbmodAfter"]?.GetValue<int>() == 1,
      "the receipt reports the unsaved-changes flag before and after");
    Assert(receipt["committed"]?.GetValue<bool>() == true && receipt["saved"]?.GetValue<bool>() == true,
      "the receipt reports commit and save");
    Assert(receipt["fileBytes"]?.GetValue<long>() == 5 && receipt["fileLastWriteUtc"] != null,
      "the receipt reports the file as it is on disk after the call");
    Assert(receipt["backupPath"] == null, "no backup was asked for");

    // Without saveDrawing the change is in memory only, and the receipt says so.
    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    var memoryOnly = JsonNode.Parse(await SendAsync(CreateRequest(
      "receipt-memory",
      readOnly: false,
      includeExpectedDrawing: true,
      expectedDrawing: Guard(drawingPath, ActualFingerprint),
      code: "receipt-memory")))!["receipt"]?.AsObject();
    Assert(memoryOnly?["committed"]?.GetValue<bool>() == true && memoryOnly["saved"]?.GetValue<bool>() == false,
      "a committed but unsaved write must not claim a save");

    // A failed save keeps the committed fact visible.
    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    CurrentDatabase.SaveAsException = new InvalidOperationException("disk full");
    var saveFailed = await SendAsync(CreateRequest(
      "receipt-save-failed",
      readOnly: false,
      includeExpectedDrawing: true,
      expectedDrawing: Guard(drawingPath, ActualFingerprint),
      code: "receipt-save-failed",
      saveDrawing: true));
    AssertError(saveFailed, "CIVIL3D.SAVE_FAILED");
    var failedReceipt = JsonNode.Parse(saveFailed)!["receipt"]?.AsObject();
    Assert(failedReceipt?["committed"]?.GetValue<bool>() == true && failedReceipt["saved"]?.GetValue<bool>() == false,
      "a save failure must report a committed, unsaved write");

    // A script error rolls back; the receipt says nothing was committed.
    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (_, _) => throw new InvalidOperationException("script failed");
    var scriptFailed = JsonNode.Parse(await SendAsync(CreateRequest(
      "receipt-script-failed",
      readOnly: false,
      includeExpectedDrawing: true,
      expectedDrawing: Guard(drawingPath, ActualFingerprint),
      code: "receipt-script-failed")))!.AsObject();
    Assert(scriptFailed["error"] != null && scriptFailed["receipt"]?["committed"]?.GetValue<bool>() == false,
      "a failed script must report an uncommitted write");

    // Queries change nothing, so they carry no receipt; neither does a call refused before the drawing.
    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    var query = JsonNode.Parse(await SendAsync(CreateRequest("receipt-query", readOnly: true, code: "query")))!.AsObject();
    Assert(query["result"]?.GetValue<string>() == "query" && !query.ContainsKey("receipt"),
      "a query must not carry a receipt");
    var unguarded = JsonNode.Parse(await SendAsync(CreateRequest("receipt-unguarded", readOnly: false)))!.AsObject();
    Assert(unguarded["error"] != null && !unguarded.ContainsKey("receipt"),
      "a write refused before the drawing was looked at has nothing to report");
  }

  private static async Task WriteJournalAsync()
  {
    ClearSafetyFiles();
    ResetEnvironment();
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>("secret-result");
    const string secretCode = "var secret = 42; return secret;";
    AssertResult(
      await SendAsync(CreateSafetyWriteRequest("journal-ok", secretCode, ActualPath, p =>
      {
        p["description"] = "Tengelyek\r\nátnevezése   a 12-es úton";
        p["requireClean"] = true;
      })),
      "secret-result");

    Application.DbMod = 1;
    AssertError(
      await SendAsync(CreateSafetyWriteRequest("journal-refused", secretCode, ActualPath, p => p["requireClean"] = true)),
      "CIVIL3D.DRAWING_NOT_CLEAN");
    Application.DbMod = 0;

    // Queries are not journaled.
    AssertResult(await SendAsync(CreateRequest("journal-query", readOnly: true, code: "query")), "secret-result");

    var lines = ReadJournalLines();
    Assert(lines.Length == 2, $"exactly the two write requests must be journaled, found {lines.Length}");
    var ok = JsonNode.Parse(lines[0])!.AsObject();
    var refused = JsonNode.Parse(lines[1])!.AsObject();
    Assert(ok["ok"]?.GetValue<bool>() == true && ok["errorCode"] == null && ok["committed"]?.GetValue<bool>() == true,
      "a successful write is journaled as committed");
    Assert(ok["description"]?.GetValue<string>() == "Tengelyek átnevezése a 12-es úton",
      "the description is kept as one readable line");
    Assert(ok["drawing"]?.GetValue<string>() == ActualPath && ok["instanceId"]?.GetValue<string>() == PluginRuntime.InstanceId,
      "the line names the drawing and the Civil 3D session");
    Assert(ok["codeBytes"]?.GetValue<int>() == secretCode.Length
      && ok["codeSha256"]?.GetValue<string>() == Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(secretCode))).ToLowerInvariant(),
      "the code is identified by size and hash");
    Assert(ok["timeUtc"] != null && ok["durationMs"] != null && ok["pluginCommit"]?.GetValue<string>() == BuildInfo.Commit,
      "the line carries time, duration and plugin build");
    Assert(refused["ok"]?.GetValue<bool>() == false
      && refused["errorCode"]?.GetValue<string>() == "CIVIL3D.DRAWING_NOT_CLEAN"
      && refused["committed"]?.GetValue<bool>() == false
      && refused["dbmodBefore"]?.GetValue<int>() == 1,
      "a refused write is journaled with its reason");
    Assert(lines.All(line => !line.Contains("secret", StringComparison.Ordinal)),
      "the journal must hold neither the code nor the result");

    // A journal that cannot be written never changes the answer of the write.
    var blocked = Path.Combine(SafetyDirectory, "blocked");
    File.WriteAllText(blocked, "a file where the folder should be");
    Environment.SetEnvironmentVariable(WriteJournal.DirectoryEnvironmentVariable, blocked);
    try
    {
      AssertResult(await SendAsync(CreateGuardedWriteRequest("journal-blocked", "code")), "secret-result");
    }
    finally
    {
      Environment.SetEnvironmentVariable(WriteJournal.DirectoryEnvironmentVariable, JournalDirectory);
    }
  }

  private static async Task ChangeListReceiptAsync()
  {
    ClearSafetyFiles();
    // A path that is valid on the machine running the test, as in the receipt test.
    var drawingPath = CreateTestDrawingFile("Changes.dwg");
    string Write(string id, string code) => CreateSafetyWriteRequest(id, code, drawingPath, _ => { });
    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    DrawingChangeTracker.Changes = list =>
    {
      list.Add(ChangeKind.Added, new ChangedObject("Alignment", "2F3A", "Tengely-1", "C-ROAD"));
      list.Add(ChangeKind.Added, new ChangedObject("Polyline", "2F3B", null, "0"));
      list.Add(ChangeKind.Modified, new ChangedObject("Profile", "1C02", "Hossz-szelvény"));
      list.AddContainer("BlockTableRecord");
    };
    var written = JsonNode.Parse(await SendAsync(Write("changes-write", "changes-write")))!.AsObject();
    Assert(written["result"]?.GetValue<string>() == "changes-write", "the result keeps its own place");
    var receipt = written["receipt"]!.AsObject();
    Assert(receipt["preview"]?.GetValue<bool>() == false && receipt["committed"]?.GetValue<bool>() == true,
      "an ordinary write is committed and is no preview");
    var changes = receipt["changes"]!.AsObject();
    Assert(changes["added"]!["count"]!.GetValue<int>() == 2
      && changes["added"]!["items"]![0]!["name"]!.GetValue<string>() == "Tengely-1"
      && changes["added"]!["items"]![0]!["handle"]!.GetValue<string>() == "2F3A"
      && changes["modified"]!["byType"]!["Profile"]!.GetValue<int>() == 1
      && changes["erased"]!["count"]!.GetValue<int>() == 0
      && changes["containers"]!["BlockTableRecord"]!.GetValue<int>() == 1
      && changes["complete"]!.GetValue<bool>(),
      "the receipt lists the added, modified and erased objects");
    Assert(DrawingChangeTracker.StartCount == 1 && DrawingChangeTracker.DisposeCount == 1,
      "one tracker per write, always released");
    Assert(DrawingChangeTracker.LastItemLimit == ChangeList.DefaultItemLimit
      && DrawingChangeTracker.LastPreview == false && DrawingChangeTracker.LastCommitted == true,
      "the tracker is told how the write went");
    Assert(DrawingChangeTracker.ActiveTransactionsAtCapture == 1 && DrawingChangeTracker.ActiveTransactionsAtFinish == 0,
      "the script's flags are read inside its transaction, the drawing is read back after it closed");
    var line = JsonNode.Parse(ReadJournalLines().Single())!.AsObject();
    Assert(line["added"]?.GetValue<int>() == 2 && line["modified"]?.GetValue<int>() == 1
      && line["erased"]?.GetValue<int>() == 0 && line["preview"]?.GetValue<bool>() == false,
      "the journal keeps the three counts");
    Assert(!ReadJournalLines().Single().Contains("Tengely", StringComparison.Ordinal),
      "the journal holds counts only, no object names");

    // changeItems sizes the list; a value outside the range is refused before anything runs.
    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    DrawingChangeTracker.Changes = list =>
    {
      for (var index = 0; index < 5; index++) list.Add(ChangeKind.Added, new ChangedObject("Line", $"A{index}"));
    };
    var limited = JsonNode.Parse(await SendAsync(CreateSafetyWriteRequest(
      "changes-limit", "changes-limit", drawingPath, p => p["changeItems"] = 2)))!["receipt"]!["changes"]!["added"]!.AsObject();
    Assert(DrawingChangeTracker.LastItemLimit == 2 && limited["items"]!.AsArray().Count == 2
      && limited["more"]!.GetValue<int>() == 3,
      "changeItems bounds the listed objects");
    ResetEnvironment(actualPath: drawingPath);
    foreach (var invalid in new JsonNode[] { -1, 101, "many", 2.5 })
    {
      AssertError(
        await SendAsync(CreateSafetyWriteRequest("changes-bad-limit", "must-not-run", drawingPath, p => p["changeItems"] = invalid)),
        "CIVIL3D.INVALID_INPUT");
    }
    var queryWithLimit = JsonNode.Parse(CreateRequest("changes-query", readOnly: true, code: "must-not-run"))!.AsObject();
    queryWithLimit["params"]!.AsObject()["changeItems"] = 3;
    AssertError(await SendAsync(queryWithLimit.ToJsonString()), "CIVIL3D.INVALID_INPUT");
    AssertNoCivilResourcesOpened();

    // A query is not tracked and has no receipt.
    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    AssertResult(await SendAsync(CreateRequest("changes-plain-query", readOnly: true, code: "query")), "query");
    Assert(DrawingChangeTracker.StartCount == 0, "a query is not tracked");

    // A failed script has no change list: nothing was committed. The receipt
    // still says whether anything was left behind, checked after the
    // transaction was gone. AutoCAD marks the drawing as modified although
    // nothing was kept; on a drawing that was clean the mark is taken off.
    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (_, _) =>
    {
      Application.DbMod = 1;
      throw new InvalidOperationException("script failed");
    };
    var failed = JsonNode.Parse(await SendAsync(Write("changes-failed", "changes-failed")))!.AsObject();
    var failedChanges = failed["receipt"]?["changes"]?.AsObject();
    Assert(failed["error"] != null && failed["receipt"]?["committed"]?.GetValue<bool>() == false
      && failedChanges != null && failedChanges["available"]!.GetValue<bool>() == false
      && failedChanges["rolledBack"]!.GetValue<bool>() && failedChanges.Count == 3,
      "a rolled back write reports no changes, only that nothing was left behind");
    Assert(DrawingChangeTracker.FailedCount == 1 && DrawingChangeTracker.ActiveTransactionsAtFinish == 0,
      "what a failed script left behind is checked after its transaction is gone");
    Assert(DrawingChangeTracker.DisposeCount == 1, "the tracker is released after a failure as well");
    Assert(DrawingModifiedFlag.SetCount == 1 && failed["receipt"]?["dbmodBefore"]?.GetValue<int>() == 0
      && failed["receipt"]?["dbmodAfter"]?.GetValue<int>() == 0,
      "a failed write that kept nothing leaves a clean drawing clean");

    // Something stayed behind: it is reported and the drawing stays marked.
    ResetEnvironment(actualPath: drawingPath);
    DrawingChangeTracker.LeftAfterFailure = 2;
    RoslynExecutor.Handler = (_, _) =>
    {
      Application.DbMod = 1;
      throw new InvalidOperationException("script failed");
    };
    var leftBehind = JsonNode.Parse(await SendAsync(Write("changes-left", "changes-left")))!["receipt"]!.AsObject();
    Assert(leftBehind["changes"]!["rolledBack"]!.GetValue<bool>() == false
      && leftBehind["changes"]!["leftBehind"]!.GetValue<int>() == 2
      && DrawingModifiedFlag.SetCount == 0 && leftBehind["dbmodAfter"]?.GetValue<int>() == 1,
      "objects a failed script left behind are reported and the drawing stays marked as modified");

    // A failed commit is reported the same way, but the drawing stays marked
    // as modified: a commit that broke off half way is not trusted.
    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (code, _) =>
    {
      Application.DbMod = 1;
      return Task.FromResult<object?>(code);
    };
    CurrentDatabase.TransactionManager.CommitException = new InvalidOperationException("commit failed");
    var commitFailed = JsonNode.Parse(await SendAsync(Write("changes-commit-failed", "x")))!.AsObject();
    Assert(commitFailed["error"] != null
      && commitFailed["receipt"]!["changes"]!["available"]!.GetValue<bool>() == false
      && commitFailed["receipt"]!["changes"]!["rolledBack"] == null
      && DrawingChangeTracker.DisposeCount == 1,
      "a failed commit reports no changes and releases the tracker");
    Assert(DrawingModifiedFlag.SetCount == 0 && commitFailed["receipt"]!["dbmodAfter"]?.GetValue<int>() == 1,
      "after a failed commit the drawing stays marked as modified");

    // A committed write is never marked clean again.
    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (code, _) =>
    {
      Application.DbMod = 1;
      return Task.FromResult<object?>(code);
    };
    var kept = JsonNode.Parse(await SendAsync(Write("changes-kept", "kept")))!["receipt"]!.AsObject();
    Assert(kept["committed"]?.GetValue<bool>() == true && DrawingModifiedFlag.SetCount == 0
      && kept["dbmodAfter"]?.GetValue<int>() == 1,
      "a committed write leaves the drawing marked as modified");

    // The list is an extra: when it cannot be made, the write still succeeds.
    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    DrawingChangeTracker.FailToStart = true;
    var untracked = JsonNode.Parse(await SendAsync(Write("changes-untracked", "untracked")))!.AsObject();
    Assert(untracked["result"]?.GetValue<string>() == "untracked"
      && untracked["receipt"]?["committed"]?.GetValue<bool>() == true
      && !untracked["receipt"]!.AsObject().ContainsKey("changes"),
      "a write without a tracker is committed and simply has no change list");
    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    Assert(CurrentDatabase.TransactionManager.CommittedCount == 0, "fresh drawing");
  }

  private static async Task PreviewKeepsNothingAsync()
  {
    ClearSafetyFiles();
    var drawingDirectory = Path.Combine(SafetyDirectory, "drawings");
    Directory.CreateDirectory(drawingDirectory);
    var drawingPath = Path.Combine(drawingDirectory, "Preview.dwg");
    File.WriteAllText(drawingPath, "saved drawing content");

    // The full call a real write would use, with preview switched on.
    // AutoCAD marks the drawing as modified as soon as the script touches it,
    // also when the transaction is abandoned afterwards.
    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (code, _) =>
    {
      Application.DbMod = 1;
      return Task.FromResult<object?>(code);
    };
    DrawingChangeTracker.Changes = list =>
    {
      list.Add(ChangeKind.Added, new ChangedObject("Corridor", "5001", "Korridor-1"));
      list.Add(ChangeKind.Erased, new ChangedObject("Polyline", "0A11", null, "0"));
    };
    string Preview(string id, bool preview) => CreateSafetyWriteRequest(id, "preview-code", drawingPath, p =>
    {
      if (preview) p["preview"] = true;
      p["saveDrawing"] = true;
      p["backup"] = true;
      p["idempotencyKey"] = "preview-key-1";
      p["description"] = "Korridor létrehozása";
    });
    var previewed = JsonNode.Parse(await SendAsync(Preview("preview-run", preview: true)))!.AsObject();
    Assert(previewed["result"]?.GetValue<string>() == "preview-code", "the script runs and its result comes back");
    Assert(RoslynExecutor.CallCount == 1, "a preview runs the script once");
    Assert(CurrentDatabase.TransactionManager.StartedCount == 1
      && CurrentDatabase.TransactionManager.CommittedCount == 0
      && CurrentDatabase.TransactionManager.ActiveCount == 0,
      "a preview opens a transaction and never commits it");
    Assert(CurrentDatabase.SaveAsCallCount == 0, "a preview never saves");
    Assert(_modalHost == null || CurrentDocument.LastQueuedCommand == ModalCommandAdmission.CommandName,
      "a preview changes objects before it takes them back, so it runs under the write command");
    Assert(!Directory.Exists(BackupDirectory) || Directory.GetFiles(BackupDirectory).Length == 0,
      "a preview makes no backup copy");
    var receipt = previewed["receipt"]!.AsObject();
    Assert(RoslynExecutor.LastPreview == true, "a preview reaches the executor as a preview, for the write guard");
    Assert(receipt["preview"]?.GetValue<bool>() == true
      && receipt["committed"]?.GetValue<bool>() == false
      && receipt["saved"]?.GetValue<bool>() == false
      && receipt["backupPath"] == null,
      "the receipt says that nothing was kept");
    var changes = receipt["changes"]!.AsObject();
    Assert(changes["added"]!["items"]![0]!["name"]!.GetValue<string>() == "Korridor-1"
      && changes["erased"]!["count"]!.GetValue<int>() == 1
      && changes["rolledBack"]!.GetValue<bool>()
      && !changes["complete"]!.GetValue<bool>(),
      "the receipt lists what the write would change and that it was taken back");
    Assert(DrawingChangeTracker.LastPreview == true && DrawingChangeTracker.LastCommitted == false
      && DrawingChangeTracker.ActiveTransactionsAtCapture == 1 && DrawingChangeTracker.ActiveTransactionsAtFinish == 0,
      "the preview is described inside the transaction and checked after it was abandoned");
    Assert(DrawingModifiedFlag.SetCount == 1 && receipt["dbmodBefore"]?.GetValue<int>() == 0
      && receipt["dbmodAfter"]?.GetValue<int>() == 0 && Application.DbMod == 0,
      "a preview that kept nothing leaves a clean drawing clean, so the real write can ask for a clean drawing");
    var message = CurrentDocument.Editor.Messages.Single(text => text.Contains("[Civil 3D MCP]", StringComparison.Ordinal));
    Assert(message.Trim() == "[Civil 3D MCP] (preview, nothing is kept) Korridor létrehozása",
      $"the person at the computer is told that it is a preview, got: {message}");
    var line = JsonNode.Parse(ReadJournalLines().Single())!.AsObject();
    Assert(line["preview"]?.GetValue<bool>() == true && line["committed"]?.GetValue<bool>() == false
      && line["added"]?.GetValue<int>() == 1 && line["erased"]?.GetValue<int>() == 1,
      "a preview is journaled as a preview");

    // The key was not used up: the real write with the same key goes through, once.
    var real = JsonNode.Parse(await SendAsync(Preview("preview-real", preview: false)))!.AsObject();
    Assert(real["receipt"]?["committed"]?.GetValue<bool>() == true && real["receipt"]?["saved"]?.GetValue<bool>() == true
      && real["receipt"]?["backupPath"] != null && real["receipt"]?["preview"]?.GetValue<bool>() == false,
      "the same call without preview commits, saves and backs up");
    Assert(RoslynExecutor.LastPreview == false, "the real write reaches the executor as a write, not a preview");
    AssertError(await SendAsync(Preview("preview-real-again", preview: false)), "CIVIL3D.IDEMPOTENCY_COMPLETED");
    // A preview with a used key is still only a preview.
    Assert(JsonNode.Parse(await SendAsync(Preview("preview-after", preview: true)))!["receipt"]?["preview"]?.GetValue<bool>() == true,
      "a preview is never refused for a key the real write has used");
    AssertError(
      await SendAsync(CreateSafetyWriteRequest("preview-bad-key", "must-not-run", drawingPath, p =>
      {
        p["preview"] = true;
        p["idempotencyKey"] = "not a valid key!";
      })),
      "CIVIL3D.INVALID_INPUT");

    // The checks of the real call still run, so a preview shows that it would be refused.
    ResetEnvironment(actualPath: drawingPath);
    Application.DbMod = 3;
    AssertError(
      await SendAsync(CreateSafetyWriteRequest("preview-dirty", "must-not-run", drawingPath, p =>
      {
        p["preview"] = true;
        p["requireClean"] = true;
      })),
      "CIVIL3D.DRAWING_NOT_CLEAN");
    AssertNoCivilResourcesOpened();
    ResetEnvironment(actualPath: drawingPath);
    CurrentDocument.IsReadOnly = true;
    AssertError(
      await SendAsync(CreateSafetyWriteRequest("preview-read-only", "must-not-run", drawingPath, p =>
      {
        p["preview"] = true;
        p["saveDrawing"] = true;
      })),
      "CIVIL3D.DRAWING_READ_ONLY");
    AssertNoCivilResourcesOpened();
    ResetEnvironment(actualPath: drawingPath);
    AssertError(
      await SendAsync(CreateSafetyWriteRequest("preview-wrong-drawing", "must-not-run",
        Path.Combine(drawingDirectory, "Other.dwg"), p => p["preview"] = true)),
      "CIVIL3D.DRAWING_MISMATCH");
    AssertNoCivilResourcesOpened();

    // preview belongs to writes and must be a boolean.
    ResetEnvironment(actualPath: drawingPath);
    var query = JsonNode.Parse(CreateRequest("preview-query", readOnly: true, code: "must-not-run"))!.AsObject();
    query["params"]!.AsObject()["preview"] = true;
    AssertError(await SendAsync(query.ToJsonString()), "CIVIL3D.INVALID_INPUT");
    AssertError(
      await SendAsync(CreateSafetyWriteRequest("preview-text", "must-not-run", drawingPath, p => p["preview"] = "yes")),
      "CIVIL3D.INVALID_INPUT");
    AssertNoCivilResourcesOpened();

    // The mark is only set back when the drawing had no unsaved content before
    // and the check found nothing left. A drawing with unsaved changes stays marked.
    ResetEnvironment(actualPath: drawingPath);
    Application.DbMod = 4;
    RoslynExecutor.Handler = (code, _) =>
    {
      Application.DbMod = 5;
      return Task.FromResult<object?>(code);
    };
    var onDirty = JsonNode.Parse(await SendAsync(CreateSafetyWriteRequest(
      "preview-on-dirty", "preview-on-dirty", drawingPath, p => p["preview"] = true)))!["receipt"]!.AsObject();
    Assert(DrawingModifiedFlag.SetCount == 0 && onDirty["dbmodBefore"]?.GetValue<int>() == 4
      && onDirty["dbmodAfter"]?.GetValue<int>() == 5,
      "a preview on a drawing with unsaved changes never marks it clean");
    // Something stayed behind: the drawing did change.
    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (code, _) =>
    {
      Application.DbMod = 1;
      return Task.FromResult<object?>(code);
    };
    DrawingChangeTracker.Changes = list => list.LeftAfterPreview = 1;
    var leftover = JsonNode.Parse(await SendAsync(CreateSafetyWriteRequest(
      "preview-leftover", "preview-leftover", drawingPath, p => p["preview"] = true)))!["receipt"]!.AsObject();
    Assert(leftover["changes"]!["rolledBack"]!.GetValue<bool>() == false && DrawingModifiedFlag.SetCount == 0
      && leftover["dbmodAfter"]?.GetValue<int>() == 1,
      "a preview that left something behind keeps the drawing marked as modified");
    // The mark cannot be taken off: the preview is still a preview.
    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (code, _) =>
    {
      Application.DbMod = 1;
      return Task.FromResult<object?>(code);
    };
    DrawingModifiedFlag.Fail = true;
    var stillMarked = JsonNode.Parse(await SendAsync(CreateSafetyWriteRequest(
      "preview-still-marked", "preview-still-marked", drawingPath, p => p["preview"] = true)))!.AsObject();
    Assert(stillMarked["result"]?.GetValue<string>() == "preview-still-marked"
      && stillMarked["receipt"]!["changes"]!["rolledBack"]!.GetValue<bool>()
      && stillMarked["receipt"]!["dbmodAfter"]?.GetValue<int>() == 1,
      "when the mark cannot be taken off the preview still succeeds and the receipt shows the mark");

    // A script that fails in a preview is an ordinary failure with nothing kept.
    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (_, _) =>
    {
      Application.DbMod = 1;
      throw new InvalidOperationException("script failed");
    };
    var failed = JsonNode.Parse(await SendAsync(CreateSafetyWriteRequest(
      "preview-failed", "preview-failed", drawingPath, p => p["preview"] = true)))!.AsObject();
    Assert(failed["error"] != null && failed["receipt"]?["preview"]?.GetValue<bool>() == true
      && failed["receipt"]?["committed"]?.GetValue<bool>() == false
      && failed["receipt"]!["changes"]!["available"]!.GetValue<bool>() == false
      && failed["receipt"]!["changes"]!["rolledBack"]!.GetValue<bool>()
      && failed["receipt"]!["dbmodAfter"]?.GetValue<int>() == 0,
      "a failed preview reports the failure, that nothing was left behind, and leaves a clean drawing clean");
    Assert(CurrentDatabase.TransactionManager.CommittedCount == 0 && CurrentDatabase.TransactionManager.ActiveCount == 0,
      "a failed preview leaves no transaction open");
    ResetEnvironment();
  }

  private static async Task SessionTokenAsync()
  {
    ClearSafetyFiles();
    var drawingPath = CreateTestDrawingFile("Token.dwg");
    string Write(string id, string code) => CreateSafetyWriteRequest(id, code, drawingPath, _ => { });
    ResetEnvironment(actualPath: drawingPath);
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    Directory.CreateDirectory(EndpointDirectory);
    foreach (var leftover in Directory.GetFiles(EndpointDirectory)) File.Delete(leftover);

    static string WithAuth(string request, JsonNode? auth)
    {
      var json = JsonNode.Parse(request)!.AsObject();
      json[SessionAuth.RequestPropertyName] = auth;
      return json.ToJsonString();
    }
    Task<string> Transport(string request) => PluginRuntime.HandleTransportRequestAsync(request, CancellationToken.None);

    // Before the listener has started there is no token, and nothing is run.
    AssertError(await Transport(Write("token-none-yet", "must-not-run")), SessionAuth.RefusalCode);

    try
    {
      PluginRuntime.StartServer();
      var record = JsonNode.Parse(File.ReadAllText(Directory.GetFiles(EndpointDirectory, "*.json").Single()))!.AsObject();
      var token = record["token"]?.GetValue<string>();
      Assert(token != null && token.Length == 64 && token.All(Uri.IsHexDigit),
        "the endpoint record carries a 256-bit token");

      // Without the token, or with another one, nothing runs and nothing is journaled.
      foreach (var auth in new JsonNode?[] { null, "", new string('0', 64), token![..63], token + "0", 42, new JsonObject() })
      {
        var request = WithAuth(Write("token-refused", "must-not-run"), auth?.DeepClone());
        var refused = await Transport(request);
        AssertError(refused, SessionAuth.RefusalCode);
        Assert(!JsonNode.Parse(refused)!.AsObject().ContainsKey("receipt"), "a refused request reaches no drawing");
        AssertError(await Transport(WithAuth(CreateRequest("token-refused-query", readOnly: true), auth?.DeepClone())),
          SessionAuth.RefusalCode);
        AssertError(await Transport(WithAuth(CreateApiLookupRequest("token-refused-lookup", "Alignment"), auth?.DeepClone())),
          SessionAuth.RefusalCode);
      }
      var malformedParams = JsonNode.Parse(
        CreateGuardedWriteRequest("token-malformed-params", "must-not-run")
      )!.AsObject();
      malformedParams["params"] = 42;
      AssertError(await Transport(WithAuth(malformedParams.ToJsonString(), null)), SessionAuth.RefusalCode);
      AssertNoCivilResourcesOpened();
      Assert(ReadJournalLines().Length == 0, "a request without the token is not a write request");
      Assert(JsonNode.Parse(await Transport(Write("token-id", "must-not-run")))!["id"]?.GetValue<string>() == "token-id",
        "the refusal answers the request it belongs to");

      // Health without the token says that a plugin is here, and nothing about the drawing.
      var limited = JsonNode.Parse(await Transport(CreateHealthRequest("token-health")))!["result"]!.AsObject();
      Assert(limited["connected"]?.GetValue<bool>() == true && limited["authorized"]?.GetValue<bool>() == false
        && limited["tokenRequired"]?.GetValue<bool>() == true
        && limited["instanceId"]?.GetValue<string>() == PluginRuntime.InstanceId
        && limited["processId"]?.GetValue<int>() == Environment.ProcessId
        && limited["port"]?.GetValue<int>() == PluginRuntime.Port
        && limited["build"]?["commit"]?.GetValue<string>() == BuildInfo.Commit
        && limited["features"]!.AsArray().Any(feature => feature!.GetValue<string>() == "sessionToken"),
        "the short health reply identifies the session and its build");
      Assert(limited["activeDrawingKnown"]?.GetValue<bool>() == false && !limited.ContainsKey("activeDrawing")
        && !limited.ContainsKey("currentOperation") && !limited.ContainsKey("operationInProgress")
        && !limited.ContainsKey("blockingWindow") && !limited.ContainsKey("lastWrite"),
        "the short health reply tells nothing about the drawing or the running operation");
      Assert(!limited.ToJsonString().Contains(token!, StringComparison.Ordinal), "the token is never sent back");
      var hidden = JsonNode.Parse(await Transport(WriteStatusRequest("write:not-visible")))!["result"]!.AsObject();
      Assert(!hidden.ContainsKey("writeStatus"), "the short health reply excludes all write details");
      AssertError(await Transport(PageRequest(new { resultRef = "unavailable" })), SessionAuth.RefusalCode);

      // With the token everything works as before.
      var full = JsonNode.Parse(await Transport(WithAuth(CreateHealthRequest("token-health-ok"), token)))!["result"]!.AsObject();
      Assert(full["authorized"]?.GetValue<bool>() == true && full["tokenRequired"]?.GetValue<bool>() == true
        && full.ContainsKey("operationInProgress") && full.ContainsKey("activeDrawingKnown"),
        "the full health reply needs the token");
      Assert(!full.ToJsonString().Contains(token!, StringComparison.Ordinal), "the token is never sent back");
      AssertResult(await Transport(WithAuth(Write("token-ok", "written"), token)), "written");
      Assert(CurrentDatabase.TransactionManager.CommittedCount == 1, "a request with the token is run");

      // The in-process entry asks for no token (it is not reachable from outside).
      AssertResult(await SendAsync(CreateRequest("token-in-process", readOnly: true, code: "query")), "query");

      // The requirement can be switched off for an MCP server from before the token.
      using (new EnvironmentVariableScope(SessionAuth.RequireEnvironmentVariable, "0"))
      {
        AssertResult(await Transport(CreateRequest("token-not-required", readOnly: true, code: "open")), "open");
        var open = JsonNode.Parse(await Transport(CreateHealthRequest("token-health-open")))!["result"]!.AsObject();
        Assert(open["authorized"]?.GetValue<bool>() == true && open["tokenRequired"]?.GetValue<bool>() == false,
          "health says that the token is not asked for");
      }
      // Any other value keeps the requirement.
      using (new EnvironmentVariableScope(SessionAuth.RequireEnvironmentVariable, "false"))
      {
        AssertError(await Transport(CreateRequest("token-still-required", readOnly: true)), SessionAuth.RefusalCode);
      }

      // A restarted listener has a new token; the old one is worth nothing.
      PluginRuntime.StopServer();
      AssertError(await Transport(WithAuth(CreateRequest("token-stopped", readOnly: true), token)), SessionAuth.RefusalCode);
      PluginRuntime.StartServer();
      var newToken = JsonNode.Parse(File.ReadAllText(Directory.GetFiles(EndpointDirectory, "*.json").Single()))!["token"]!.GetValue<string>();
      Assert(newToken != token, "every listener start makes a new token");
      AssertError(await Transport(WithAuth(CreateRequest("token-old", readOnly: true), token)), SessionAuth.RefusalCode);
      AssertResult(await Transport(WithAuth(CreateRequest("token-new", readOnly: true, code: "new"), newToken)), "new");
    }
    finally
    {
      PluginRuntime.StopServer();
    }

    Assert(SessionAuth.CreateToken() != SessionAuth.CreateToken(), "tokens are random");
    Assert(!SessionAuth.Matches(null, "x") && !SessionAuth.Matches("", "") && SessionAuth.Matches("abc", "abc")
      && !SessionAuth.Matches("abc", "ABC") && !SessionAuth.Matches("abc", null),
      "only the exact, non-empty token matches");
  }

  private static async Task DescriptionEchoAsync()
  {
    ResetEnvironment();
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    AssertResult(
      await SendAsync(CreateSafetyWriteRequest("echo", "echo", ActualPath,
        p => p["description"] = "Lejtés 2,5% {0}\nmásodik sor")),
      "echo");
    var message = CurrentDocument.Editor.Messages.Single(text => text.Contains("[Civil 3D MCP]", StringComparison.Ordinal));
    Assert(message.Trim() == "[Civil 3D MCP] Lejtés 2,5pct (0) második sor",
      $"the text must be one line without format characters, got: {message}");

    // No description, no message; a query never writes one.
    ResetEnvironment();
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    AssertResult(await SendAsync(CreateGuardedWriteRequest("echo-none", "echo-none")), "echo-none");
    var query = JsonNode.Parse(CreateRequest("echo-query", readOnly: true, code: "echo-query"))!.AsObject();
    query["params"]!.AsObject()["description"] = "only a query";
    AssertResult(await SendAsync(query.ToJsonString()), "echo-query");
    Assert(!CurrentDocument.Editor.Messages.Any(text => text.Contains("[Civil 3D MCP]", StringComparison.Ordinal)),
      "nothing is shown without a description or for a query");
  }

  private static async Task HealthActiveDrawingAsync()
  {
    ResetEnvironment();
    var commandContextsBefore = Application.DocumentManager.CommandContextCallCount;

    var unknown = await GetHealthAsync();
    Assert(unknown["activeDrawingKnown"]?.GetValue<bool>() == false && unknown["activeDrawing"] == null,
      "before the first look the drawing is unknown, not guessed");
    Assert(unknown["build"]?["commit"]?.GetValue<string>() == BuildInfo.Unknown
      && unknown["build"]?.AsObject().ContainsKey("builtAtUtc") == true
      && unknown["build"]?.AsObject().ContainsKey("dirty") == true,
      "a build without a stamp says so instead of inventing a commit");
    Assert(unknown["features"]?.AsArray().Select(item => item?.GetValue<string>()).SequenceEqual(
      new[]
      {
        "activeDrawing", "writeSafety", "images", "changeList", "preview", "sessionToken", "saveSettle", "apiNotes",
        "backupThinning", "drawingFile", "drawingSwitch", "openDrawings", "resultFiles", "rejectWrite", "roadMath", "writeStatus", "resultPages",
        "queryParameters",
        "sectionComparison",
        "compactTables",
        "corridorCodes",
        "blockingWindow",
        "undoWrite",
        "collectionHold",
      }) == true,
      "health lists what this plugin build can do");

    // The identity is picked up when the application is idle.
    ActiveDrawingTracker.Initialize();
    try
    {
      Application.RaiseIdle();
      var known = await GetHealthAsync();
      Assert(known["activeDrawingKnown"]?.GetValue<bool>() == true, "an idle moment must record the drawing");
      Assert(known["activeDrawing"]?["databaseFilename"]?.GetValue<string>() == ActualPath
        && known["activeDrawing"]?["fingerprintGuid"]?.GetValue<string>() == ActualFingerprint.ToString("B").ToUpperInvariant()
        && known["activeDrawing"]?["observedAtUtc"] != null,
        "health repeats the identity exactly as the drawing reports it");
      Assert(known["activeDrawing"]?["dbmod"]?.GetValue<int>() == 0
        && known["activeDrawing"]?.AsObject().ContainsKey("activeCommand") == true
        && known["activeDrawing"]?["activeCommand"] == null,
        "a saved drawing with a free command line reports DBMOD 0 and no active command");

      // An unsaved change and a waiting command show up at the next look,
      // although the drawing is the same.
      Application.DbMod = 5;
      Application.CmdNames = "PLINE";
      ActiveDrawingTracker.Refresh();
      var busy = await GetHealthAsync();
      Assert(busy["activeDrawing"]?["dbmod"]?.GetValue<int>() == 5
        && busy["activeDrawing"]?["activeCommand"]?.GetValue<string>() == "PLINE",
        "health reports the modified mark and the command that holds the command line");
      // The look after an MCP operation happens inside the plugin's own command.
      Application.CmdNames = ModalCommandAdmission.CommandName;
      ActiveDrawingTracker.Refresh();
      Assert((await GetHealthAsync())["activeDrawing"]?["activeCommand"] == null,
        "the plugin's own command is not reported as an active command");
      Application.DbMod = 0;
      Application.CmdNames = string.Empty;
      ActiveDrawingTracker.Refresh();

      var single = (await GetHealthAsync())["openDrawings"]?.AsArray();
      Assert(single?.Count == 1 && single[0]!["databaseFilename"]?.GetValue<string>() == ActualPath
        && single[0]!["isActive"]?.GetValue<bool>() == true && single[0]!["isReadOnly"]?.GetValue<bool>() == false,
        $"health lists the one open drawing as active, got: {single?.ToJsonString()}");

      // Switching to another drawing shows up at the next look.
      var otherPath = Path.Combine(Plans, "Other.dwg");
      var first = CurrentDocument;
      var other = new Document(new Database
      {
        Filename = otherPath,
        FingerprintGuid = "{AAAAAAAA-BBBB-4CCC-8DDD-EEEEEEEEEEEE}",
      }) { IsReadOnly = true };
      Application.DocumentManager.OpenDocuments.AddRange(new[] { first, other });
      Application.DocumentManager.MdiActiveDocument = other;
      ActiveDrawingTracker.Refresh();
      var switched = await GetHealthAsync();
      Assert(switched["activeDrawing"]?["databaseFilename"]?.GetValue<string>() == otherPath,
        "a switched drawing must replace the remembered one");
      var both = switched["openDrawings"]?.AsArray();
      Assert(both?.Count == 2
        && both[0]!["databaseFilename"]?.GetValue<string>() == ActualPath && both[0]!["isActive"]?.GetValue<bool>() == false
        && both[1]!["databaseFilename"]?.GetValue<string>() == otherPath && both[1]!["isActive"]?.GetValue<bool>() == true
        && both[1]!["isReadOnly"]?.GetValue<bool>() == true
        && both[1]!["fingerprintGuid"]?.GetValue<string>() == "{AAAAAAAA-BBBB-4CCC-8DDD-EEEEEEEEEEEE}"
        && switched["openDrawingsTruncated"]?.GetValue<bool>() == false,
        $"health lists every open drawing in order with the active and read-only marks, got: {both?.ToJsonString()}");

      // A drawing opened in the background shows up although the active one stayed.
      var third = new Document(new Database { Filename = Path.Combine(Plans, "Third.dwg"), FingerprintGuid = "{third}" });
      Application.DocumentManager.OpenDocuments.Add(third);
      ActiveDrawingTracker.Refresh();
      Assert((await GetHealthAsync())["openDrawings"]?.AsArray().Count == 3,
        "a newly opened drawing appears at the next look");
      Application.DocumentManager.OpenDocuments.Clear();

      // No open drawing is a known state of its own.
      Application.DocumentManager.MdiActiveDocument = null;
      ActiveDrawingTracker.Refresh();
      var none = await GetHealthAsync();
      Assert(none["activeDrawingKnown"]?.GetValue<bool>() == true && none["activeDrawing"] == null,
        "no open drawing is reported as known and empty");
    }
    finally
    {
      ActiveDrawingTracker.Terminate();
    }

    // After Terminate the idle event is no longer followed.
    ResetEnvironment();
    Application.RaiseIdle();
    Assert((await GetHealthAsync())["activeDrawingKnown"]?.GetValue<bool>() == false,
      "a terminated tracker must not keep listening");

    // Every operation refreshes the identity when it ends, on the main thread.
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    AssertResult(await SendAsync(CreateRequest("health-after-query", readOnly: true, code: "query")), "query");
    var afterQuery = await GetHealthAsync();
    Assert(afterQuery["activeDrawing"]?["databaseFilename"]?.GetValue<string>() == ActualPath,
      "a finished operation leaves the identity current");
    Assert(Application.DocumentManager.CommandContextCallCount - commandContextsBefore <= 1,
      "only the query itself may enter the command context; health never does");
  }

  private static async Task ScriptTimeLimitParameterAsync()
  {
    static string WithTimeLimit(string request, JsonNode? value)
    {
      var parsed = JsonNode.Parse(request)!.AsObject();
      parsed["params"]!["timeoutSeconds"] = value;
      return parsed.ToJsonString();
    }

    ResetEnvironment();
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    AssertResult(await SendAsync(CreateGuardedWriteRequest("limit-default", "default")), "default");
    Assert(RoslynExecutor.LastTimeLimit == null, "no parameter must leave the executor default in place");

    AssertResult(
      await SendAsync(WithTimeLimit(CreateGuardedWriteRequest("limit-long", "long"), 900)),
      "long"
    );
    Assert(RoslynExecutor.LastTimeLimit == TimeSpan.FromSeconds(900), "the limit must reach the executor");
    Assert(RoslynExecutor.LastReadOnly == false, "a write reaches the executor as a write");

    AssertResult(
      await SendAsync(WithTimeLimit(CreateRequest("limit-query", readOnly: true, code: "query"), 1)),
      "query"
    );
    Assert(RoslynExecutor.LastTimeLimit == TimeSpan.FromSeconds(1), "queries accept the limit too");
    Assert(RoslynExecutor.LastReadOnly == true, "a query reaches the executor as read-only, for the query-only guard");

    foreach (var invalid in new JsonNode?[] { 0, -5, 1801, 1.5, "600", true })
    {
      ResetEnvironment();
      AssertError(
        await SendAsync(WithTimeLimit(CreateGuardedWriteRequest("limit-invalid", "must-not-run"), invalid)),
        "CIVIL3D.INVALID_INPUT"
      );
      AssertNoCivilResourcesOpened();
    }
  }

  private static async Task SaveFailureCompletesIdempotencyAsync()
  {
    ResetEnvironment();
    CurrentDatabase.SaveAsException = new InvalidOperationException("expected save failure");
    const string key = "write:save-failure";

    AssertError(
      await SendAsync(CreateIdempotentWriteRequest(
        "save-failure-first",
        key,
        "committed-before-save",
        saveDrawing: true
      )),
      "CIVIL3D.SAVE_FAILED"
    );
    Assert(CurrentDatabase.TransactionManager.CommittedCount == 1,
      "save failure must occur after the in-memory write committed");
    Assert(CurrentDatabase.SaveAsCallCount == 1,
      "failed save must be attempted exactly once");

    AssertError(
      await SendAsync(CreateIdempotentWriteRequest(
        "save-failure-duplicate",
        key,
        "committed-before-save",
        saveDrawing: true
      )),
      "CIVIL3D.IDEMPOTENCY_COMPLETED"
    );
    Assert(RoslynExecutor.CallCount == 1,
      "a save failure duplicate must not repeat the committed drawing modification");
    Assert(CurrentDatabase.SaveAsCallCount == 1,
      "a save failure duplicate must not repeat the save attempt implicitly");
    var status = await WriteStatusAsync(key);
    Assert(status["committed"]!.GetValue<bool>() && status["saveRequested"]!.GetValue<bool>()
      && !status["saved"]!.GetValue<bool>() && status["hadError"]!.GetValue<bool>(), "save and commit are distinct");
  }

  private static async Task IdempotencyFirstSuccessAndCompletedDuplicateAsync()
  {
    ResetEnvironment();
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    const string key = "write:first-success";

    AssertResult(
      await SendAsync(CreateIdempotentWriteRequest("idempotency-first", key, "first-success")),
      "first-success"
    );
    Assert(CurrentDatabase.TransactionManager.CommittedCount == 1,
      "first idempotent write must commit exactly once");

    var normalizedDuplicate = JsonNode.Parse(
      CreateIdempotentWriteRequest("idempotency-completed", key, "first-success")
    )!.AsObject();
    normalizedDuplicate["params"]!.AsObject()["expectedDrawing"] = Guard(
      Path.Combine(Plans, "Archive", "..", "Target.dwg").ToLowerInvariant(),
      ActualFingerprint
    );
    AssertError(
      await SendAsync(normalizedDuplicate.ToJsonString()),
      "CIVIL3D.IDEMPOTENCY_COMPLETED"
    );
    AssertErrorDoesNotContain(
      await SendAsync(CreateIdempotentWriteRequest("idempotency-completed-message", key, "first-success")),
      key
    );
    Assert(RoslynExecutor.CallCount == 1, "completed duplicate must not reach Roslyn");
    Assert(CurrentDocument.LockCount == 1, "completed duplicate must not lock the drawing");
    Assert(CurrentDatabase.TransactionManager.StartedCount == 1,
      "completed duplicate must not start a transaction");
  }

  private static async Task IdempotencyInProgressDuplicateAsync()
  {
    ResetEnvironment();
    var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    RoslynExecutor.Handler = async (code, _) =>
    {
      if (code == "in-progress") await releaseFirst.Task;
      return code;
    };
    const string key = "write:in-progress";

    var first = Task.Run(() => SendAsync(CreateIdempotentWriteRequest(
      "idempotency-in-progress-first", key, "in-progress"
    )));
    await WaitUntilAsync(() => RoslynExecutor.CallCount == 1);

    AssertError(
      await SendAsync(CreateIdempotentWriteRequest(
        "idempotency-in-progress-duplicate", key, "in-progress"
      )),
      "CIVIL3D.IDEMPOTENCY_IN_PROGRESS"
    );
    Assert(RoslynExecutor.CallCount == 1, "in-progress duplicate must not reach Roslyn");
    Assert(PluginRuntime.GetStatus().QueueDepth == 0,
      "in-progress duplicate must not enter the serialized operation queue");
    Assert(CurrentDocument.LockCount == 1, "in-progress duplicate must not lock the drawing");
    Assert(CurrentDatabase.TransactionManager.StartedCount == 1,
      "in-progress duplicate must not start a transaction");

    releaseFirst.SetResult();
    AssertResult(await first, "in-progress");
  }

  private static async Task IdempotencyConflictAsync()
  {
    ResetEnvironment();
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    const string key = "write:binding-conflict";

    AssertResult(
      await SendAsync(CreateIdempotentWriteRequest("idempotency-conflict-first", key, "original")),
      "original"
    );
    AssertError(
      await SendAsync(CreateIdempotentWriteRequest("idempotency-conflict", key, "different-code")),
      "CIVIL3D.IDEMPOTENCY_CONFLICT"
    );
    var differentDrawing = JsonNode.Parse(
      CreateIdempotentWriteRequest("idempotency-drawing-conflict", key, "original")
    )!.AsObject();
    differentDrawing["params"]!.AsObject()["expectedDrawing"] = Guard(
      ActualPath,
      Guid.Parse("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee")
    );
    AssertError(
      await SendAsync(differentDrawing.ToJsonString()),
      "CIVIL3D.IDEMPOTENCY_CONFLICT"
    );
    AssertError(
      await SendAsync(CreateIdempotentWriteRequest(
        "idempotency-save-conflict",
        key,
        "original",
        saveDrawing: true
      )),
      "CIVIL3D.IDEMPOTENCY_CONFLICT"
    );
    Assert(RoslynExecutor.CallCount == 1, "conflict must not reach Roslyn");
    Assert(CurrentDocument.LockCount == 1, "conflict must not lock the drawing");
    Assert(CurrentDatabase.TransactionManager.StartedCount == 1,
      "conflict must not start a transaction");
  }

  private static async Task IdempotencyFailureReleasesKeyAsync()
  {
    ResetEnvironment();
    const string key = "write:release-after-failure";
    RoslynExecutor.Handler = (code, _) => code == "will-fail"
      ? throw new InvalidOperationException("expected idempotency test failure")
      : Task.FromResult<object?>(code);

    AssertError(
      await SendAsync(CreateIdempotentWriteRequest("idempotency-failure", key, "will-fail")),
      "CIVIL3D.TRANSACTION_FAILED"
    );
    Assert(CurrentDatabase.TransactionManager.CommittedCount == 0,
      "failed write must not commit before releasing its key");

    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    AssertResult(
      await SendAsync(CreateIdempotentWriteRequest("idempotency-retry", key, "will-fail")),
      "will-fail"
    );
    Assert(RoslynExecutor.CallCount == 2, "manual retry must reach Roslyn after a failure");
    Assert(CurrentDatabase.TransactionManager.CommittedCount == 1,
      "manual retry must be able to commit");
  }

  private static async Task IdempotencyCapacityEvictionAsync()
  {
    ResetEnvironment();
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    for (var index = 0; index <= IdempotencyRegistry.CompletedCapacity; index++)
    {
      AssertResult(
        await SendAsync(CreateIdempotentWriteRequest(
          $"idempotency-capacity-{index}",
          $"write:capacity:{index}",
          $"capacity-{index}"
        )),
        $"capacity-{index}"
      );
    }

    Assert((await WriteStatusAsync("write:capacity:0"))["state"]!.GetValue<string>() == "notRetained",
      "eviction cannot manufacture a negative commit outcome");
    AssertError(
      await SendAsync(CreateIdempotentWriteRequest(
        "idempotency-capacity-newest", "write:capacity:256", "capacity-256"
      )),
      "CIVIL3D.IDEMPOTENCY_COMPLETED"
    );
    AssertResult(
      await SendAsync(CreateIdempotentWriteRequest(
        "idempotency-capacity-oldest", "write:capacity:0", "capacity-0"
      )),
      "capacity-0"
    );
    Assert(RoslynExecutor.CallCount == IdempotencyRegistry.CompletedCapacity + 2,
      "only the oldest completed key must be evicted");
  }

  private static async Task IdempotencyInvalidKeyAsync()
  {
    var invalidKeys = new JsonNode?[]
    {
      JsonValue.Create(string.Empty),
      JsonValue.Create("contains space"),
      JsonValue.Create("invalid/slash"),
      JsonValue.Create(new string('a', 129)),
      JsonValue.Create(7),
      null,
    };

    for (var index = 0; index < invalidKeys.Length; index++)
    {
      ResetEnvironment();
      AssertError(
        await SendAsync(CreateIdempotentWriteRequest(
          $"idempotency-invalid-{index}", invalidKeys[index], "invalid-key"
        )),
        "CIVIL3D.INVALID_INPUT"
      );
      AssertNoCivilResourcesOpened();
    }
  }

  private static Task FailedListenerStartDoesNotReportRunningAsync()
  {
    ResetEnvironment();
    RpcTcpServer.ThrowOnStart = true;
    try
    {
      var threw = false;
      try
      {
        PluginRuntime.StartServer();
      }
      catch (InvalidOperationException ex) when (ex.Message == "expected listener start failure")
      {
        threw = true;
      }

      Assert(threw, "listener start fixture must throw");
      Assert(!PluginRuntime.GetStatus().IsRunning,
        "failed listener start must not report the listener as running");

      RpcTcpServer.ThrowOnStart = false;
      PluginRuntime.StartServer();
      Assert(PluginRuntime.GetStatus().IsRunning,
        "listener must remain startable after a failed start");
    }
    finally
    {
      RpcTcpServer.ThrowOnStart = false;
      PluginRuntime.StopServer();
    }

    return Task.CompletedTask;
  }

  private static Task EndpointRegistrationLifecycleAsync()
  {
    ResetEnvironment();
    RpcTcpServer.ThrowAddressInUseOnDefaultPort = true;
    try
    {
      PluginRuntime.StartServer();
      var status = PluginRuntime.GetStatus();
      Assert(status.IsRunning, "fallback listener must report running");
      Assert(status.Port == 48123, "address-in-use fallback must publish the bound port");

      var files = Directory.GetFiles(EndpointDirectory, "*.json");
      Assert(files.Length == 1, "one running plugin session must publish one endpoint record");
      var record = JsonNode.Parse(File.ReadAllText(files[0]))?.AsObject();
      Assert(record?["schemaVersion"]?.GetValue<int>() == EndpointRegistration.SchemaVersion,
        "endpoint record must use the supported schema");
      Assert(record?["instanceId"]?.GetValue<string>() == PluginRuntime.InstanceId,
        "endpoint record must identify the plugin session");
      Assert(record?["processId"]?.GetValue<int>() == Environment.ProcessId,
        "endpoint record must identify the Civil process");
      Assert(record?["port"]?.GetValue<int>() == status.Port,
        "endpoint record must publish the actual fallback port");

      PluginRuntime.StopServer();
      Assert(Directory.GetFiles(EndpointDirectory, "*.json").Length == 0,
        "normal plugin stop must remove its endpoint record");
    }
    finally
    {
      RpcTcpServer.ThrowAddressInUseOnDefaultPort = false;
      PluginRuntime.StopServer();
    }

    return Task.CompletedTask;
  }

  private static async Task StaleEndpointRecordsAsync()
  {
    ResetEnvironment();
    Directory.CreateDirectory(EndpointDirectory);
    foreach (var leftover in Directory.GetFiles(EndpointDirectory)) File.Delete(leftover);

    // A process id that existed a moment ago and is gone now.
    int deadProcessId;
    using (var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
    {
      FileName = "dotnet",
      Arguments = "--version",
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
    })!)
    {
      deadProcessId = child.Id;
      await child.StandardOutput.ReadToEndAsync();
      await child.WaitForExitAsync();
    }

    var now = DateTimeOffset.UtcNow;
    Assert(!EndpointRegistration.IsRecordedProcessRunning(deadProcessId, now),
      "a process that is gone must not count as running");
    Assert(EndpointRegistration.IsRecordedProcessRunning(Environment.ProcessId, now),
      "a record written by a running process must count as running");
    Assert(!EndpointRegistration.IsRecordedProcessRunning(Environment.ProcessId, now.AddDays(-30)),
      "a process that started after the record was written only reuses the id");
    // Windows may hand the id of a closed Civil 3D to another program whose
    // start time cannot be read; its name still tells that the id was reused.
    using (var self = System.Diagnostics.Process.GetCurrentProcess())
    {
      Assert(EndpointRegistration.IsRecordedProcessRunning(Environment.ProcessId, now, self.ProcessName),
        "a record of the same program must count as running");
      Assert(EndpointRegistration.IsRecordedProcessRunning(Environment.ProcessId, now, self.ProcessName.ToUpperInvariant()),
        "the program name is compared without regard to case");
    }
    Assert(!EndpointRegistration.IsRecordedProcessRunning(Environment.ProcessId, now, "some-other-program"),
      "an id that now belongs to another program was reused");

    string Record(int processId, string instanceId) => new JsonObject
    {
      ["schemaVersion"] = EndpointRegistration.SchemaVersion,
      ["instanceId"] = instanceId,
      ["processId"] = processId,
      ["port"] = 48999,
      ["startedAtUtc"] = now.ToString("o"),
    }.ToJsonString();

    var dead = Path.Combine(EndpointDirectory, "1-dead.json");
    var own = Path.Combine(EndpointDirectory, "2-own.json");
    var foreign = Path.Combine(EndpointDirectory, "3-foreign.json");
    var other = Path.Combine(EndpointDirectory, "4-notes.txt");
    File.WriteAllText(dead, Record(deadProcessId, new string('a', 32)));
    File.WriteAllText(own, Record(Environment.ProcessId, new string('b', 32)));
    File.WriteAllText(foreign, "not json");
    File.WriteAllText(other, "keep");

    Assert(EndpointRegistration.RemoveStaleRecords(EndpointDirectory) == 1, "exactly the dead record is stale");
    Assert(!File.Exists(dead), "the record of a process that is gone must be removed");
    Assert(File.Exists(own), "a record of a running process must stay");
    Assert(File.Exists(foreign) && File.Exists(other), "files that are not endpoint records must stay");

    File.WriteAllText(dead, Record(deadProcessId, new string('a', 32)));
    try
    {
      PluginRuntime.StartServer();
      Assert(!File.Exists(dead), "starting a session must clean up dead records");
      Assert(Directory.GetFiles(EndpointDirectory, "*.json").Length == 3,
        "the new session's record must be published next to the surviving ones");
    }
    finally
    {
      PluginRuntime.StopServer();
      foreach (var path in new[] { dead, own, foreign, other })
      {
        if (File.Exists(path)) File.Delete(path);
      }
    }
  }

  private static async Task HealthBypassesSerializedQueueAsync()
  {
    using var diagnostics = SetCompletionDiagnostics(null);
    ResetEnvironment();
    PluginRuntime.StartServer();
    var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    Task<string>? first = null;
    Task<string>? waiter = null;

    try
    {
      RoslynExecutor.Handler = async (code, _) =>
      {
        if (code == "health-holder") await releaseFirst.Task;
        return code;
      };

      first = Task.Run(() => SendAsync(CreateGuardedWriteRequest(
        "health-active",
        "health-holder"
      )));
      await WaitUntilAsync(() => RoslynExecutor.CallCount == 1);

      waiter = Task.Run(() => SendAsync(CreateGuardedWriteRequest(
        "health-waiter",
        "health-waiter"
      )));
      await WaitUntilAsync(() => PluginRuntime.GetStatus().QueueDepth == 1);

      var statusBefore = PluginRuntime.GetStatus();
      var commandContextsBefore = Application.DocumentManager.CommandContextCallCount;
      var locksBefore = CurrentDocument.LockCount;
      var transactionsBefore = CurrentDatabase.TransactionManager.StartedCount;

      var healthTask = SendAsync(CreateHealthRequest("health-status"));
      var completed = await Task.WhenAny(healthTask, Task.Delay(TimeSpan.FromMilliseconds(500)));
      Assert(ReferenceEquals(completed, healthTask),
        "health must complete while the active Civil operation remains blocked");

      var response = JsonNode.Parse(await healthTask)?.AsObject();
      var health = response?["result"]?.AsObject();
      Assert(health != null, "health response must contain a result object");
      var expectedFields = new HashSet<string>
      {
        "connected",
        "listenerRunning",
        "operationInProgress",
        "currentOperation",
        "operationStage",
        "operationElapsedMs",
        "stageElapsedMs",
        "writeStatus",
        "completionDiagnostics",
        "lastCompletionDiagnostics",
        "queueDepth",
        "instanceId",
        "processId",
        "port",
        "startedAtUtc",
        "mode",
        "roslyn",
        "executionBackend",
        "runtime",
        "activeDrawingKnown",
        "activeDrawing",
        "openDrawings",
        "openDrawingsTruncated",
        "blockingWindow",
        "notResponding",
        "lastWrite",
        "build",
        "features",
        "authorized",
        "tokenRequired",
      };
      Assert(health!.Count == expectedFields.Count && health.All(item => expectedFields.Contains(item.Key)),
        "health response must remain limited to the stable status fields");
      Assert(health["connected"]?.GetValue<bool>() == true, "health must report the live connection");
      Assert(health["listenerRunning"]?.GetValue<bool>() == true, "health must report the listener");
      Assert(health["executionBackend"]?.GetValue<string>() == (_modalHost == null ? "native" : "modal"),
        "shared contracts must exercise the selected execution backend");
      Assert(health["runtime"]?.GetValue<string>() == System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
        "health must name the .NET runtime the plugin runs on");
      Assert(health["operationInProgress"]?.GetValue<bool>() == true,
        "health must report the active operation");
      Assert(health["currentOperation"]?.GetValue<string>() == "executeCode",
        "health must identify the active method");
      Assert(health["operationStage"]?.GetValue<string>() == "RunningScript",
        "health must identify the active execution stage without exposing caller data");
      Assert(health["operationElapsedMs"]?.GetValue<double>() >= 0,
        "health must report a nonnegative active-operation elapsed time");
      Assert(health["stageElapsedMs"]?.GetValue<double>() >= 0,
        "health must report a nonnegative active-stage elapsed time");
      Assert(health["completionDiagnostics"] == null && health["lastCompletionDiagnostics"] == null,
        "health must leave completion diagnostics null until explicitly enabled");
      Assert(health["queueDepth"]?.GetValue<int>() == 1,
        "health must report the waiting executeCode request only");
      Assert(health["instanceId"]?.GetValue<string>() == PluginRuntime.InstanceId,
        "health must identify the current plugin session");
      Assert(health["processId"]?.GetValue<int>() == Environment.ProcessId,
        "health must identify the Civil process without touching the drawing");
      Assert(health["port"]?.GetValue<int>() == PluginRuntime.Port,
        "health must report the actual listener port");
      Assert(health["startedAtUtc"] != null,
        "health must report the plugin-session start time");
      Assert(health["mode"]?.GetValue<string>() == "code_execution", "health mode must remain stable");
      Assert(health["roslyn"]?.GetValue<bool>() == true, "health must report Roslyn mode");
      Assert(!health.ContainsKey("drawingName"), "health must not inspect or guess drawing identity");
      Assert(health["activeDrawingKnown"]?.GetValue<bool>() == false && health["activeDrawing"] == null,
        "health must only repeat a remembered drawing identity and never read one itself");

      var statusAfter = PluginRuntime.GetStatus();
      Assert(statusBefore.QueueDepth == 1 && statusAfter.QueueDepth == 1,
        "health itself must not increase queue depth");
      Assert(statusAfter.OperationInProgress, "active operation must remain active during health");
      Assert(RoslynExecutor.CallCount == 1, "health and waiter must not reach Roslyn");
      Assert(Application.DocumentManager.CommandContextCallCount == commandContextsBefore,
        "health must not enter the Civil command context");
      Assert(CurrentDocument.LockCount == locksBefore, "health must not take a document lock");
      Assert(CurrentDatabase.TransactionManager.StartedCount == transactionsBefore,
        "health must not start a transaction");
    }
    finally
    {
      releaseFirst.TrySetResult();
      if (first != null) AssertResult(await first, "health-holder");
      if (waiter != null) AssertResult(await waiter, "health-waiter");
      PluginRuntime.StopServer();
    }

    AssertCleanStatus();
  }

  private static async Task ApiLookupBypassesSerializedQueueAsync()
  {
    ResetEnvironment();
    PluginRuntime.StartServer();
    var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    Task<string>? first = null;
    Task<string>? waiter = null;
    var fixtureAssembly = CreateApiLookupFixtureAssembly();
    ApiLookup.LoadedAssembliesProvider = () => new[] { fixtureAssembly };

    try
    {
      RoslynExecutor.Handler = async (code, _) =>
      {
        if (code == "api-lookup-holder") await releaseFirst.Task;
        return code;
      };

      first = Task.Run(() => SendAsync(CreateGuardedWriteRequest(
        "api-lookup-active",
        "api-lookup-holder"
      )));
      await WaitUntilAsync(() => RoslynExecutor.CallCount == 1);

      waiter = Task.Run(() => SendAsync(CreateGuardedWriteRequest(
        "api-lookup-waiter",
        "api-lookup-waiter"
      )));
      await WaitUntilAsync(() => PluginRuntime.GetStatus().QueueDepth == 1);

      var statusBefore = PluginRuntime.GetStatus();
      var commandContextsBefore = Application.DocumentManager.CommandContextCallCount;
      var locksBefore = CurrentDocument.LockCount;
      var transactionsBefore = CurrentDatabase.TransactionManager.StartedCount;

      var lookupTask = SendAsync(CreateApiLookupRequest("api-lookup", "TinSurface AddVertex", limit: 1));
      var completed = await Task.WhenAny(lookupTask, Task.Delay(TimeSpan.FromMilliseconds(500)));
      Assert(ReferenceEquals(completed, lookupTask),
        "api lookup must complete while the active Civil operation remains blocked");

      var response = JsonNode.Parse(await lookupTask)?.AsObject();
      var result = response?["result"]?.AsObject();
      Assert(result != null, "api lookup response must contain a result object");
      Assert(result!["total"]?.GetValue<int>() == 1, "token AND search must find only the matching member");
      Assert(result["returned"]?.GetValue<int>() == 1, "api lookup must honor the result limit");
      Assert(result["truncated"]?.GetValue<bool>() == false, "single matching result must not be truncated");
      var item = result["results"]?.AsArray().Single()?.AsObject();
      Assert(item?["assembly"]?.GetValue<string>() == "AeccDbMgd", "assembly matching must be case-preserving output");
      Assert(item?["type"]?.GetValue<string>() == "Fixture.Api.TinSurfaceFixture", "type metadata must be returned");
      Assert(item?["member"]?.GetValue<string>() == "void AddVertex(string vertex)",
        "member signature must include a code-useful return type and named parameter without invocation");

      var propertyResponse = JsonNode.Parse(
        await SendAsync(CreateApiLookupRequest("property-metadata", "Forbidden"))
      )?.AsObject();
      Assert(propertyResponse?["result"]?["results"]?.AsArray().Single()?.AsObject()?["member"]?.GetValue<string>() == "string Forbidden { get; }",
        "property metadata must expose its public accessors without invoking its throwing getter");

      var constructorResponse = JsonNode.Parse(
        await SendAsync(CreateApiLookupRequest("constructor-metadata", "label"))
      )?.AsObject();
      Assert(constructorResponse?["result"]?["results"]?.AsArray().Single()?.AsObject()?["member"]?.GetValue<string>() == "TinSurfaceFixture(string label)",
        "public constructors must be included with useful named parameter signatures");

      var genericResponse = JsonNode.Parse(
        await SendAsync(CreateApiLookupRequest("generic-metadata", "Project"))
      )?.AsObject();
      Assert(genericResponse?["result"]?["results"]?.AsArray().Single()?.AsObject()?["member"]?.GetValue<string>() == "static void Project<T>(ref int index, out string message)",
        "methods must include static state, generic parameters, and ref/out named parameter signatures");

      var limitedResponse = JsonNode.Parse(
        await SendAsync(CreateApiLookupRequest("limited", "TinSurface", limit: 1))
      )?.AsObject()?["result"]?.AsObject();
      var repeatedLimitedResponse = JsonNode.Parse(
        await SendAsync(CreateApiLookupRequest("limited-repeat", "TinSurface", limit: 1))
      )?.AsObject()?["result"]?.AsObject();
      Assert(limitedResponse?["total"]?.GetValue<int>() == 5,
        "type and public member metadata must both participate in search");
      Assert(limitedResponse?["returned"]?.GetValue<int>() == 1 &&
        limitedResponse?["truncated"]?.GetValue<bool>() == true,
        "api lookup limit must bound results and report truncation");
      Assert(limitedResponse?.ToJsonString() == repeatedLimitedResponse?.ToJsonString(),
        "api lookup ordering must be deterministic");

      var namespaceResponse = JsonNode.Parse(
        await SendAsync(CreateApiLookupRequest("namespace-filter", "TinSurface", @namespace: "fixture.api"))
      )?.AsObject();
      Assert(namespaceResponse?["result"]?["total"]?.GetValue<int>() > 0,
        "namespace filtering must be case-insensitive");

      var assemblyResponse = JsonNode.Parse(
        await SendAsync(CreateApiLookupRequest("assembly-filter", "TinSurface", assembly: "aeccdbmgd"))
      )?.AsObject();
      Assert(assemblyResponse?["result"]?["total"]?.GetValue<int>() > 0,
        "assembly filtering must be case-insensitive");

      AssertError(
        await SendAsync(CreateApiLookupRequest("unknown-assembly", "TinSurface", assembly: "not-allowed")),
        "CIVIL3D.INVALID_INPUT"
      );
      AssertError(await SendAsync(CreateApiLookupRequest("missing-query", null)), "CIVIL3D.INVALID_INPUT");
      AssertError(await SendAsync(CreateApiLookupRequest("invalid-limit", "TinSurface", limit: 51)), "CIVIL3D.INVALID_INPUT");

      var statusAfter = PluginRuntime.GetStatus();
      Assert(statusBefore.QueueDepth == 1 && statusAfter.QueueDepth == 1,
        "api lookup itself must not increase queue depth");
      Assert(statusAfter.OperationInProgress, "active operation must remain active during api lookup");
      Assert(RoslynExecutor.CallCount == 1, "api lookup and waiter must not reach Roslyn");
      Assert(Application.DocumentManager.CommandContextCallCount == commandContextsBefore,
        "api lookup must not enter the Civil command context");
      Assert(CurrentDocument.LockCount == locksBefore, "api lookup must not take a document lock");
      Assert(CurrentDatabase.TransactionManager.StartedCount == transactionsBefore,
        "api lookup must not start a transaction");

      ApiLookup.LoadedAssembliesProvider = () => Array.Empty<Assembly>();
      AssertError(
        await SendAsync(CreateApiLookupRequest("invalid-before-unavailable", "TinSurface", assembly: "not-allowed")),
        "CIVIL3D.INVALID_INPUT"
      );
      AssertError(await SendAsync(CreateApiLookupRequest("unavailable", "TinSurface")), "CIVIL3D.API_LOOKUP_UNAVAILABLE");
    }
    finally
    {
      ApiLookup.LoadedAssembliesProvider = null;
      releaseFirst.TrySetResult();
      if (first != null) AssertResult(await first, "api-lookup-holder");
      if (waiter != null) AssertResult(await waiter, "api-lookup-waiter");
      PluginRuntime.StopServer();
    }

    AssertCleanStatus();
  }

  private static async Task CancellationAndErrorCleanupAsync()
  {
    ResetEnvironment();
    var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    RoslynExecutor.Handler = async (code, _) =>
    {
      if (code == "hold") await releaseFirst.Task;
      if (code == "throw") throw new InvalidOperationException("expected test failure");
      return code;
    };

    var first = Task.Run(() => SendAsync(CreateGuardedWriteRequest("cancel-first", "hold")));
    await WaitUntilAsync(() => RoslynExecutor.CallCount == 1);

    using var cancellation = new CancellationTokenSource();
    var cancelledWaiter = Task.Run(() => SendAsync(
      CreateGuardedWriteRequest("cancel-waiter", "cancelled"),
      cancellation.Token
    ));
    await WaitUntilAsync(() => PluginRuntime.GetStatus().QueueDepth == 1);
    cancellation.Cancel();

    await AssertCancelledAsync(cancelledWaiter);
    var afterCancellation = PluginRuntime.GetStatus();
    Assert(afterCancellation.QueueDepth == 0, "cancelled waiter must leave the queue count");
    Assert(afterCancellation.OperationInProgress, "active holder must remain accurately active");

    releaseFirst.SetResult();
    AssertResult(await first, "hold");
    AssertCleanStatus();

    AssertError(
      await SendAsync(CreateGuardedWriteRequest("throwing-operation", "throw")),
      "CIVIL3D.TRANSACTION_FAILED"
    );
    AssertCleanStatus();
    Assert(CurrentDocument.ActiveLockCount == 0, "error must dispose the document lock");
    Assert(CurrentDatabase.TransactionManager.ActiveCount == 0, "error must dispose the transaction");

    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(code);
    AssertResult(
      await SendAsync(CreateGuardedWriteRequest("after-error", "after-error")),
      "after-error"
    );
    AssertCleanStatus();
  }

  private static async Task OperationGateLeaseDisposalAndCancellationAsync()
  {
    var gate = new SerializedOperationGate();
    var firstLease = await gate.EnterAsync("first", CancellationToken.None);
    using var cancellation = new CancellationTokenSource();
    var cancelledWaiter = gate.EnterAsync("cancelled", cancellation.Token);
    await WaitUntilAsync(() => gate.GetStatus().WaitingCount == 1);
    cancellation.Cancel();
    try
    {
      _ = await cancelledWaiter;
      throw new InvalidOperationException("cancelled gate waiter unexpectedly acquired a lease");
    }
    catch (OperationCanceledException)
    {
    }

    var afterCancellation = gate.GetStatus();
    Assert(afterCancellation.WaitingCount == 0, "cancelled entrant must leave the waiting count");
    Assert(afterCancellation.IsActive && afterCancellation.CurrentOperation == "first",
      "cancelling a waiter must not release the active lease");

    var waiter = gate.EnterAsync("waiter", CancellationToken.None);
    await WaitUntilAsync(() => gate.GetStatus().WaitingCount == 1);
    firstLease.Dispose();
    firstLease.Dispose();
    var waiterLease = await waiter.WaitAsync(TimeSpan.FromSeconds(5));
    Assert(gate.GetStatus().CurrentOperation == "waiter", "the waiter must own the gate after admission");

    var successor = gate.EnterAsync("successor", CancellationToken.None);
    await WaitUntilAsync(() => gate.GetStatus().WaitingCount == 1);
    Assert(!successor.IsCompleted, "disposing the prior lease twice must not release the waiter's lease");
    waiterLease.Dispose();
    waiterLease.Dispose();
    var successorLease = await successor.WaitAsync(TimeSpan.FromSeconds(5));
    Assert(gate.GetStatus().CurrentOperation == "successor", "the next entrant must acquire after disposal");
    successorLease.Dispose();

    var finalStatus = gate.GetStatus();
    Assert(finalStatus.WaitingCount == 0 && !finalStatus.IsActive && finalStatus.CurrentOperation == null,
      "disposing the final lease must leave the gate idle");
  }

  private static async Task GateWaitMeasurementAsync()
  {
    ResetEnvironment();
    var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    RoslynExecutor.Handler = async (code, _) =>
    {
      if (code == "measurement-holder") await releaseFirst.Task;
      return code;
    };

    var first = Task.Run(() => SendAsync(CreateGuardedWriteRequest(
      "measurement-first",
      "measurement-holder"
    )));
    await WaitUntilAsync(() => RoslynExecutor.CallCount == 1);

    var measuredRequest = CreateGuardedWriteRequest("measurement-second", "measurement-waiter");
    var parsed = JsonNode.Parse(measuredRequest)!.AsObject();
    parsed["params"]!.AsObject()[InternalBenchmarkMeasurement.ParameterName] = new JsonObject
    {
      ["schemaVersion"] = InternalBenchmarkMeasurement.SchemaVersion,
      ["correlationId"] = "run-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
    };

    var second = Task.Run(() => SendAsync(parsed.ToJsonString()));
    await WaitUntilAsync(() => PluginRuntime.GetStatus().QueueDepth == 1);
    await Task.Delay(100);
    releaseFirst.SetResult();

    await first;
    var response = JsonNode.Parse(await second)!.AsObject();
    var measuredWait = response[InternalBenchmarkMeasurement.ResponsePropertyName]?
      ["commandContextWaitMs"]?.GetValue<double>();
    Assert(measuredWait >= 50, "serialized gate wait must remain in commandContextWaitMs");
    AssertCleanStatus();
  }

  private static Database CurrentDatabase => CurrentDocument.Database;
  private static Document CurrentDocument => Application.DocumentManager.MdiActiveDocument!;

  private static IDisposable SetCompletionDiagnostics(string? value)
    => new EnvironmentVariableScope(
      OperationProgress.CompletionDiagnosticsEnvironmentVariable,
      value
    );

  private sealed class EnvironmentVariableScope : IDisposable
  {
    private readonly string _name;
    private readonly string? _previousValue;
    private bool _disposed;

    public EnvironmentVariableScope(string name, string? value)
    {
      _name = name;
      _previousValue = Environment.GetEnvironmentVariable(name);
      Environment.SetEnvironmentVariable(name, value);
    }

    public void Dispose()
    {
      if (_disposed) return;
      _disposed = true;
      Environment.SetEnvironmentVariable(_name, _previousValue);
    }
  }

  private static void ResetEnvironment(
    string? actualPath = null,
    bool? dwgTitled = null)
  {
    actualPath ??= ActualPath;
    CivilExecution.UseNativeBackendOverrideForTests = _modalHost == null;
    CivilExecution.SaveSettleOverrideForTests = CivilExecution.SaveSettleOptions.Off;
    Application.DocumentManager.BeforeCommandContextAsync = null;
    Application.DocumentManager.AfterCommandContextAsync = null;
    Application.DocumentManager.CommandContextScheduleException = null;
    Application.DocumentManager.CommandContextCompletionException = null;
    Application.DocumentManager.CommandContextScheduleOverrideAsync = null;
    Application.DocumentManager.CompleteDuringOnCompletedRegistration = false;
    Application.DocumentManager.SuppressCompletionContinuation = false;
    CommandContextAdmission.StartDeadlineOverrideForTests = null;
    CommandContextAdmission.LateFaultObserverForTests = null;
    CommandContextAdmission.NativeSampleOffsetsOverrideForTests = null;
    AssertCleanStatus();
    PluginRuntime.ResetIdempotencyForTests();
    var database = new Database
    {
      Filename = actualPath,
      FingerprintGuid = ActualFingerprint.ToString("B").ToUpperInvariant(),
    };
    Application.DocumentManager.MdiActiveDocument = new Document(database);
    _modalHost?.Attach(CurrentDocument);
    Application.DocumentManager.CommandContextDelay = TimeSpan.Zero;
    Application.DwgTitled = (dwgTitled ?? !string.IsNullOrEmpty(actualPath)) ? 1 : 0;
    Application.DbMod = 0;
    Application.TileMode = 1;
    Application.UndoCtl = 1 | 4;
    UndoWatch.Terminate();
    HostWindows.LookOverrideForTests = null;
    ActiveDrawingTracker.ResetForTests();
    CivilApplication.ActiveDocument = new CivilDocument();
    RoslynExecutor.Reset();
    DrawingChangeTracker.Reset();
    DrawingModifiedFlag.Reset();
    Application.DocumentManager.OpenDocuments.Clear();
    SideDrawing.Reset();
    DrawingSwitch.Reset();
  }

  private static JsonObject Guard(string databaseFilename, Guid fingerprintGuid)
    => new()
    {
      ["databaseFilename"] = databaseFilename,
      ["fingerprintGuid"] = fingerprintGuid.ToString("D"),
    };

  private static string CreateGuardedWriteRequest(
    string id,
    string code,
    bool saveDrawing = false)
    => CreateRequest(
      id,
      readOnly: false,
      includeExpectedDrawing: true,
      expectedDrawing: Guard(ActualPath, ActualFingerprint),
      code: code,
      saveDrawing: saveDrawing
    );

  private static string CreateIdempotentWriteRequest(
    string id,
    JsonNode? idempotencyKey,
    string code,
    bool saveDrawing = false)
  {
    var request = JsonNode.Parse(CreateGuardedWriteRequest(id, code, saveDrawing))!.AsObject();
    request["params"]!.AsObject()["idempotencyKey"] = idempotencyKey?.DeepClone();
    return request.ToJsonString();
  }

  private static string CreateIdempotentWriteRequest(
    string id,
    string idempotencyKey,
    string code,
    bool saveDrawing = false)
    => CreateIdempotentWriteRequest(
      id,
      JsonValue.Create(idempotencyKey),
      code,
      saveDrawing
    );

  private static string CreateHealthRequest(string id)
    => new JsonObject
    {
      ["jsonrpc"] = "2.0",
      ["method"] = "getCivil3DHealth",
      ["id"] = id,
    }.ToJsonString();

  private static string CreateApiLookupRequest(
    string id,
    string? query,
    string? assembly = null,
    string? @namespace = null,
    int? limit = null)
  {
    var parameters = new JsonObject();
    if (query != null) parameters["query"] = query;
    if (assembly != null) parameters["assembly"] = assembly;
    if (@namespace != null) parameters["namespace"] = @namespace;
    if (limit != null) parameters["limit"] = limit.Value;
    return new JsonObject
    {
      ["jsonrpc"] = "2.0",
      ["method"] = "apiLookup",
      ["params"] = parameters,
      ["id"] = id,
    }.ToJsonString();
  }

  private static Assembly CreateApiLookupFixtureAssembly()
  {
    var assembly = AssemblyBuilder.DefineDynamicAssembly(
      new AssemblyName("AeccDbMgd"),
      AssemblyBuilderAccess.Run
    );
    var module = assembly.DefineDynamicModule("FixtureApi");
    var type = module.DefineType("Fixture.Api.TinSurfaceFixture", TypeAttributes.Public | TypeAttributes.Class);
    var constructor = type.DefineConstructor(
      MethodAttributes.Public,
      CallingConventions.Standard,
      new[] { typeof(string) }
    );
    constructor.DefineParameter(1, ParameterAttributes.None, "label");
    constructor.GetILGenerator().Emit(OpCodes.Ret);

    var addVertex = type.DefineMethod(
      "AddVertex",
      MethodAttributes.Public,
      typeof(void),
      new[] { typeof(string) }
    );
    addVertex.DefineParameter(1, ParameterAttributes.None, "vertex");
    addVertex.GetILGenerator().Emit(OpCodes.Ret);

    var project = type.DefineMethod(
      "Project",
      MethodAttributes.Public | MethodAttributes.Static,
      CallingConventions.Standard,
      typeof(void),
      Type.EmptyTypes
    );
    project.DefineGenericParameters("T");
    project.SetParameters(typeof(int).MakeByRefType(), typeof(string).MakeByRefType());
    project.DefineParameter(1, ParameterAttributes.None, "index");
    project.DefineParameter(2, ParameterAttributes.Out, "message");
    project.GetILGenerator().Emit(OpCodes.Ret);

    var getter = type.DefineMethod(
      "get_Forbidden",
      MethodAttributes.Public | MethodAttributes.SpecialName,
      typeof(string),
      Type.EmptyTypes
    );
    var getterIl = getter.GetILGenerator();
    getterIl.Emit(OpCodes.Ldstr, "metadata lookup invoked a property getter");
    getterIl.Emit(OpCodes.Newobj, typeof(InvalidOperationException).GetConstructor(new[] { typeof(string) })!);
    getterIl.Emit(OpCodes.Throw);
    var property = type.DefineProperty("Forbidden", PropertyAttributes.None, typeof(string), Type.EmptyTypes);
    property.SetGetMethod(getter);
    _ = type.CreateType();
    return assembly;
  }

  private static string CreateRequest(
    string id,
    bool readOnly,
    bool includeExpectedDrawing = false,
    JsonNode? expectedDrawing = null,
    string code = "return-value",
    bool saveDrawing = false,
    bool resultFiles = false)
  {
    var parameters = new JsonObject
    {
      ["code"] = code,
      ["readOnly"] = readOnly,
    };
    if (resultFiles)
    {
      parameters["resultFiles"] = true;
    }
    if (includeExpectedDrawing)
    {
      parameters["expectedDrawing"] = expectedDrawing?.DeepClone();
    }
    if (saveDrawing)
    {
      parameters["saveDrawing"] = true;
    }

    return new JsonObject
    {
      ["jsonrpc"] = "2.0",
      ["method"] = "executeCode",
      ["params"] = parameters,
      ["id"] = id,
    }.ToJsonString();
  }

  private static Task<string> SendAsync(
    string request,
    CancellationToken cancellationToken = default)
    => PluginRuntime.HandleRawRequestAsync(request, cancellationToken);

  private static void AssertNoCivilResourcesOpened()
  {
    Assert(CurrentDocument.LockCount == 0, "guard failure must precede document locking");
    Assert(CurrentDatabase.TransactionManager.StartedCount == 0, "guard failure must precede transactions");
    Assert(RoslynExecutor.CallCount == 0, "guard failure must precede Roslyn execution");
  }

  private static void AssertCleanStatus()
  {
    var status = PluginRuntime.GetStatus();
    Assert(!status.OperationInProgress, "operation status must be inactive");
    Assert(status.CurrentOperation == null, "current operation must be cleared");
    Assert(status.QueueDepth == 0, "waiting count must be zero");
  }

  private static async Task<JsonObject> GetHealthAsync()
  {
    var response = JsonNode.Parse(
      await SendAsync(CreateHealthRequest($"health-{Guid.NewGuid():N}"))
    )?.AsObject();
    var health = response?["result"]?.AsObject();
    Assert(health != null, "health must return a result object");
    return health!;
  }

  private static async Task WaitForHealthStageAsync(string expectedStage)
  {
    var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
    while (true)
    {
      var health = await GetHealthAsync();
      if (health["operationStage"]?.GetValue<string>() == expectedStage) return;
      if (DateTime.UtcNow >= deadline)
      {
        throw new TimeoutException($"Timed out waiting for operation stage '{expectedStage}'.");
      }
      await Task.Delay(5);
    }
  }

  private static void AssertActiveHealth(
    JsonObject health,
    string expectedStage,
    string context)
  {
    Assert(health["operationInProgress"]?.GetValue<bool>() == true,
      $"{context}: health must remain responsive and report an active operation");
    Assert(health["currentOperation"]?.GetValue<string>() == "executeCode",
      $"{context}: health must report the active execute operation");
    Assert(health["operationStage"]?.GetValue<string>() == expectedStage,
      $"{context}: expected stage '{expectedStage}'");
    Assert(health["operationElapsedMs"]?.GetValue<double>() >= 0,
      $"{context}: operation elapsed milliseconds must be nonnegative");
    Assert(health["stageElapsedMs"]?.GetValue<double>() >= 0,
      $"{context}: stage elapsed milliseconds must be nonnegative");
  }

  private static void AssertIdleHealth(JsonObject health, string context)
  {
    Assert(health["operationInProgress"]?.GetValue<bool>() == false,
      $"{context}: health must report idle");
    Assert(health["currentOperation"] == null,
      $"{context}: idle current operation must be null");
    Assert(health["operationStage"] == null,
      $"{context}: idle operation stage must be null");
    Assert(health["operationElapsedMs"] == null,
      $"{context}: idle operation elapsed milliseconds must be null");
    Assert(health["stageElapsedMs"] == null,
      $"{context}: idle stage elapsed milliseconds must be null");
  }

  private static void AssertError(string responseText, string expectedCode)
  {
    var response = JsonNode.Parse(responseText)?.AsObject();
    Assert(response?["error"]?["code"]?.GetValue<string>() == expectedCode, $"expected {expectedCode}");
  }

  private static void AssertDispatchError(Action action, string expectedCode)
  {
    try
    {
      action();
    }
    catch (JsonRpcDispatchException ex)
    {
      Assert(ex.Code == expectedCode, $"expected {expectedCode}");
      return;
    }

    throw new InvalidOperationException($"expected {expectedCode}");
  }

  private static void AssertErrorDoesNotContain(string responseText, string forbiddenText)
  {
    var response = JsonNode.Parse(responseText)?.AsObject();
    var message = response?["error"]?["message"]?.GetValue<string>() ?? string.Empty;
    Assert(!message.Contains(forbiddenText, StringComparison.Ordinal),
      "idempotency error messages must not expose the caller key");
  }

  private static void AssertResult(string responseText, string expectedResult)
  {
    var response = JsonNode.Parse(responseText)?.AsObject();
    Assert(response?["result"]?.GetValue<string>() == expectedResult, $"expected result {expectedResult}");
  }

  private static async Task AssertCancelledAsync(Task<string> task)
  {
    try
    {
      await task;
      throw new InvalidOperationException("cancelled waiter unexpectedly completed");
    }
    catch (OperationCanceledException)
    {
      // Expected.
    }
  }

  private static async Task WaitUntilAsync(Func<bool> predicate)
  {
    var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
    while (!predicate())
    {
      if (DateTime.UtcNow >= deadline)
      {
        throw new TimeoutException("Timed out waiting for deterministic test state.");
      }
      await Task.Delay(5);
    }
  }

  private static void Assert(bool condition, string message)
  {
    if (!condition) throw new InvalidOperationException(message);
  }
}
