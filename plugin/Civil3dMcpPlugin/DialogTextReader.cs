using System.Windows.Automation;

namespace Civil3DMcpPlugin;

/// <summary>
/// Reads the message and the buttons of a window that draws them itself (task
/// dialogs, WPF windows), where the classic child windows say nothing. It uses
/// Windows' accessibility interface, the one screen readers use.
///
/// Such a window answers from its own thread. When that thread is stuck the
/// question would wait, so it is asked on a thread of its own, the caller
/// waits a short time only, and no second question starts while one is open.
/// </summary>
internal static class DialogTextReader
{
  private static readonly TimeSpan Wait = TimeSpan.FromMilliseconds(700);
  private const int MaxElements = 200;
  private static readonly HashSet<string> TitleBarButtons = new(StringComparer.Ordinal)
  {
    "Close", "Minimize", "Maximize", "Minimize-Restore", "Maximize-Restore", "SystemMenuBar",
  };

  private static readonly object Sync = new();
  private static (IntPtr Handle, string? Title) _asked;
  private static Task<WindowContent?>? _question;

  /// <summary>Null when nothing was found or the window did not answer in time.</summary>
  internal static WindowContent? Read(IntPtr handle, string? title)
  {
    Task<WindowContent?> question;
    lock (Sync)
    {
      if (_question == null || _asked != (handle, title))
      {
        if (_question is { IsCompleted: false }) return null;
        _asked = (handle, title);
        _question = Task.Factory.StartNew(
          () => ReadElements(handle), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
      }
      question = _question;
    }
    // The answer for a window is kept, so asking again costs nothing.
    return question.Wait(Wait) ? question.Result : null;
  }

  private static WindowContent? ReadElements(IntPtr handle)
  {
    try
    {
      var request = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.None };
      request.Add(AutomationElement.NameProperty);
      request.Add(AutomationElement.ControlTypeProperty);
      request.Add(AutomationElement.AutomationIdProperty);
      request.Add(AutomationElement.IsEnabledProperty);
      var root = AutomationElement.FromHandle(handle);
      using (request.Activate())
      {
        var found = root.FindAll(TreeScope.Descendants, new OrCondition(
          new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
          new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)));
        var labels = new List<string>();
        var buttons = new List<string>();
        for (var index = 0; index < found.Count && index < MaxElements; index++)
        {
          var element = found[index].Cached;
          var name = ExecutionRecord.ToSingleLine(element.Name, 300);
          if (name == null) continue;
          if (element.ControlType == ControlType.Text) labels.Add(name);
          else if (element.IsEnabled && !TitleBarButtons.Contains(element.AutomationId)) buttons.Add(name);
        }
        var content = HostWindows.Shape(labels, buttons);
        return content.IsEmpty ? null : content;
      }
    }
    catch (Exception)
    {
      // Closed in the meantime, or a window that does not take part.
      return null;
    }
  }
}
