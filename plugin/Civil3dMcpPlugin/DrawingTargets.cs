using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Civil3DMcpPlugin;

/// <summary>
/// The saved drawing file a read call looks at instead of the active drawing
/// (input drawingFile of civil3d_query), as it was when it was read.
/// </summary>
internal sealed record DrawingFileInfo(
  string Path,
  string? FingerprintGuid,
  DateTimeOffset? FileLastWriteUtc,
  long? FileBytes,
  long ReadMs)
{
  /// <summary>Whether the file is open in this Civil 3D as well; null when not known.</summary>
  internal bool? OpenInThisCivil { get; init; }

  internal JsonObject ToJson() => new()
  {
    ["path"] = Path,
    ["fingerprintGuid"] = FingerprintGuid,
    ["fileLastWriteUtc"] = FileLastWriteUtc?.ToString("o", CultureInfo.InvariantCulture),
    ["fileBytes"] = FileBytes,
    ["readMs"] = ReadMs,
    ["openInThisCivil"] = OpenInThisCivil,
    ["state"] = OpenInThisCivil == true
      ? "saved file; the drawing is also open in this Civil 3D, and its unsaved changes there are not in this read"
      : "saved file as it is on disk",
  };
}

/// <summary>Checks of the path inputs that name a drawing file.</summary>
internal static class DrawingPaths
{
  private static readonly string[] ReadableExtensions = { ".dwg", ".dwt" };

  /// <summary>
  /// The optional drawingFile input of a read call: a full path of an
  /// existing .dwg or .dwt file. Null when the input is absent.
  /// </summary>
  internal static string? ParseDrawingFile(JsonObject? parameters, bool readOnly)
  {
    var node = parameters?["drawingFile"];
    if (node == null) return null;
    if (!readOnly)
    {
      throw new JsonRpcDispatchException(
        "CIVIL3D.INVALID_INPUT",
        "Parameter 'drawingFile' is only valid for a read (civil3d_query). A write acts on the active drawing."
      );
    }
    if (node is not JsonValue value || !value.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text))
    {
      throw new JsonRpcDispatchException("CIVIL3D.INVALID_INPUT", "Parameter 'drawingFile' must be a file path.");
    }
    var path = Normalize(text.Trim(), "drawingFile");
    if (!ReadableExtensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
    {
      throw new JsonRpcDispatchException(
        "CIVIL3D.INVALID_INPUT",
        "Parameter 'drawingFile' must name a .dwg or .dwt file."
      );
    }
    if (!File.Exists(path))
    {
      throw new JsonRpcDispatchException(
        "CIVIL3D.INVALID_INPUT",
        $"The file named by 'drawingFile' does not exist: {path}"
      );
    }
    return path;
  }

  /// <summary>A full, normalized path, or an input error naming the parameter.</summary>
  internal static string Normalize(string path, string parameterName)
  {
    if (!System.IO.Path.IsPathFullyQualified(path))
    {
      throw new JsonRpcDispatchException(
        "CIVIL3D.INVALID_INPUT",
        $"Parameter '{parameterName}' must be a full path (for example C:\\Projects\\Site.dwg)."
      );
    }
    try
    {
      return System.IO.Path.GetFullPath(path);
    }
    catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
    {
      throw new JsonRpcDispatchException(
        "CIVIL3D.INVALID_INPUT",
        $"Parameter '{parameterName}' is not a valid path: {ex.Message}"
      );
    }
  }

  internal static bool Same(string? a, string? b)
  {
    if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
    try
    {
      return string.Equals(
        System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(a)),
        System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(b)),
        StringComparison.OrdinalIgnoreCase);
    }
    catch (Exception)
    {
      return false;
    }
  }
}

/// <summary>A drawing to open or bring to the front once the call has ended.</summary>
internal sealed record DrawingSwitchRequest(string Path, bool OpenReadOnly);

/// <summary>
/// Holds the one drawing switch a write script may ask for. The plugin
/// carries it out after the call's command has ended, never inside the
/// script's transaction.
/// </summary>
internal sealed class DrawingSwitchSlot
{
  internal DrawingSwitchRequest? Request { get; private set; }

  internal string Ask(string path, bool openReadOnly)
  {
    if (Request != null)
    {
      throw new InvalidOperationException("Only one drawing switch can be asked for in one call.");
    }
    if (string.IsNullOrWhiteSpace(path))
    {
      throw new ArgumentException("The drawing path is empty.", nameof(path));
    }
    var trimmed = path.Trim();
    if (!System.IO.Path.IsPathFullyQualified(trimmed))
    {
      throw new ArgumentException($"The drawing path must be a full path: {path}", nameof(path));
    }
    var full = System.IO.Path.GetFullPath(trimmed);
    if (!string.Equals(System.IO.Path.GetExtension(full), ".dwg", StringComparison.OrdinalIgnoreCase))
    {
      throw new ArgumentException($"Only .dwg drawings can be opened or activated: {path}", nameof(path));
    }
    Request = new DrawingSwitchRequest(full, openReadOnly);
    return "Civil 3D opens or activates the drawing once this call has ended; " +
      "the receipt's drawingSwitch says what happened.";
  }
}

