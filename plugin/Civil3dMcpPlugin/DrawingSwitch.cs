using System.Collections.Concurrent;
using System.Diagnostics;
using Autodesk.AutoCAD.ApplicationServices;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

namespace Civil3DMcpPlugin;

/// <summary>
/// Opens or activates a drawing for a write call that asked for it with
/// ActivateDrawingAfterCall. It runs after the call's command has ended, in
/// the application's Idle event (application context), while the call still
/// holds the operation gate, so no other request runs in between and the
/// reply can name the drawing that is active afterwards.
///
/// Seen live in Civil 3D 2025: opening (also read-only) and activating from
/// the Idle event works and takes effect at once; a switch made inside the
/// script's command takes effect only after the command, and a write that
/// switched inside its own call still wrote and saved the drawing it started
/// on. Drawings are never closed here.
/// </summary>
internal static class DrawingSwitch
{
  /// <summary>How long the call waits for the switch before it answers without it.</summary>
  internal static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(60);

  private static readonly ConcurrentQueue<Pending> Queue = new();
  private static bool _initialized;

  internal static void Initialize()
  {
    if (_initialized) return;
    _initialized = true;
    App.Idle += OnIdle;
  }

  internal static void Terminate()
  {
    if (!_initialized) return;
    App.Idle -= OnIdle;
    _initialized = false;
  }

  internal static async Task<DrawingSwitchReport> RunAsync(DrawingSwitchRequest request, TimeSpan wait)
  {
    var pending = new Pending(request);
    Queue.Enqueue(pending);
    var finished = await Task.WhenAny(pending.Completion.Task, Task.Delay(wait)).ConfigureAwait(false);
    if (finished == pending.Completion.Task) return await pending.Completion.Task.ConfigureAwait(false);
    return DrawingSwitchReport.NotFinished(request, wait);
  }

  private static void OnIdle(object? sender, EventArgs args)
  {
    while (Queue.TryDequeue(out var pending))
    {
      var watch = Stopwatch.StartNew();
      DrawingSwitchReport report;
      try
      {
        report = Perform(pending.Request, watch);
      }
      catch (Exception ex)
      {
        report = DrawingSwitchReport.Failed(pending.Request, ex.Message, watch.ElapsedMilliseconds);
      }
      // Keep the health reply's drawing identity current before the call answers.
      ActiveDrawingTracker.Refresh();
      pending.Completion.TrySetResult(report);
    }
  }

  private static DrawingSwitchReport Perform(DrawingSwitchRequest request, Stopwatch watch)
  {
    var manager = App.DocumentManager;
    if (!manager.DocumentActivationEnabled)
    {
      return DrawingSwitchReport.Failed(request,
        "Switching drawings is turned off in this Civil 3D (DocumentActivationEnabled is false). Ask the user.");
    }

    Document? target = null;
    foreach (Document document in manager)
    {
      string? filename = null;
      try { filename = document.Database.Filename; } catch (Exception) { }
      if (DrawingPaths.Same(document.Name, request.Path) || DrawingPaths.Same(filename, request.Path))
      {
        target = document;
        break;
      }
    }

    var alreadyActive = target != null && ReferenceEquals(manager.MdiActiveDocument, target);
    var opened = false;
    if (target == null)
    {
      if (!File.Exists(request.Path))
      {
        return DrawingSwitchReport.Failed(request, $"The drawing is not open and its file does not exist: {request.Path}");
      }
      if (!request.OpenReadOnly && InUseElsewhere(request.Path))
      {
        return DrawingSwitchReport.Failed(request,
          "The file is in use by another program, for example another Civil 3D, so it was not opened for writing. " +
          "Open it read-only, or ask the user.");
      }
      target = DocumentCollectionExtension.Open(manager, request.Path, request.OpenReadOnly);
      opened = true;
    }

    if (!ReferenceEquals(manager.MdiActiveDocument, target)) manager.MdiActiveDocument = target;

    var active = manager.MdiActiveDocument;
    string? activeFilename = null;
    string? activeFingerprint = null;
    bool? activeReadOnly = null;
    try
    {
      activeFilename = active?.Database.Filename;
      activeFingerprint = active?.Database.FingerprintGuid?.ToString();
      activeReadOnly = active?.IsReadOnly;
    }
    catch (Exception)
    {
      // A drawing that is just opening may not be readable yet; the reply says what is known.
    }

    return new DrawingSwitchReport
    {
      RequestedPath = request.Path,
      OpenReadOnly = request.OpenReadOnly,
      Done = active != null && ReferenceEquals(active, target),
      Opened = opened,
      AlreadyActive = alreadyActive,
      ActiveDatabaseFilename = activeFilename,
      ActiveFingerprintGuid = activeFingerprint,
      ActiveIsReadOnly = activeReadOnly,
      Ms = watch.ElapsedMilliseconds,
    };
  }

  /// <summary>
  /// Whether another program holds the file open, as Civil 3D does with every
  /// drawing it has open. Opening it for writing would then end in a dialog.
  /// </summary>
  private static bool InUseElsewhere(string path)
  {
    try
    {
      using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
      return false;
    }
    catch (IOException)
    {
      return true;
    }
    catch (UnauthorizedAccessException)
    {
      return true;
    }
  }

  private sealed class Pending(DrawingSwitchRequest request)
  {
    internal DrawingSwitchRequest Request { get; } = request;
    internal TaskCompletionSource<DrawingSwitchReport> Completion { get; } =
      new(TaskCreationOptions.RunContinuationsAsynchronously);
  }
}
