using System.Diagnostics;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

namespace Civil3DMcpPlugin;

/// <summary>
/// Identity of the drawing that was active when it was last looked at, with
/// its modified mark (DBMOD) and the command that held the command line then.
/// Dbmod is null when it could not be read; ActiveCommand is null when no
/// command was active. CommandPrompt is what that command last wrote to the
/// command line, normally the question it waits with.
/// </summary>
internal sealed record ActiveDrawingSnapshot(
  string DatabaseFilename,
  string FingerprintGuid,
  DateTimeOffset ObservedAtUtc,
  int? Dbmod = null,
  string? ActiveCommand = null,
  string? CommandPrompt = null);

/// <summary>A drawing open in this Civil 3D, as seen in the same look.</summary>
internal sealed record OpenDrawingSnapshot(
  string DatabaseFilename,
  string FingerprintGuid,
  bool IsActive,
  bool? IsReadOnly);

/// <summary>
/// One look at the application: the active drawing, or null when none is open,
/// and every open drawing (at most <see cref="ActiveDrawingTracker.MaxOpenDrawings"/>).
/// </summary>
internal sealed record ActiveDrawingObservation(ActiveDrawingSnapshot? Drawing)
{
  internal IReadOnlyList<OpenDrawingSnapshot> OpenDrawings { get; init; } = Array.Empty<OpenDrawingSnapshot>();
  /// <summary>More drawings were open than the list holds.</summary>
  internal bool OpenDrawingsTruncated { get; init; }
}

/// <summary>
/// Remembers which drawing is active so that the health reply can say so
/// without entering a command. The MCP host uses it only to choose between
/// several running Civil 3D instances; the drawing guard still checks the real
/// active drawing immediately before any Civil API access.
///
/// The drawing is read on the main thread only: when the application becomes
/// idle (at most a few times per second) and after each MCP operation.
/// </summary>
internal static class ActiveDrawingTracker
{
  internal const int MaxOpenDrawings = 32;
  private static readonly long RefreshIntervalTicks = Stopwatch.Frequency / 4;
  private static ActiveDrawingObservation? _observation;
  private static long _lastRefreshTimestamp;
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

  /// <summary>Null until the application has been looked at once.</summary>
  internal static ActiveDrawingObservation? Current => Volatile.Read(ref _observation);

  /// <summary>How long ago the main thread last came here, normally from an idle moment; null before the first time.</summary>
  internal static TimeSpan? SinceLastLook
  {
    get
    {
      var last = Volatile.Read(ref _lastRefreshTimestamp);
      return last == 0 ? null : Stopwatch.GetElapsedTime(last);
    }
  }

  /// <summary>
  /// Whether the file was open in this Civil 3D at the last look; null when
  /// that is not known.
  /// </summary>
  internal static bool? IsOpen(string path)
  {
    var observation = Current;
    if (observation == null || observation.OpenDrawingsTruncated) return null;
    return observation.OpenDrawings.Any(drawing => DrawingPaths.Same(drawing.DatabaseFilename, path));
  }

  private static void OnIdle(object? sender, EventArgs args)
  {
    var last = Volatile.Read(ref _lastRefreshTimestamp);
    if (last != 0 && Stopwatch.GetTimestamp() - last < RefreshIntervalTicks) return;
    Refresh();
  }

