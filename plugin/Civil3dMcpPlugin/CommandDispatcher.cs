using System.Text.Json.Nodes;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.Civil.ApplicationServices;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

namespace Civil3DMcpPlugin;

/// <summary>
/// Routes the private JSON-RPC methods used by the MCP host.
/// </summary>
public static class CommandDispatcher
{
  public static Task<object?> DispatchAsync(
    string method,
    JsonObject? parameters,
    CancellationToken cancellationToken)
    => DispatchAsync(method, parameters, cancellationToken, null);

  internal static async Task<object?> DispatchAsync(
    string method,
    JsonObject? parameters,
    CancellationToken cancellationToken,
    InternalBenchmarkMeasurement? benchmarkMeasurement,
    OperationProgress? progress = null,
    ExecutionRecord? record = null)
  {
    return method switch
    {
      "executeCode" => await ExecuteCodeAsync(parameters, benchmarkMeasurement, progress, record, cancellationToken),
      "undoWrite" => await WriteUndo.RunAsync(
        parameters, progress, record ?? ExecutionRecord.FromRequest(parameters), cancellationToken),
      "getCivil3DHealth" => await GetHealthAsync(parameters),
      "getActiveDrawingIdentity" => await GetActiveDrawingIdentityAsync(progress, cancellationToken),
      "apiLookup" => ApiLookup.Lookup(parameters),
      "readResultPage" => await ResultPages.ReadAsync(parameters, cancellationToken),

      _ => throw new JsonRpcDispatchException(
        "CIVIL3D.INVALID_INPUT",
        $"Unknown method '{method}'. Available: executeCode, undoWrite, getCivil3DHealth, getActiveDrawingIdentity, apiLookup, readResultPage"
      ),
    };
  }

