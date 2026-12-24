using System.Runtime.InteropServices;

namespace Civil3DMcpPlugin;

/// <summary>What a window says: its message and the buttons it offers.</summary>
internal sealed record WindowContent(string? Text, IReadOnlyList<string> Buttons)
{
  internal static readonly WindowContent Empty = new(null, Array.Empty<string>());
  internal bool IsEmpty => Text == null && Buttons.Count == 0;
}

/// <summary>
/// The window Civil 3D shows instead of taking commands. Title is null when
/// the window has none or could not be identified. Certain is false for a
/// dialog that is open while the main window still takes input: it can be
/// the reason, but need not be.
/// </summary>
internal sealed record BlockingWindow(string? Title, string? Text, IReadOnlyList<string> Buttons, bool Certain)
{
  /// <summary>One sentence part for a message, for example: "Options" (text: …; buttons: OK, Cancel).</summary>
  internal string Describe()
  {
    var details = new List<string>();
    if (Text != null) details.Add($"text: {Text}");
    if (Buttons.Count > 0) details.Add($"buttons: {string.Join(", ", Buttons)}");
    var name = Title == null ? "a window without a title" : $"the window \"{Title}\"";
    return details.Count == 0 ? name : $"{name} ({string.Join("; ", details)})";
  }
}

/// <summary>
/// A look at Civil 3D's windows. NotResponding: Windows has seen no reaction
/// from the main window for some seconds, so it is computing or hung.
/// </summary>
internal sealed record HostWindowState(BlockingWindow? Window, bool NotResponding)
{
  internal static readonly HostWindowState Nothing = new(null, false);
}

/// <summary>One top-level window of this process, as Windows lists it.</summary>
internal sealed record WindowFacts(
  IntPtr Handle,
  uint ThreadId,
  IntPtr Owner,
  string ClassName,
  string? Title,
  bool Enabled,
  bool ToolWindow);

/// <summary>
/// Tells which window keeps Civil 3D from taking a command. The health reply
/// and the start timeout of a command use it.
///
/// It only looks: it asks Windows for the window list, never sends a message
/// to a window and never presses a button. Every call used here returns at
/// once also when the main thread is stuck, so it runs on the listener's
/// threads and needs no command and no idle moment.
/// </summary>
internal static class HostWindows
{
  /// <summary>Set to 0 in Civil 3D's environment to switch the look at the windows off.</summary>
  internal const string EnvironmentVariable = "CIVIL3D_MCP_WINDOW_WATCH";

  private const string DialogClass = "#32770";
  private const string WpfClassPrefix = "HwndWrapper[";
  private const int MaxTitleLength = 120;
  private const int MaxTextLength = 300;
  private const int MaxButtons = 8;
  private const int MaxButtonLength = 60;
  private const int MaxChildren = 400;
  /// <summary>A dialog beside an enabled main window counts only when Civil 3D has not been idle for this long.</summary>
  internal static readonly TimeSpan QuietBeforeDoubt = TimeSpan.FromSeconds(3);

  private static readonly bool SwitchedOff = string.Equals(
    Environment.GetEnvironmentVariable(EnvironmentVariable), "0", StringComparison.Ordinal);
  private static IntPtr _mainWindow;

  /// <summary>Host-free tests say here what the look finds.</summary>
  internal static Func<HostWindowState>? LookOverrideForTests { get; set; }

  /// <summary>Main thread; the handle does not change while Civil 3D runs.</summary>
  internal static void RememberMainWindow(IntPtr handle)
  {
    if (handle != IntPtr.Zero) Volatile.Write(ref _mainWindow, handle);
  }

  internal static bool KnowsMainWindow => Volatile.Read(ref _mainWindow) != IntPtr.Zero;

  /// <summary>Never throws and never waits for the main thread.</summary>
  /// <param name="sinceIdle">How long ago Civil 3D was last idle; null when that is not known.</param>
  internal static HostWindowState Look(TimeSpan? sinceIdle)
  {
    if (LookOverrideForTests != null) return LookOverrideForTests();
    if (SwitchedOff || !OperatingSystem.IsWindows()) return HostWindowState.Nothing;
    try
    {
      var main = Volatile.Read(ref _mainWindow);
      if (main == IntPtr.Zero) return HostWindowState.Nothing;
      return LookAt(main, Environment.ProcessId, sinceIdle);
    }
    catch (Exception)
    {
      // Without an answer the reply is as it was before this look existed.
      return HostWindowState.Nothing;
    }
  }

