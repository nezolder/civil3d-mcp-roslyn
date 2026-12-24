using System.Text.Json.Nodes;
using Autodesk.AutoCAD.ApplicationServices;

namespace Civil3DMcpPlugin;

/// <summary>Which window is named, and where: the choice among given windows, the health reply and the start timeout.</summary>
internal static partial class PluginCoreTests
{
  private const int MainFrame = 1;
  private const uint MainThread = 7;

  private static WindowFacts FakeWindow(
    int handle, int owner, string? title, string className = "#32770", bool enabled = true, bool tool = false, uint thread = MainThread)
    => new(new IntPtr(handle), thread, new IntPtr(owner), className, title, enabled, tool);

  private static string? Chosen(bool mainEnabled, double? idleSeconds, params WindowFacts[] windows)
    => HostWindows.Choose(windows, new IntPtr(MainFrame), MainThread, mainEnabled,
      idleSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null)?.Title;

  private static Task HostWindowChoiceAsync()
  {
    var main = FakeWindow(MainFrame, 0, "Autodesk Civil 3D 2025 - [Plan.dwg]", "AfxFrameOrView", enabled: false);
    var palette = FakeWindow(20, MainFrame, "Toolspace", tool: true);
    var options = FakeWindow(30, MainFrame, "Options", enabled: false);
    var question = FakeWindow(31, 30, "Are you sure?");
    var wpf = FakeWindow(32, MainFrame, "Create Alignment", "HwndWrapper[Civil;;1]");
    var foreignThread = FakeWindow(40, 0, "Add-in window", "WindowsForms10.Window", thread: 9);

    Assert(Chosen(false, 0, wpf, main) == "Create Alignment", "a WPF dialog that locks the main window is named");
    Assert(Chosen(false, 0, question, options, main) == "Are you sure?", "the innermost of two dialogs waits for the user");
    Assert(Chosen(false, 0, FakeWindow(50, 0, null, "GhostHelper"), question, options, main) == "Are you sure?",
      "a nameless helper window is passed over");
    Assert(Chosen(false, 0, foreignThread, main) == "Add-in window", "any other enabled window is better than none");
    Assert(Chosen(false, 0, main) == null, "a locked main window without a dialog names nothing");

    var free = main with { Enabled = true };
    var modeless = FakeWindow(60, MainFrame, "Find and Replace");
    Assert(Chosen(true, 0.2, modeless, palette, free) == null, "a modeless dialog in normal work is no reason");
    Assert(Chosen(true, null, modeless, free) == null, "without a known idle moment nothing is suspected");
    Assert(Chosen(true, 10, palette, modeless, free) == "Find and Replace",
      "behind a Civil 3D that is no longer idle an open dialog may be the reason");
    Assert(Chosen(true, 10, palette, free) == null, "a palette is never suspected");

    var content = HostWindows.Shape(
      ["Do you want to save &changes?", "Do you want to save &changes?", "R&&D"], ["&Yes", "&No", "", "&No"]);
    Assert(content.Text == "Do you want to save changes? R&D" && content.Buttons.SequenceEqual(["Yes", "No"]),
      "labels and buttons are read as the user sees them");
    Assert(HostWindows.Shape([new string('x', 900)], []).Text!.Length <= 301, "a long text is cut");
    Assert(HostWindows.Look(TimeSpan.FromSeconds(60)) == HostWindowState.Nothing
      || OperatingSystem.IsWindows(), "without Windows nothing is claimed");
    return Task.CompletedTask;
  }

  private static Task WindowQuestionsAsync()
  {
    var (first, second) = (new IntPtr(1), new IntPtr(2));
    var asked = 0;
    Func<WindowContent?> answer = () => new WindowContent("Step 1", ["Next"]);
    using var release = new ManualResetEventSlim();
    WindowQuestions Asking(TimeSpan wait, TimeSpan fresh) => new(_ =>
    {
      Interlocked.Increment(ref asked);
      return answer();
    }, wait, fresh);

    var kept = Asking(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5));
    Assert(kept.Ask(first, "Setup")?.Text == "Step 1" && kept.Ask(first, "Setup")?.Text == "Step 1" && asked == 1,
      "an answer serves again for a moment");
    Assert(kept.Ask(second, "Setup")?.Text == "Step 1" && asked == 2, "another window is asked for itself");

