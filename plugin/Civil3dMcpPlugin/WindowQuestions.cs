using System.Diagnostics;

namespace Civil3DMcpPlugin;

/// <summary>
/// Asks one window at a time for its content. The question can hang as long as
/// the window's own thread is stuck, so it runs on a thread of its own, the
/// caller waits a short time only, and no second question starts while one is
/// open. An answer serves again for a moment; after that the window is asked
/// anew, because a dialog can change its text and buttons, and a question that
/// failed once can succeed the next time.
/// </summary>
internal sealed class WindowQuestions(Func<IntPtr, WindowContent?> read, TimeSpan wait, TimeSpan fresh)
{
  private readonly object _sync = new();
  private (IntPtr Handle, string? Title) _asked;
  private long _askedAt;
  private Task<WindowContent?>? _question;
  private WindowContent? _previous;

  /// <summary>Null when nothing was found or the window has not answered yet.</summary>
  internal WindowContent? Ask(IntPtr handle, string? title)
  {
    Task<WindowContent?> question;
    WindowContent? previous;
    lock (_sync)
    {
      var sameWindow = _question != null && _asked == (handle, title);
      if (_question is { IsCompleted: false })
      {
        if (!sameWindow) return null;
      }
      else if (!sameWindow || Stopwatch.GetElapsedTime(_askedAt) >= fresh)
      {
        _previous = sameWindow ? _question!.Result : null;
        _asked = (handle, title);
        _askedAt = Stopwatch.GetTimestamp();
        _question = Task.Factory.StartNew(
          () => ReadSafely(handle), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
      }
      question = _question!;
      previous = _previous;
    }
    // A window that does not answer cannot have changed what it shows either.
    return question.Wait(wait) ? question.Result : previous;
  }

  private WindowContent? ReadSafely(IntPtr handle)
  {
    try
    {
      return read(handle);
    }
    catch (Exception)
    {
      // Closed in the meantime, or a window that does not take part.
      return null;
    }
  }
}