/// <summary>What became of a drawing switch, for the receipt.</summary>
internal sealed class DrawingSwitchReport
{
  internal const string SkippedPreview = "preview";
  internal const string SkippedNotIdle = "notIdle";

  internal required string RequestedPath { get; init; }
  internal bool OpenReadOnly { get; init; }
  /// <summary>The requested drawing is the active one now.</summary>
  internal bool Done { get; init; }
  internal bool Opened { get; init; }
  internal bool AlreadyActive { get; init; }
  internal string? Skipped { get; init; }
  internal string? Error { get; init; }
  internal string? ActiveDatabaseFilename { get; init; }
  internal string? ActiveFingerprintGuid { get; init; }
  internal bool? ActiveIsReadOnly { get; init; }
  internal long Ms { get; init; }

  internal static DrawingSwitchReport ForPreview(DrawingSwitchRequest request) => new()
  {
    RequestedPath = request.Path,
    OpenReadOnly = request.OpenReadOnly,
    Skipped = SkippedPreview,
  };

  /// <summary>
  /// Civil 3D never became idle while the call waited, so the switch was
  /// dropped before it started: nothing is left to happen later.
  /// </summary>
  internal static DrawingSwitchReport NotStarted(DrawingSwitchRequest request, TimeSpan waited) => new()
  {
    RequestedPath = request.Path,
    OpenReadOnly = request.OpenReadOnly,
    Skipped = SkippedNotIdle,
    Ms = (long)waited.TotalMilliseconds,
    Error = $"Civil 3D did not become idle within {waited.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s, " +
      "so the drawing was not switched and nothing is left pending. Call status, then ask again when Civil 3D is free.",
  };

  internal static DrawingSwitchReport Failed(DrawingSwitchRequest request, string error, long ms = 0) => new()
  {
    RequestedPath = request.Path,
    OpenReadOnly = request.OpenReadOnly,
    Error = ExecutionRecord.ToSingleLine(error, 300),
    Ms = ms,
  };

  internal JsonObject ToJson()
  {
    var json = new JsonObject
    {
      ["requested"] = RequestedPath,
      ["openReadOnly"] = OpenReadOnly,
      ["done"] = Done,
      ["opened"] = Opened,
      ["alreadyActive"] = AlreadyActive,
      ["ms"] = Ms,
    };
    if (Skipped != null) json["skipped"] = Skipped;
    if (Error != null) json["error"] = Error;
    if (ActiveDatabaseFilename != null)
    {
      json["activeDrawing"] = new JsonObject
      {
        ["databaseFilename"] = ActiveDatabaseFilename,
        ["fingerprintGuid"] = ActiveFingerprintGuid,
        ["isReadOnly"] = ActiveIsReadOnly,
      };
    }
    return json;
  }
}

/// <summary>
/// Hands work to the application's idle event and waits a limited time for it.
/// Work that has not started when the wait ends is dropped and never runs
/// later, after the caller has let go of the operation gate. Work that has
/// started is awaited to its end, so the caller keeps the gate while Civil 3D
/// is busy with it.
/// </summary>
internal sealed class IdleHandoff<TRequest, TResult> where TResult : class
{
  private readonly ConcurrentQueue<Item> _queue = new();

  /// <summary>The work's result, or null when it was dropped before it started.</summary>
  internal async Task<TResult?> SubmitAsync(TRequest request, TimeSpan wait)
  {
    var item = new Item(request);
    _queue.Enqueue(item);
    var completion = item.Completion.Task;
    if (await Task.WhenAny(completion, Task.Delay(wait)).ConfigureAwait(false) != completion &&
        item.TryDrop())
    {
      return null;
    }
    return await completion.ConfigureAwait(false);
  }

  /// <summary>Runs the work that is still waiting; called from the idle event.</summary>
  internal void RunWaiting(Func<TRequest, TResult> perform)
  {
    while (_queue.TryDequeue(out var item))
    {
      if (!item.TryStart()) continue;
      try
      {
        item.Completion.TrySetResult(perform(item.Request));
      }
      catch (Exception ex)
      {
        item.Completion.TrySetException(ex);
      }
    }
  }

  private sealed class Item(TRequest request)
  {
    private const int Waiting = 0;
    private const int Started = 1;
    private const int Dropped = 2;
    private int _state = Waiting;

    internal TRequest Request { get; } = request;
    internal TaskCompletionSource<TResult> Completion { get; } =
      new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal bool TryStart() => Interlocked.CompareExchange(ref _state, Started, Waiting) == Waiting;
    internal bool TryDrop() => Interlocked.CompareExchange(ref _state, Dropped, Waiting) == Waiting;
  }
}