    var again = Asking(TimeSpan.FromSeconds(10), TimeSpan.Zero);
    answer = () => throw new InvalidOperationException("not ready");
    Assert(again.Ask(first, "Setup") == null, "a failed question has no answer");
    answer = () => new WindowContent("Step 1", ["Next"]);
    Assert(again.Ask(first, "Setup")?.Text == "Step 1", "and is asked again");
    answer = () => new WindowContent("Step 2", ["Finish"]);
    Assert(again.Ask(first, "Setup") is { Text: "Step 2" } changed && changed.Buttons.SequenceEqual(["Finish"]),
      "a dialog that changed its text and buttons is read anew");

    var stuck = Asking(TimeSpan.FromMilliseconds(50), TimeSpan.Zero);
    answer = () => new WindowContent("Step 1", ["Next"]);
    for (var i = 0; i < 100 && stuck.Ask(first, "Setup") == null; i++) Thread.Sleep(20);
    answer = () => { release.Wait(); return null; };
    asked = 0;
    Assert(stuck.Ask(first, "Setup")?.Text == "Step 1" && stuck.Ask(first, "Setup")?.Text == "Step 1",
      "a window that does not answer still shows what it said before");
    Assert(stuck.Ask(second, "Other") == null && asked <= 1, "no second question starts while one is open");
    release.Set();
    return Task.CompletedTask;
  }

  private static async Task BlockingWindowInRepliesAsync()
  {
    ResetEnvironment();
    ActiveDrawingTracker.Refresh();
    var quiet = await GetHealthAsync();
    Assert(quiet.AsObject().ContainsKey("blockingWindow") && quiet["blockingWindow"] == null
      && quiet["notResponding"]!.GetValue<bool>() == false && quiet["lastWrite"] == null, "nothing to report");

    var window = new BlockingWindow("Security - Unsigned File", "Load once?", ["Load Once", "Do Not Load"], Certain: true);
    HostWindows.LookOverrideForTests = () => new HostWindowState(window, NotResponding: true);
    Application.CmdNames = "PLINE";
    Application.LastPrompt = "Specify start point: ";
    ActiveDrawingTracker.Refresh();
    var health = await GetHealthAsync();
    var named = health["blockingWindow"]!;
    Assert(named["title"]!.GetValue<string>() == window.Title && named["text"]!.GetValue<string>() == "Load once?"
      && named["buttons"]!.AsArray().Count == 2 && named["certain"]!.GetValue<bool>()
      && health["notResponding"]!.GetValue<bool>(), $"health names the window, got {health.ToJsonString()}");
    Assert(health["activeDrawing"]!["commandPrompt"]!.GetValue<string>() == "Specify start point:",
      "health repeats what the running command asks for");

    ModalCommandAdmission.Initialize();
    CivilExecution.UseNativeBackendOverrideForTests = false;
    ModalCommandAdmission.StartDeadlineOverrideForTests = TimeSpan.FromMilliseconds(30);
    try
    {
      var blocked = JsonNode.Parse(await SendAsync(CreateRequest("blocked", readOnly: true)))!["error"]!;
      Assert(blocked["code"]!.GetValue<string>() == "CIVIL3D.COMMAND_CONTEXT_TIMEOUT"
        && blocked["message"]!.GetValue<string>().Contains(
          "the window \"Security - Unsigned File\" (text: Load once?; buttons: Load Once, Do Not Load) and takes no command until it is closed"),
        $"the start timeout names the window, got {blocked.ToJsonString()}");

      HostWindows.LookOverrideForTests = () => new HostWindowState(window with { Certain = false }, NotResponding: false);
      CurrentDocument.Editor.IsQuiescent = false;
      var asking = SendAsync(CreateRequest("asking", readOnly: true));
      await Task.Delay(5);
      Application.RaiseIdle();
      var message = JsonNode.Parse(await asking)!["error"]!["message"]!.GetValue<string>();
      Assert(message.Contains("active command: PLINE; it asks: Specify start point:")
        && message.Contains("Also open there: the window \"Security - Unsigned File\""),
        $"a waiting command is named with its question, a doubtful window only beside it, got {message}");
    }
    finally
    {
      ModalCommandAdmission.StartDeadlineOverrideForTests = null;
      Application.RaiseIdle();
      ModalCommandAdmission.Terminate();
      HostWindows.LookOverrideForTests = null;
      Application.CmdNames = string.Empty;
      Application.LastPrompt = string.Empty;
    }
  }
}
