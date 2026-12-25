using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Civil3DMcpPlugin;

/// <summary>
/// Leaves a trace of a write that never ends. The journal line of a write is
/// written when the write is over, so a write during which Civil 3D crashed,
/// or was ended because it hung in a save, would leave none. While a write runs, a small file
/// next to the journal holds the line to be written in that case; the write
/// removes it at its end. The next Civil 3D session with the plugin moves what
/// a vanished process left behind into the journal.
///
/// The file is rewritten only at the few stages after which the answer to
/// "was it committed?" changes. Like the journal it holds no code, result or
/// object name, and no failure here changes the outcome of a write.
/// </summary>
internal sealed class WriteTrace : IDisposable
{
  internal const string ProcessEndedCode = "CIVIL3D.PROCESS_ENDED";
  private const string FolderName = "running";
  private const int MaxFileBytes = 16_384;
  private const int MaxFilesToInspect = 64;

  private readonly ExecutionRecord _record;
  private readonly string _path;
  private bool _written;

  private WriteTrace(ExecutionRecord record, string path)
  {
    _record = record;
    _path = path;
  }

  internal static string ResolveDirectory() => Path.Combine(WriteJournal.ResolveDirectory(), FolderName);

  /// <summary>Follows one write through its stages. Only one runs at a time, so one file per session is enough.</summary>
  internal static WriteTrace? Follow(ExecutionRecord? record, OperationProgress progress)
  {
    if (record is not { IsWrite: true }) return null;
    var trace = new WriteTrace(record, Path.Combine(ResolveDirectory(), PluginRuntime.InstanceId + ".json"));
    progress.StageReached = trace.Reached;
    return trace;
  }

  private void Reached(OperationStage stage)
  {
    // Null: not known. The record itself learns of the commit only after the save.
    bool? committed, saved = false;
    switch (stage)
    {
      case OperationStage.RunningScript:
        committed = false;
        break;
      case OperationStage.CommittingTransaction or OperationStage.UndoingWrite:
        committed = null;
        break;
      case OperationStage.SavingDrawing:
        committed = true;
        saved = null;
        break;
      case OperationStage.WaitingForCommandContextCompletion or OperationStage.SettlingSave:
        committed = _record.CommitOutcome;
        saved = _record.Saved;
        break;
      default:
        return;
    }
    try
    {
      var line = WriteJournal.CreateLine(_record, ProcessEndedCode, durationMs: null, DateTimeOffset.UtcNow);
      line["committed"] = committed;
      line["saved"] = saved;
      line["stage"] = stage.ToString();
      var content = new JsonObject
      {
        ["processName"] = EndpointRegistration.CurrentProcessName,
        ["line"] = line,
      }.ToJsonString(WriteJournal.JsonOptions);
      Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
      var temporaryPath = _path + ".tmp";
      File.WriteAllText(temporaryPath, content, new UTF8Encoding(false));
      File.Move(temporaryPath, _path, overwrite: true);
      _written = true;
    }
    catch (Exception)
    {
      // Best effort: the write goes on without a trace.
    }
  }

  /// <summary>The write is over and has its journal line.</summary>
  public void Dispose()
  {
    if (!_written) return;
    try { File.Delete(_path); }
    catch (Exception)
    {
      // The next write of this session overwrites it.
    }
  }

  /// <summary>
  /// Writes the journal lines of writes whose process is gone. A write that
  /// still runs in another Civil 3D, also one that hangs, is left alone.
  /// </summary>
  internal static int CollectEnded()
  {
    var collected = 0;
    try
    {
      var directory = ResolveDirectory();
      if (!Directory.Exists(directory)) return 0;
      foreach (var path in Directory.EnumerateFiles(directory, "*.json").Take(MaxFilesToInspect).ToArray())
      {
        if (TryCollect(path)) collected++;
      }
    }
    catch (Exception)
    {
      // Looking back is optional; starting the plugin is not.
    }
    return collected;
  }

  private static bool TryCollect(string path)
  {
    try
    {
      if (new FileInfo(path).Length > MaxFileBytes) return false;
      var content = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
      if (content?["line"] is not JsonObject line) return false;
      var instanceId = line["instanceId"]?.GetValue<string>();
      var processId = line["processId"]?.GetValue<int>() ?? 0;
      if (processId <= 0 || instanceId == PluginRuntime.InstanceId
        || !DateTimeOffset.TryParse(line["timeUtc"]?.GetValue<string>(), CultureInfo.InvariantCulture,
          DateTimeStyles.RoundtripKind, out var lastSeenUtc))
      {
        return false;
      }
      // This process is another session than the one that wrote the file, so its id was used again.
      if (processId != Environment.ProcessId && EndpointRegistration.IsRecordedProcessRunning(
        processId, lastSeenUtc, content["processName"]?.GetValue<string>()))
      {
        return false;
      }
      // Two sessions can start at once: the one that gets the file writes the line.
      var taken = $"{path}.{PluginRuntime.InstanceId}.taken";
      File.Move(path, taken);
      WriteJournal.AppendLine(line, lastSeenUtc);
      File.Delete(taken);
      return true;
    }
    catch (Exception)
    {
      // Unreadable, foreign or locked files are left alone.
      return false;
    }
  }
}
