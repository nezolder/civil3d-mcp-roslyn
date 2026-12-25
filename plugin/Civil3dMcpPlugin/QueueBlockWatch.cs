namespace Civil3DMcpPlugin;

/// <summary>
/// Tells a call that waits for its turn when there is nothing to wait for: the
/// operation before it is held by a window that only the user can close, for
/// example an error message during a save. Without this each queued call waits
/// out its whole time limit behind that window.
///
/// Only a window that locks Civil 3D's main window counts, and only when it
/// stays there unchanged behind the same operation. One watch belongs to one
/// waiting call.
/// </summary>
internal sealed class QueueBlockWatch
{
  private static readonly TimeSpan DefaultLookInterval = TimeSpan.FromSeconds(5);
  private static readonly TimeSpan DefaultPatience = TimeSpan.FromSeconds(30);
  internal static TimeSpan? LookIntervalOverrideForTests { get; set; }
  internal static TimeSpan? PatienceOverrideForTests { get; set; }

  internal static TimeSpan LookInterval => LookIntervalOverrideForTests ?? DefaultLookInterval;
  private static TimeSpan Patience => PatienceOverrideForTests ?? DefaultPatience;

  private object? _operation;
  private string? _window;
  private long _seenSince;

  /// <summary>Null while waiting makes sense, otherwise the sentence for the caller. Never throws.</summary>
  /// <param name="operation">Identity of the running operation; a new one starts the count again.</param>
  internal string? Look(object? operation, OperationProgressSnapshot? progress, long now)
  {
    var window = HostWindows.Look(sinceIdle: null).Window is { Certain: true } found ? found.Describe() : null;
    if (operation == null || window == null
      || !ReferenceEquals(operation, _operation) || !string.Equals(window, _window, StringComparison.Ordinal))
    {
      _operation = operation;
      _window = operation == null ? null : window;
      _seenSince = now;
      return null;
    }
    if (System.Diagnostics.Stopwatch.GetElapsedTime(_seenSince, now) < Patience) return null;

    var state = progress == null
      ? string.Empty
      : FormattableString.Invariant(
        $" (stage {progress.Stage}, running for {progress.OperationElapsedMs / 1000:0} s)");
    return $"This call did not run. The operation before it{state} is held: Civil 3D shows {window} "
      + "and takes no command until it is closed. How that operation ends is not known yet; do not repeat it.";
  }
}