  internal static HostWindowState LookAt(IntPtr main, int processId, TimeSpan? sinceIdle)
  {
    var mainEnabled = IsWindowEnabled(main);
    var notResponding = IsHungAppWindow(main);
    var mainThread = GetWindowThreadProcessId(main, out _);
    var windows = ListWindows((uint)processId);
    var chosen = Choose(windows, main, mainThread, mainEnabled, sinceIdle);
    if (chosen == null)
    {
      // Locked, but by nothing that could be told apart: say that much.
      return new HostWindowState(
        mainEnabled ? null : new BlockingWindow(null, null, Array.Empty<string>(), Certain: true), notResponding);
    }
    var content = ReadContent(chosen.Handle);
    if (content.IsEmpty) content = DialogTextReader.Read(chosen.Handle, chosen.Title) ?? content;
    return new HostWindowState(
      new BlockingWindow(chosen.Title, content.Text, content.Buttons, Certain: !mainEnabled), notResponding);
  }

  /// <summary>
  /// The window that waits for the user. A modal dialog disables its owner, so
  /// with a disabled main window it is the topmost enabled window that belongs
  /// to a disabled one (the innermost, when a dialog opened another). Windows
  /// come in the order from the top.
  /// </summary>
  internal static WindowFacts? Choose(
    IReadOnlyList<WindowFacts> windows, IntPtr main, uint mainThread, bool mainEnabled, TimeSpan? sinceIdle)
  {
    var candidates = windows
      .Where(window => window.Handle != main && window.Enabled && LooksLikeDialog(window))
      .ToList();
    if (mainEnabled)
    {
      // Tool palettes and modeless dialogs are open all day. One is worth
      // naming only when Civil 3D has stopped being idle behind it.
      if (sinceIdle == null || sinceIdle < QuietBeforeDoubt) return null;
      return candidates.FirstOrDefault(window =>
        window.ClassName == DialogClass && window.ThreadId == mainThread && !window.ToolWindow);
    }

    var byHandle = new Dictionary<IntPtr, WindowFacts>();
    foreach (var window in windows) byHandle[window.Handle] = window;
    return candidates.FirstOrDefault(window => BelongsToDisabled(window, byHandle, main))
      ?? candidates.FirstOrDefault(window => window.ThreadId == mainThread && !window.ToolWindow)
      ?? candidates.FirstOrDefault(window => !window.ToolWindow);
  }

  private static bool LooksLikeDialog(WindowFacts window)
    => window.Title != null
      || window.ClassName == DialogClass
      || window.ClassName.StartsWith(WpfClassPrefix, StringComparison.Ordinal);

  private static bool BelongsToDisabled(
    WindowFacts window, IReadOnlyDictionary<IntPtr, WindowFacts> byHandle, IntPtr main)
  {
    // Only called while the main window is disabled.
    var owner = window.Owner;
    if (owner == IntPtr.Zero) return false;
    return owner == main || (byHandle.TryGetValue(owner, out var facts) && !facts.Enabled);
  }

  // ── Reading Windows ──

  private static List<WindowFacts> ListWindows(uint processId)
  {
    var windows = new List<WindowFacts>();
    EnumWindows((handle, _) =>
    {
      var thread = GetWindowThreadProcessId(handle, out var owningProcess);
      if (owningProcess != processId || !IsWindowVisible(handle) || !HasArea(handle)) return true;
      windows.Add(new WindowFacts(
        handle,
        thread,
        GetWindow(handle, GwOwner),
        ReadClassName(handle),
        ExecutionRecord.ToSingleLine(ReadText(handle), MaxTitleLength),
        IsWindowEnabled(handle),
        (GetWindowLong(handle, GwlExStyle) & WsExToolWindow) != 0));
      return true;
    }, IntPtr.Zero);
    return windows;
  }

