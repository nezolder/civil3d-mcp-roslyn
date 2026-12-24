using System.Collections.Concurrent;
using Autodesk.AutoCAD.ApplicationServices;

namespace Civil3DMcpPlugin;

// A deterministic host double for backend-independent contracts. A dedicated
// thread processes Idle, the registered entry method and a separate host-end
// event. It does not model actual AutoCAD selection, Undo or scheduling latency.
internal sealed class ModalTestHost : IDisposable
{
  private readonly ConcurrentQueue<(Document Document, string Token, string Name)> _commands = new();
  private readonly ManualResetEventSlim _stop = new();
  private readonly Thread _thread;
  private Exception? _failure;

  internal ModalTestHost()
  {
    ModalCommandAdmission.Initialize();
    _thread = new Thread(Pump) { IsBackground = true, Name = "Modal contract test host" };
    _thread.Start();
  }

  /// <summary>What AutoCAD's own commands do in a test that sends them.</summary>
  internal Dictionary<string, Func<Document, bool>> HostCommands { get; } = new(StringComparer.OrdinalIgnoreCase);

  internal void Attach(Document document)
    => document.CommandQueued = (doc, token) => _commands.Enqueue((doc, token, doc.LastQueuedCommand));

  private void Pump()
  {
    try
    {
      while (!_stop.IsSet)
      {
        Application.RaiseIdle();
        while (_commands.TryDequeue(out var command))
        {
          command.Document.Editor.CommandToken = command.Token;
          var name = command.Name.TrimStart('_', '.');
          command.Document.StartCommand(name);
          if (HostCommands.TryGetValue(name, out var run))
          {
            // One of AutoCAD's own commands, such as U; false stands for a cancelled one.
            if (run(command.Document)) command.Document.EndCommand(name);
            else command.Document.CancelCommand(name);
            continue;
          }
          // The host runs the command that was typed, as AutoCAD would.
          if (command.Name == ModalCommandAdmission.ReadCommandName) new PluginEntry().RunModalReadCommand();
          else new PluginEntry().RunModalCommand();
          command.Document.EndCommand(command.Name);
        }
        _stop.Wait(1);
      }
      Application.RaiseIdle();
    }
    catch (Exception error) { _failure = error; }
  }

  public void Dispose()
  {
    _stop.Set();
    if (!_thread.Join(TimeSpan.FromSeconds(2))) throw new InvalidOperationException("Modal test host did not stop.");
    ModalCommandAdmission.Terminate();
    _stop.Dispose();
    if (_failure != null) throw new InvalidOperationException("Modal test host failed.", _failure);
  }
}