  /// <summary>Main thread only.</summary>
  internal static void Refresh()
  {
    Volatile.Write(ref _lastRefreshTimestamp, Stopwatch.GetTimestamp());
    RememberMainWindow();
    try
    {
      var manager = App.DocumentManager;
      var active = manager.MdiActiveDocument;
      var database = active?.Database;
      var previous = Volatile.Read(ref _observation);
      var (openDrawings, truncated) = ReadOpenDrawings(manager, active);
      ActiveDrawingSnapshot? drawing = null;
      if (database != null)
      {
        var filename = database.Filename ?? string.Empty;
        var fingerprint = database.FingerprintGuid?.ToString() ?? string.Empty;
        var dbmod = ReadDbmod();
        var activeCommand = ReadActiveCommand();
        var commandPrompt = activeCommand == null ? null : ReadCommandPrompt();
        drawing = previous?.Drawing != null
          && string.Equals(previous.Drawing.DatabaseFilename, filename, StringComparison.Ordinal)
          && string.Equals(previous.Drawing.FingerprintGuid, fingerprint, StringComparison.Ordinal)
          && previous.Drawing.Dbmod == dbmod
          && string.Equals(previous.Drawing.ActiveCommand, activeCommand, StringComparison.Ordinal)
          && string.Equals(previous.Drawing.CommandPrompt, commandPrompt, StringComparison.Ordinal)
            ? previous.Drawing
            : new ActiveDrawingSnapshot(filename, fingerprint, DateTimeOffset.UtcNow, dbmod, activeCommand, commandPrompt);
      }
      // Keep the object when nothing changed: Idle fires very often.
      if (previous != null
        && ReferenceEquals(previous.Drawing, drawing)
        && previous.OpenDrawingsTruncated == truncated
        && previous.OpenDrawings.SequenceEqual(openDrawings))
      {
        return;
      }
      Volatile.Write(
        ref _observation,
        new ActiveDrawingObservation(drawing) { OpenDrawings = openDrawings, OpenDrawingsTruncated = truncated });
    }
    catch (Exception)
    {
      // A drawing that is just opening or closing may not be readable yet.
      // Keep the previous answer; the next idle moment tries again.
    }
  }

  /// <summary>Every open drawing, in the order Civil 3D lists them. A drawing that cannot be read yet is left out.</summary>
  private static (IReadOnlyList<OpenDrawingSnapshot> Drawings, bool Truncated) ReadOpenDrawings(
    Autodesk.AutoCAD.ApplicationServices.DocumentCollection manager,
    Autodesk.AutoCAD.ApplicationServices.Document? active)
  {
    var drawings = new List<OpenDrawingSnapshot>();
    var truncated = false;
    foreach (Autodesk.AutoCAD.ApplicationServices.Document document in manager)
    {
      if (drawings.Count >= MaxOpenDrawings)
      {
        truncated = true;
        break;
      }
      try
      {
        var database = document.Database;
        bool? readOnly = null;
        try { readOnly = document.IsReadOnly; } catch (Exception) { }
        drawings.Add(new OpenDrawingSnapshot(
          database.Filename ?? string.Empty,
          database.FingerprintGuid?.ToString() ?? string.Empty,
          ReferenceEquals(document, active),
          readOnly));
      }
      catch (Exception)
      {
        // Opening or closing; the next look sees it.
      }
    }
    return (drawings, truncated);
  }

  /// <summary>DBMOD of the active drawing: 0 when it has no unsaved changes. Null when unreadable.</summary>
  private static int? ReadDbmod()
  {
    try
    {
      return Convert.ToInt32(App.GetSystemVariable("DBMOD"), System.Globalization.CultureInfo.InvariantCulture);
    }
    catch (Exception)
    {
      return null;
    }
  }

  /// <summary>
  /// The command that holds the command line, as CMDNAMES names it (for
  /// example "PLINE"). Null when none is active. The plugin's own commands are
  /// left out: the look after an MCP operation still happens inside one.
  /// </summary>
  private static string? ReadActiveCommand()
  {
    try
    {
      var names = ExecutionRecord.ToSingleLine(App.GetSystemVariable("CMDNAMES") as string, 80);
      if (string.IsNullOrEmpty(names)) return null;
      return names.StartsWith("C3DMCP", StringComparison.OrdinalIgnoreCase) ? null : names;
    }
    catch (Exception)
    {
      return null;
    }
  }

  /// <summary>
  /// The last line a command wrote to the command line (LASTPROMPT), for
  /// example "Specify first point:". Main thread only; null when unreadable.
  /// </summary>
  internal static string? ReadCommandPrompt()
  {
    try
    {
      return ExecutionRecord.ToSingleLine(App.GetSystemVariable("LASTPROMPT") as string, 160);
    }
    catch (Exception)
    {
      return null;
    }
  }

  private static void RememberMainWindow()
  {
    if (HostWindows.KnowsMainWindow) return;
    try
    {
      HostWindows.RememberMainWindow(App.MainWindow.Handle);
    }
    catch (Exception)
    {
      // Not there yet while Civil 3D is starting; the next look asks again.
    }
  }

  internal static void ResetForTests()
  {
    Volatile.Write(ref _observation, null);
    Volatile.Write(ref _lastRefreshTimestamp, 0);
  }
}
