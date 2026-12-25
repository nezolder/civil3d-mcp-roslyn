using System.Globalization;
using System.Text.Json.Nodes;

namespace Civil3DMcpPlugin;

/// <summary>An operation that does not end: what the calls behind it hear, and what stays of it in the journal.</summary>
internal static partial class PluginCoreTests
{
  private static async Task CallBehindHeldOperationAsync()
  {
    ResetEnvironment();
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    RoslynExecutor.Handler = async (code, _) =>
    {
      if (code == "held") await release.Task;
      return code;
    };
    var window = new BlockingWindow("Message", "Error writing file.", ["OK"], Certain: true);
    QueueBlockWatch.LookIntervalOverrideForTests = TimeSpan.FromMilliseconds(5);
    QueueBlockWatch.PatienceOverrideForTests = TimeSpan.FromMilliseconds(60);
    try
    {
      var held = Task.Run(() => SendAsync(CreateGuardedWriteRequest("held", "held")));
      await WaitUntilAsync(() => RoslynExecutor.CallCount == 1);

      // A long operation without a window, or with one that need not be the cause, is worth waiting for.
      var patient = Task.Run(() => SendAsync(CreateRequest("patient", readOnly: true, code: "patient")));
      await WaitUntilAsync(() => PluginRuntime.GetStatus().QueueDepth == 1);
      HostWindows.LookOverrideForTests = () => new HostWindowState(window with { Certain = false }, NotResponding: true);
      await Task.Delay(150);
      Assert(!patient.IsCompleted, "a call waits as long as nothing certain holds the operation before it");

      // A window whose text changes, such as a progress window, is no reason either.
      var tick = 0;
      HostWindows.LookOverrideForTests = () => new HostWindowState(
        window with { Text = $"{Interlocked.Increment(ref tick)} %" }, NotResponding: true);
      await Task.Delay(150);
      Assert(!patient.IsCompleted, "a window that shows progress does not stop the queue");

      HostWindows.LookOverrideForTests = () => new HostWindowState(window, NotResponding: true);
      var refused = JsonNode.Parse(await patient.WaitAsync(TimeSpan.FromSeconds(5)))!["error"]!;
      var message = refused["message"]!.GetValue<string>();
      Assert(refused["code"]!.GetValue<string>() == "CIVIL3D.COMMAND_CONTEXT_TIMEOUT"
        && message.Contains("This call did not run.") && message.Contains("stage RunningScript")
        && message.Contains("the window \"Message\" (text: Error writing file.; buttons: OK) and takes no command until it is closed"),
        $"the refusal names the window and the stage, got {refused.ToJsonString()}");
      var status = PluginRuntime.GetStatus();
      Assert(status.QueueDepth == 0 && status.OperationInProgress && RoslynExecutor.CallCount == 1,
        "the refused call left the queue and never ran; the operation in front is untouched");

      // Once the window is gone the queue works as before.
      var next = Task.Run(() => SendAsync(CreateRequest("next", readOnly: true, code: "next")));
      await WaitUntilAsync(() => PluginRuntime.GetStatus().QueueDepth == 1);
      HostWindows.LookOverrideForTests = null;
      release.SetResult();
      AssertResult(await held, "held");
      AssertResult(await next, "next");
    }
    finally
    {
      release.TrySetResult();
      HostWindows.LookOverrideForTests = null;
      QueueBlockWatch.LookIntervalOverrideForTests = null;
      QueueBlockWatch.PatienceOverrideForTests = null;
    }
    AssertCleanStatus();
  }