  /// <summary>
  /// The labels and push buttons of a classic dialog. Input fields are left
  /// out on purpose: what somebody is typing is nobody else's business.
  /// </summary>
  private static WindowContent ReadContent(IntPtr dialog)
  {
    var labels = new List<string>();
    var buttons = new List<string>();
    var seen = 0;
    EnumChildWindows(dialog, (handle, _) =>
    {
      if (++seen > MaxChildren) return false;
      if (!IsWindowVisible(handle)) return true;
      var className = ReadClassName(handle);
      var style = GetWindowLong(handle, GwlStyle);
      if (string.Equals(className, "Static", StringComparison.OrdinalIgnoreCase))
      {
        if (IsTextLabel(style) && ExecutionRecord.ToSingleLine(ReadText(handle), MaxTextLength) is { } label)
        {
          labels.Add(label);
        }
      }
      else if (string.Equals(className, "Button", StringComparison.OrdinalIgnoreCase)
        && IsPushButton(style) && IsWindowEnabled(handle)
        && ExecutionRecord.ToSingleLine(ReadText(handle), MaxButtonLength) is { } button)
      {
        buttons.Add(button);
      }
      return true;
    }, IntPtr.Zero);
    return Shape(labels, buttons);
  }

  /// <summary>Joins the labels, drops repeats, and cuts both lists to a size fit for a reply.</summary>
  internal static WindowContent Shape(IEnumerable<string> labels, IEnumerable<string> buttons)
  {
    var text = string.Join(" ", labels.Select(WithoutMnemonic).Distinct(StringComparer.Ordinal));
    if (text.Length > MaxTextLength) text = text[..MaxTextLength].TrimEnd() + "…";
    return new WindowContent(
      text.Length == 0 ? null : text,
      buttons.Select(WithoutMnemonic).Where(button => button.Length > 0)
        .Distinct(StringComparer.Ordinal).Take(MaxButtons).ToArray());
  }

  /// <summary>"&amp;Yes" is shown as "Yes" with an underline; "&amp;&amp;" is a real ampersand.</summary>
  internal static string WithoutMnemonic(string text)
    => text.Replace("&&", "\u0001").Replace("&", string.Empty).Replace('\u0001', '&').Trim();

  // SS_LEFT, SS_CENTER, SS_RIGHT, SS_SIMPLE, SS_LEFTNOWORDWRAP; the others draw icons and frames.
  private static bool IsTextLabel(int style) => (style & 0x1F) is 0x0 or 0x1 or 0x2 or 0xB or 0xC;

  // Push, default push, owner drawn, split and command link buttons; not check boxes, radio buttons, frames.
  private static bool IsPushButton(int style) => (style & 0xF) is 0x0 or 0x1 or 0xB or 0xC or 0xD or 0xE or 0xF;

  private static bool HasArea(IntPtr handle)
    => GetWindowRect(handle, out var rectangle)
      && rectangle.Right > rectangle.Left && rectangle.Bottom > rectangle.Top;

  /// <summary>
  /// GetWindowText would send a message to a window of the own process and so
  /// wait for a stuck main thread; this function reads the stored text.
  /// </summary>
  private static string? ReadText(IntPtr handle)
  {
    var buffer = new char[512];
    var length = InternalGetWindowText(handle, buffer, buffer.Length);
    return length > 0 ? new string(buffer, 0, length) : null;
  }

  private static string ReadClassName(IntPtr handle)
  {
    var buffer = new char[256];
    var length = GetClassName(handle, buffer, buffer.Length);
    return length > 0 ? new string(buffer, 0, length) : string.Empty;
  }

  private const uint GwOwner = 4;
  private const int GwlStyle = -16;
  private const int GwlExStyle = -20;
  private const int WsExToolWindow = 0x80;

  private delegate bool EnumWindowsCallback(IntPtr handle, IntPtr parameter);

  [StructLayout(LayoutKind.Sequential)]
  private struct Rectangle
  {
    public int Left, Top, Right, Bottom;
  }

  [DllImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);

  [DllImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsCallback callback, IntPtr parameter);

  [DllImport("user32.dll")]
  private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);

  [DllImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static extern bool IsWindowVisible(IntPtr handle);

  [DllImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static extern bool IsWindowEnabled(IntPtr handle);

  [DllImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static extern bool IsHungAppWindow(IntPtr handle);

  [DllImport("user32.dll")]
  private static extern IntPtr GetWindow(IntPtr handle, uint command);

  [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
  private static extern int GetWindowLong(IntPtr handle, int index);

  [DllImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static extern bool GetWindowRect(IntPtr handle, out Rectangle rectangle);

  [DllImport("user32.dll", CharSet = CharSet.Unicode)]
  private static extern int InternalGetWindowText(IntPtr handle, [Out] char[] text, int maxCount);

  [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)]
  private static extern int GetClassName(IntPtr handle, [Out] char[] text, int maxCount);
}