  /// <summary>
  /// Execute C# code via Roslyn in the Civil 3D context.
  /// </summary>
  private static async Task<object?> ExecuteCodeAsync(
    JsonObject? parameters,
    InternalBenchmarkMeasurement? benchmarkMeasurement,
    OperationProgress? progress,
    ExecutionRecord? record,
    CancellationToken cancellationToken)
  {
    var code = PluginRuntime.GetRequiredString(parameters, "code");
    benchmarkMeasurement?.RecordCode(code);
    var readOnly = PluginRuntime.GetOptionalBool(parameters, "readOnly") ?? false;
    var saveDrawing = PluginRuntime.GetOptionalBool(parameters, "saveDrawing") ?? false;
    if (readOnly && saveDrawing)
    {
      throw new JsonRpcDispatchException(
        "CIVIL3D.INVALID_INPUT",
        "Parameter 'saveDrawing' is only valid when readOnly is false."
      );
    }
    var drawingFile = DrawingPaths.ParseDrawingFile(parameters, readOnly);
    var expectedDrawing = DrawingGuard.Parse(parameters, required: !readOnly);
    var timeLimit = ReadScriptTimeLimit(parameters);
    // The caller can use local files or ask for an immutable page through the server.
    var resultFiles = PluginRuntime.GetOptionalBool(parameters, "resultFiles") ?? false;
    // This is only a cache hint. Values come from the original C# literals.
    string[]? queryNames = null;
    if (readOnly && parameters?["queryParameters"] is JsonArray { Count: > 0 } names &&
        names.All(n => n is JsonValue value && value.TryGetValue<string>(out _)))
      queryNames = names.Select(n => n!.GetValue<string>()).ToArray();
    ReadWriteSafetyOptions(parameters, readOnly, saveDrawing, record);
    // Keep the plugin debug output free of caller-provided description text.
    System.Diagnostics.Debug.WriteLine($"[C3D-MCP] {(readOnly ? "QUERY" : "EXECUTE")}");
    var drawingSwitch = readOnly ? null : new DrawingSwitchSlot();

    // Execute on Civil 3D main thread with proper document locking
    var result = await CivilExecution.ExecuteAsync((doc, civilDoc, db, tr) =>
    {
      if (drawingFile != null)
      {
        // A read of a saved file: the globals point at a database of its own,
        // which is closed again before the call answers.
        using var side = SideDrawing.Open(drawingFile);
        var info = side.Info with { OpenInThisCivil = ActiveDrawingTracker.IsOpen(drawingFile) };
        if (record != null) record.DrawingFile = info;
        var sideContext = new ScriptContext(doc, side.CivilDocument, side.Database, side.Transaction, drawingFile, null)
        {
          ResultFilesEnabled = resultFiles,
          QueryNames = queryNames,
        };
        return RunScript(sideContext);
      }
      return RunScript(new ScriptContext(doc, civilDoc, db, tr, null, drawingSwitch)
      {
        ResultFilesEnabled = resultFiles,
        QueryNames = queryNames,
      });
    }, write: !readOnly, expectedDrawing, benchmarkMeasurement, saveDrawing, progress, cancellationToken, record);

    if (drawingSwitch?.Request is { } request)
    {
      var report = record is { Preview: true }
        ? DrawingSwitchReport.ForPreview(request)
        : await RunDrawingSwitchAsync(request, progress);
      if (record != null) record.DrawingSwitch = report;
    }
    return result;

    System.Text.Json.Nodes.JsonNode? RunScript(ScriptContext context)
    {
      if (resultFiles)
      {
        try
        {
          context.ResultSource = new ResultSource(PluginRuntime.InstanceId, context.Database.Filename,
            context.Database.FingerprintGuid, drawingFile == null ? "active" : "saved",
            readOnly ? "read" : record?.Preview == true ? "preview" : "write", record?.WriteId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
          // A missing provenance field disables the optional snapshot only.
        }
      }
      if (!readOnly && record != null && KeptValues.KindsIn(code) is var kept and not KeptKinds.None)
      {
        // Needed when the write is taken back, and then nobody can tell them any more.
        record.KeptBefore = KeptValueReader.Read(context.Database, context.CivilDoc, kept);
      }
      try { return ExecuteAndSerialize(context); }
      finally { context.RegisterImages(); }
    }

    System.Text.Json.Nodes.JsonNode? ExecuteAndSerialize(ScriptContext context)
    {
      // Run the Roslyn script synchronously within the command context
      // (we're already on the main thread here)
      var rawResult = RoslynExecutor
        .ExecuteAsync(code, context, benchmarkMeasurement, progress, cancellationToken, timeLimit, readOnly, record?.Notes,
          preview: record is { Preview: true })
        .GetAwaiter()
        .GetResult();
      progress?.SetStage(OperationStage.SerializingResult);
      if (rawResult is ScriptContext.WriteRejection rejection)
      {
        // Still inside the transaction, where lazy diagnostic values can be
        // read safely. Do not retain Civil objects or create result files.
        var details = RoslynExecutor.RunWithScriptCancellation(
          () => ResultSerializer.Serialize(rejection.Details), cancellationToken, timeLimit);
        throw new JsonRpcDispatchException("CIVIL3D.WRITE_REJECTED",
          ExecutionRecord.ToSingleLine(rejection.Reason, 1000) ?? "The script rejected the write.")
        {
          ErrorData = details,
        };
      }
      // A lazy result runs caller code while it is serialized; keep it stoppable.
      return RoslynExecutor.RunWithScriptCancellation(
        () => ResultSerializer.Serialize(rawResult, record?.Images, resultFiles, context.ResultSource), cancellationToken, timeLimit);
    }
  }

  /// <summary>
  /// Opens or activates the drawing a write asked for, after its command has
  /// ended and while the call still holds the operation gate.
  /// </summary>
  private static async Task<DrawingSwitchReport> RunDrawingSwitchAsync(
    DrawingSwitchRequest request,
    OperationProgress? progress)
  {
    progress?.SetStage(OperationStage.SwitchingDrawing);
    var report = await DrawingSwitch.RunAsync(request, DrawingSwitch.DefaultWait).ConfigureAwait(false);
    progress?.SetStage(OperationStage.ReturningResult);
    return report;
  }

  /// <summary>
  /// Optional safety switches of a write: requireClean refuses a drawing with
  /// unsaved changes, backup copies the saved drawing file first. A backup is
  /// taken from the file on disk, so it asks for a clean drawing unless the
  /// caller explicitly sets requireClean to false. preview runs the same call
  /// without keeping anything; changeItems sizes the receipt's change list.
  /// </summary>
  internal static void ReadWriteSafetyOptions(
    JsonObject? parameters,
    bool readOnly,
    bool saveDrawing,
    ExecutionRecord? record)
  {
    var requireClean = PluginRuntime.GetOptionalBool(parameters, "requireClean");
    var backup = PluginRuntime.GetOptionalBool(parameters, "backup") ?? false;
    string? backupDirectory = null;
    var backupDirectoryNode = parameters?["backupDirectory"];
    if (backupDirectoryNode != null)
    {
      if (backupDirectoryNode is not JsonValue backupDirectoryValue
        || !backupDirectoryValue.TryGetValue<string>(out backupDirectory)
        || string.IsNullOrWhiteSpace(backupDirectory)
        || !Path.IsPathFullyQualified(backupDirectory))
      {
        throw new JsonRpcDispatchException(
          "CIVIL3D.INVALID_INPUT",
          "Parameter 'backupDirectory' must be an absolute folder path."
        );
      }
    }

    if (readOnly && (requireClean == true || backup || backupDirectory != null))
    {
      throw new JsonRpcDispatchException(
        "CIVIL3D.INVALID_INPUT",
        "Parameters 'requireClean', 'backup' and 'backupDirectory' are only valid when readOnly is false."
      );
    }
    if (backupDirectory != null && !backup)
    {
      throw new JsonRpcDispatchException(
        "CIVIL3D.INVALID_INPUT",
        "Parameter 'backupDirectory' is only valid together with backup: true."
      );
    }

    // Validated for every call, so that a typo is not silently ignored.
    var preview = PluginRuntime.GetOptionalBool(parameters, "preview") ?? false;
    var changeItems = ReadChangeItemLimit(parameters);
    if (readOnly && (preview || changeItems != null))
    {
      throw new JsonRpcDispatchException(
        "CIVIL3D.INVALID_INPUT",
        "Parameters 'preview' and 'changeItems' are only valid when readOnly is false."
      );
    }

    if (record == null) return;
    if (changeItems != null) record.ChangeItemLimit = changeItems.Value;
    record.RequireClean = requireClean ?? backup;
    record.RequireCleanFromBackup = requireClean == null && backup;
    record.Backup = backup;
    record.BackupDirectory = backupDirectory;
    record.SaveRequested = saveDrawing;
  }

  /// <summary>
  /// Optional number of objects the receipt lists by handle and name in each
  /// of its added, modified and erased groups. Zero leaves only the counts.
  /// </summary>
  internal static int? ReadChangeItemLimit(JsonObject? parameters)
  {
    var value = parameters?["changeItems"];
    if (value == null) return null;
    if (value is JsonValue jsonValue
      && jsonValue.TryGetValue<int>(out var items)
      && items >= 0
      && items <= ChangeList.MaxItemLimit)
    {
      return items;
    }
    throw new JsonRpcDispatchException(
      "CIVIL3D.INVALID_INPUT",
      $"Parameter 'changeItems' must be an integer between 0 and {ChangeList.MaxItemLimit}."
    );
  }

  /// <summary>
  /// Optional per-call script limit. Absent means the executor default; a
  /// value outside the allowed range is refused before anything runs.
  /// </summary>
  internal static TimeSpan? ReadScriptTimeLimit(JsonObject? parameters)
  {
    var value = parameters?["timeoutSeconds"];
    if (value == null) return null;
    if (value is JsonValue jsonValue
      && jsonValue.TryGetValue<int>(out var seconds)
      && seconds >= 1
      && seconds <= RoslynExecutor.MaxTimeoutSeconds)
    {
      return TimeSpan.FromSeconds(seconds);
    }
    throw new JsonRpcDispatchException(
      "CIVIL3D.INVALID_INPUT",
      $"Parameter 'timeoutSeconds' must be an integer between 1 and {RoslynExecutor.MaxTimeoutSeconds}."
    );
  }

  /// <summary>
  /// Returns listener and serialized-operation status without touching the
  /// Civil API, command context, active document, document lock, or transaction.
  /// </summary>
  private static Task<object?> GetHealthAsync(JsonObject? parameters)
  {
    var status = PluginRuntime.GetStatus();
    var observation = ActiveDrawingTracker.Current;
    var drawing = observation?.Drawing;
    // While a call of ours runs, Civil 3D is busy with that and not with a
    // modeless dialog that happens to be open: only a certain window counts.
    var ownWorkRuns = status.OperationInProgress && status.OperationStage is not
      (null or nameof(OperationStage.Dispatching) or nameof(OperationStage.WaitingForCommandContext));
    var host = HostWindows.Look(ownWorkRuns ? null : ActiveDrawingTracker.SinceLastLook);
    var lastWrite = drawing == null ? null : UndoWatch.LastWriteOf(drawing.DatabaseFilename, drawing.FingerprintGuid);
    return Task.FromResult<object?>(new
    {
      connected = true,
      listenerRunning = status.IsRunning,
      operationInProgress = status.OperationInProgress,
      currentOperation = status.CurrentOperation,
      operationStage = status.OperationStage,
      operationElapsedMs = status.OperationElapsedMs,
      stageElapsedMs = status.StageElapsedMs,
      writeStatus = PluginRuntime.InspectWrite(parameters),
      completionDiagnostics = status.CompletionDiagnostics,
      lastCompletionDiagnostics = status.LastCompletionDiagnostics,
      queueDepth = status.QueueDepth,
      instanceId = status.InstanceId,
      processId = status.ProcessId,
      port = status.Port,
      startedAtUtc = status.StartedAtUtc,
      mode = "code_execution",
      roslyn = true,
      executionBackend = CivilExecution.UseNativeBackend ? "native" : "modal",
      // Civil 3D 2025 changed from .NET 8 to .NET 10 with 2025.2.7.
      runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
      // Which drawing was active when the application was last idle. Read
      // from memory, so asking for it runs no command. False until the first
      // look; a null drawing with true means no drawing is open.
      activeDrawingKnown = observation != null,
      activeDrawing = drawing == null
        ? null
        : new
        {
          databaseFilename = drawing.DatabaseFilename,
          fingerprintGuid = drawing.FingerprintGuid,
          observedAtUtc = drawing.ObservedAtUtc,
          // As of the same look: the modified mark (0 = no unsaved changes)
          // and the command that held the command line, null when none.
          dbmod = drawing.Dbmod,
          activeCommand = drawing.ActiveCommand,
        },
      // The dialog that keeps Civil 3D from taking a command, as of now and
      // not as of the last look. Null when none was found.
      blockingWindow = host.Window == null
        ? null
        : new
        {
          title = host.Window.Title,
          text = host.Window.Text,
          buttons = host.Window.Buttons,
          certain = host.Window.Certain,
        },
      notResponding = host.NotResponding,
      // The plugin's newest write in the active drawing and whether undoWrite can take it back.
      lastWrite = lastWrite == null
        ? null
        : new
        {
          writeId = lastWrite.WriteId,
          description = lastWrite.Description,
          finishedAtUtc = lastWrite.FinishedAtUtc,
          undoable = lastWrite.Undoable,
          reason = lastWrite.Reason,
        },
      // Every drawing open in this Civil 3D as of the same look; empty until
      // the first look. openDrawingsTruncated: more were open than listed.
      openDrawings = observation?.OpenDrawings.Select(open => new
      {
        databaseFilename = open.DatabaseFilename,
        fingerprintGuid = open.FingerprintGuid,
        isActive = open.IsActive,
        isReadOnly = open.IsReadOnly,
      }).ToArray() ?? Array.Empty<object>(),
      openDrawingsTruncated = observation?.OpenDrawingsTruncated ?? false,
      build = new
      {
        commit = BuildInfo.Commit,
        dirty = BuildInfo.Dirty,
        builtAtUtc = BuildInfo.BuiltAtUtc,
      },
      features = Features,
      authorized = true,
      tokenRequired = PluginRuntime.TokenRequired,
    });
  }

  /// <summary>
  /// The health reply for a caller that did not present the session token:
  /// that a plugin is here, which session and which build. Nothing about the
  /// drawing or the running operation.
  /// </summary>
  internal static object GetLimitedHealth()
  {
    var status = PluginRuntime.GetStatus();
    return new
    {
      connected = true,
      authorized = false,
      tokenRequired = true,
      instanceId = status.InstanceId,
      processId = status.ProcessId,
      port = status.Port,
      startedAtUtc = status.StartedAtUtc,
      mode = "code_execution",
      activeDrawingKnown = false,
      build = new
      {
        commit = BuildInfo.Commit,
        dirty = BuildInfo.Dirty,
        builtAtUtc = BuildInfo.BuiltAtUtc,
      },
      features = Features,
    };
  }

  /// <summary>
  /// Optional abilities of this plugin build. The MCP host checks them before
  /// it relies on one, so that an older plugin cannot silently ignore a
  /// safety switch.
  /// </summary>
  internal static readonly string[] Features =
  {
    "activeDrawing", "writeSafety", "images", "changeList", "preview", "sessionToken", "saveSettle", "apiNotes",
    "backupThinning", "drawingFile", "drawingSwitch", "openDrawings", "resultFiles", "rejectWrite", "roadMath", "writeStatus", "resultPages",
    "queryParameters", "sectionComparison", "compactTables", "corridorCodes",
    "blockingWindow", "undoWrite", "collectionHold",
  };

  /// <summary>
  /// Returns the active drawing identity without compiling or running caller
  /// code. Unlike health, this intentionally enters the serialized Civil
  /// command context so the identity belongs to the selected live instance.
  /// </summary>
  private static async Task<object?> GetActiveDrawingIdentityAsync(
    OperationProgress? progress,
    CancellationToken cancellationToken)
  {
    return await CivilExecution.ExecuteAsync((doc, civilDoc, database, transaction) => new
    {
      instanceId = PluginRuntime.InstanceId,
      databaseFilename = database.Filename ?? string.Empty,
      fingerprintGuid = database.FingerprintGuid.ToString(),
    }, write: false, expectedDrawing: null, benchmarkMeasurement: null, progress: progress,
      commandContextStartCancellationToken: cancellationToken);
  }
}