  private static async Task WriteTraceAsync()
  {
    ClearSafetyFiles();
    ResetEnvironment();
    var directory = Path.Combine(JournalDirectory, "running");
    string[] OwnFiles() => Directory.Exists(directory) ? Directory.GetFiles(directory, PluginRuntime.InstanceId + ".*.json") : [];
    JsonObject ReadLine() => JsonNode.Parse(File.ReadAllText(OwnFiles().Single()))!["line"]!.AsObject();

    // While the script runs and while the file is saved the trace says how far the write got.
    JsonObject? running = null, saving = null;
    RoslynExecutor.Handler = (code, _) =>
    {
      running = ReadLine();
      return Task.FromResult<object?>("secret-result");
    };
    CurrentDatabase.BeforeSaveAs = () => saving = ReadLine();
    const string secretCode = "var secret = 1; return secret;";
    AssertResult(await SendAsync(CreateSafetyWriteRequest("traced", secretCode, ActualPath, p =>
    {
      p["description"] = "Traced write";
      p["saveDrawing"] = true;
    })), "secret-result");
    Assert(running!["stage"]!.GetValue<string>() == "RunningScript" && running["committed"]!.GetValue<bool>() == false
      && running["errorCode"]!.GetValue<string>() == "CIVIL3D.PROCESS_ENDED"
      && running["description"]!.GetValue<string>() == "Traced write" && running["drawing"]!.GetValue<string>() == ActualPath,
      $"the trace names the write, got {running.ToJsonString()}");
    Assert(saving!["stage"]!.GetValue<string>() == "SavingDrawing" && saving["committed"]!.GetValue<bool>()
      && saving.ContainsKey("saved") && saving["saved"] == null,
      $"during a save the change is committed and the file unknown, got {saving.ToJsonString()}");
    Assert(!saving.ToJsonString().Contains("secret", StringComparison.Ordinal), "the trace holds neither code nor result");
    Assert(OwnFiles().Length == 0 && ReadJournalLines().Length == 1, "a write that ended leaves its one line and no trace");

    // A query leaves none.
    running = null;
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>(OwnFiles().Length > 0);
    var query = JsonNode.Parse(await SendAsync(CreateRequest("untraced", readOnly: true)))!;
    Assert(query["result"]!.GetValue<bool>() == false, "a query leaves no trace");

    // A write that is just being cleaned up does not take the trace of the next one with it.
    var request = new JsonObject { ["code"] = "return 1;", ["readOnly"] = false };
    WriteTrace Run()
    {
      var progress = new OperationProgress();
      var trace = WriteTrace.Follow(ExecutionRecord.FromRequest(request), progress)!;
      progress.SetStage(OperationStage.RunningScript);
      return trace;
    }
    var ending = Run();
    var next = Run();
    Assert(OwnFiles().Length == 2, "each write has a trace of its own");
    ending.Dispose();
    Assert(OwnFiles().Length == 1, "the trace of the write that still runs stays");
    next.Dispose();
    Assert(OwnFiles().Length == 0, "and goes with it");

    // The next session writes the line of a process that is gone, and only of that one.
    ClearSafetyFiles();
    Directory.CreateDirectory(directory);
    string Leave(string name, int processId, DateTimeOffset seenUtc, string instanceId = "other")
    {
      var line = saving.DeepClone().AsObject();
      line["instanceId"] = instanceId;
      line["processId"] = processId;
      line["timeUtc"] = seenUtc.ToString("o", CultureInfo.InvariantCulture);
      var path = Path.Combine(directory, name + ".json");
      File.WriteAllText(path, new JsonObject
      {
        ["processName"] = EndpointRegistration.CurrentProcessName,
        ["line"] = line,
      }.ToJsonString());
      return path;
    }
    var seen = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
    var gone = Leave("gone", int.MaxValue - 1, seen);
    var reused = Leave("reused", Environment.ProcessId, seen);
    var own = Leave("own", Environment.ProcessId, DateTimeOffset.UtcNow, PluginRuntime.InstanceId);
    var journal = Path.Combine(JournalDirectory, "2026-03.jsonl");
    Directory.CreateDirectory(journal);
    Assert(WriteTrace.CollectEnded() == 0 && File.Exists(gone) && File.Exists(reused), "a journal that cannot be written loses no trace");
    Directory.Delete(journal);
    var foreign = Path.Combine(directory, "foreign.json");
    File.WriteAllText(foreign, "not json");
    Assert(WriteTrace.CollectEnded() == 2, "the two traces of vanished sessions are collected");
    Assert(!File.Exists(gone) && !File.Exists(reused) && File.Exists(own) && File.Exists(foreign),
      "what may still run or cannot be read stays");
    Assert(Directory.GetFiles(directory).Length == 2, "nothing else is left behind");
    var lines = File.ReadAllLines(Path.Combine(JournalDirectory, "2026-03.jsonl"));
    var found = JsonNode.Parse(lines[0])!.AsObject();
    Assert(lines.Length == 2 && found["ok"]!.GetValue<bool>() == false && found["stage"]!.GetValue<string>() == "SavingDrawing"
      && found["committed"]!.GetValue<bool>() && found["saved"] == null,
      "the line goes into the month in which the write was last seen");
    Assert(WriteTrace.CollectEnded() == 0, "a trace is collected once");

    // A folder that cannot be written changes nothing for the write.
    ClearSafetyFiles();
    Directory.CreateDirectory(JournalDirectory);
    File.WriteAllText(directory, "a file where the folder should be");
    RoslynExecutor.Handler = (code, _) => Task.FromResult<object?>("written");
    AssertResult(await SendAsync(CreateGuardedWriteRequest("untraceable", "code")), "written");
    ClearSafetyFiles();
  }
}
