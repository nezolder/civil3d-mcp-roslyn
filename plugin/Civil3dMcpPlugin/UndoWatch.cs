using System.Diagnostics;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using AcDbObject = Autodesk.AutoCAD.DatabaseServices.DBObject;
using SettingChangedEventArgs = Autodesk.AutoCAD.DatabaseServices.SystemVariableChangedEventArgs;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

namespace Civil3DMcpPlugin;

/// <summary>
/// Keeps the <see cref="UndoLedger"/> of each drawing up to date and runs an
/// Undo of the plugin's own write.
///
/// It listens to a drawing only after the plugin wrote to it, and only until
/// something else happens there: a command the plugin did not start, an edit
/// from a palette (AutoCAD calls it a modeless operation), or any object
/// changed outside the plugin's own commands. Main thread only, except
/// <see cref="LastWriteOf"/>.
/// </summary>
internal static class UndoWatch
{
  /// <summary>
  /// Civil 3D goes on updating dependent objects just after a write or a save
  /// (seen live 40-60 ms after it). Those changes do not count as other work,
  /// but an object changed then no longer shows whose step an Undo took back.
  /// </summary>
  internal static TimeSpan FollowUp { get; set; } = TimeSpan.FromSeconds(3);

  private static readonly List<Watched> Drawings = new();
  private static bool _ownCommandRunning;
  private static long _followUpUntil;

  /// <summary>Whether the drawing's notifications may be used; without them nobody can tell whose the last step is.</summary>
  private static bool EventsAllowed => !string.Equals(
    Environment.GetEnvironmentVariable(DrawingChangeTracker.EventsEnvironmentVariable), "0", StringComparison.Ordinal);

  // ── What the plugin does itself ──

  internal static void OwnCommandStarted() => _ownCommandRunning = true;

  /// <param name="write">Its changes can have a follow-up.</param>
  internal static void OwnCommandEnded(bool write)
  {
    _ownCommandRunning = false;
    if (write) ExpectFollowUp();
  }

  internal static void ExpectFollowUp()
    => _followUpUntil = Stopwatch.GetTimestamp() + (long)(FollowUp.TotalSeconds * Stopwatch.Frequency);

  /// <summary>
  /// Called at the end of every request that ran under the write command,
  /// which leaves one Undo step whether or not anything was kept.
  /// </summary>
  /// <param name="write">The committed write; null when nothing was committed.</param>
  /// <param name="unknown">Why nobody can say what the step holds; null when that is known.</param>
  internal static void RecordStep(Document document, UndoableWrite? write, string? unknown)
  {
    var watched = Find(document);
    if (unknown != null)
    {
      watched?.Ledger.Close(unknown);
      return;
    }
    if (write == null)
    {
      watched?.Ledger.AddEmptyStep();
      return;
    }
    if (!EventsAllowed) return;
    if (watched == null)
    {
      watched = new Watched(document);
      Drawings.Add(watched);
      if (Drawings.Count == 1) App.DocumentManager.DocumentToBeDestroyed += OnDocumentToBeDestroyed;
    }
    watched.Listen();
    watched.Ledger.Add(write);
  }

  internal static UndoLedger? LedgerOf(Document document) => Find(document)?.Ledger;

  internal static bool Enabled => EventsAllowed;

  /// <summary>Any thread: the newest write in that drawing; null when there is none.</summary>
  internal static LastWriteInfo? LastWriteOf(string databaseFilename, string fingerprintGuid)
  {
    var published = Volatile.Read(ref _published);
    foreach (var (filename, fingerprint, ledger) in published)
    {
      if (string.Equals(filename, databaseFilename, StringComparison.OrdinalIgnoreCase)
        && string.Equals(fingerprint, fingerprintGuid, StringComparison.OrdinalIgnoreCase))
      {
        return ledger.LastWrite;
      }
    }
    return null;
  }

  private static (string Filename, string Fingerprint, UndoLedger Ledger)[] _published = [];

  /// <summary>Drawings can be renamed by a save, so the names are read again after each request.</summary>
  internal static void Publish()
  {
    if (Drawings.Count == 0 && _published.Length == 0) return;
    var list = new List<(string, string, UndoLedger)>(Drawings.Count);
    foreach (var watched in Drawings)
    {
      try
      {
        var database = watched.Document.Database;
        list.Add((database.Filename ?? string.Empty, database.FingerprintGuid?.ToString() ?? string.Empty, watched.Ledger));
      }
      catch (Exception)
      {
        // A drawing that is just closing has no last write to offer.
      }
    }
    Volatile.Write(ref _published, list.ToArray());
  }

  /// <summary>
  /// Starts the Undo of the newest write: call it inside the plugin's own read
  /// command, which leaves no Undo step. The Undo command runs right after it.
  /// </summary>
  internal static UndoRun Start(Document document, UndoableWrite write)
  {
    var watched = Find(document) ?? throw UndoLedger.Refuse("the drawing is no longer watched.");
    var run = new UndoRun(document, write, watched.Ledger);
    watched.Run = run;
    try
    {
      run.Begin();
    }
    catch (Exception)
    {
      // A run that never started would go on taking the notifications for its
      // own, and the ledger would miss what others do from here on.
      watched.Run = null;
      throw;
    }
    return run;
  }

  internal static void Terminate()
  {
    foreach (var watched in Drawings.ToArray()) watched.Dispose();
    if (Drawings.Count > 0) App.DocumentManager.DocumentToBeDestroyed -= OnDocumentToBeDestroyed;
    Drawings.Clear();
    Publish();
  }

  private static Watched? Find(Document document)
    => Drawings.FirstOrDefault(watched => ReferenceEquals(watched.Document, document) || watched.Document.Equals(document));

  private static void OnDocumentToBeDestroyed(object? sender, DocumentCollectionEventArgs args)
  {
    try
    {
      if (args.Document is not { } document || Find(document) is not { } watched) return;
      watched.Dispose();
      Drawings.Remove(watched);
      if (Drawings.Count == 0) App.DocumentManager.DocumentToBeDestroyed -= OnDocumentToBeDestroyed;
      Publish();
    }
    catch (Exception)
    {
      // Never let a notification handler throw into the host.
    }
  }

  /// <summary>One drawing the plugin wrote to, with the handlers on it.</summary>
  private sealed class Watched : IDisposable
  {
    private bool _listening;
    private bool _stopping;
    internal Document Document { get; }
    internal UndoLedger Ledger { get; } = new();
    internal UndoRun? Run { get; set; }

    internal Watched(Document document) => Document = document;

    internal void Listen()
    {
      if (_listening) return;
      _listening = true;
      Document.CommandWillStart += OnCommandWillStart;
      Document.CommandEnded += OnCommandEnded;
      Document.CommandCancelled += OnCommandCancelled;
      Document.CommandFailed += OnCommandFailed;
      Document.ModelessOperationWillStart += OnModelessOperation;
      var database = Document.Database;
      database.ObjectAppended += OnObjectChanged;
      database.ObjectModified += OnObjectChanged;
      database.ObjectErased += OnObjectErased;
      database.ObjectUnappended += OnObjectChanged;
      database.ObjectReappended += OnObjectChanged;
      database.SystemVariableChanged += OnSettingChanged;
    }

    public void Dispose()
    {
      Run?.DrawingClosed();
      Run = null;
      StopListening();
    }

    /// <summary>
    /// With nothing left to undo the handlers would only cost time in somebody
    /// else's work. They are taken off at the next idle moment, not inside
    /// the notification that is just running.
    /// </summary>
    private void StopWhenIdle()
    {
      if (_stopping || !Ledger.IsClosed) return;
      _stopping = true;
      App.Idle += OnIdle;
    }

    private void OnIdle(object? sender, EventArgs args)
    {
      App.Idle -= OnIdle;
      _stopping = false;
      if (Ledger.IsClosed && ActiveRun == null) StopListening();
    }

    private void StopListening()
    {
      if (!_listening) return;
      _listening = false;
      try
      {
        Document.CommandWillStart -= OnCommandWillStart;
        Document.CommandEnded -= OnCommandEnded;
        Document.CommandCancelled -= OnCommandCancelled;
        Document.CommandFailed -= OnCommandFailed;
        Document.ModelessOperationWillStart -= OnModelessOperation;
        var database = Document.Database;
        database.ObjectAppended -= OnObjectChanged;
        database.ObjectModified -= OnObjectChanged;
        database.ObjectErased -= OnObjectErased;
        database.ObjectUnappended -= OnObjectChanged;
        database.ObjectReappended -= OnObjectChanged;
        database.SystemVariableChanged -= OnSettingChanged;
      }
      catch (Exception)
      {
        // A drawing that is going away has dropped its handlers already.
      }
    }

    private UndoRun? ActiveRun => Run is { IsFinished: false } run ? run : null;

    private static bool IsOwn(string name)
      => name is ModalCommandAdmission.CommandName or ModalCommandAdmission.ReadCommandName;

    private void OnCommandWillStart(object? sender, CommandEventArgs args) => Guarded(() =>
    {
      if (Ledger.IsClosed || ActiveRun != null || IsOwn(args.GlobalCommandName)) return;
      Ledger.CommandStarted(args.GlobalCommandName);
    });

    private void OnCommandEnded(object? sender, CommandEventArgs args) => Guarded(() =>
    {
      if (ActiveRun is { } run) run.CommandEnded(args.GlobalCommandName);
      else if (!Ledger.IsClosed) Ledger.CommandFinished(args.GlobalCommandName);
    });

    private void OnCommandCancelled(object? sender, CommandEventArgs args) => Guarded(() =>
    {
      if (ActiveRun is { } run) run.CommandBroken(args.GlobalCommandName);
      else if (!Ledger.IsClosed) Ledger.CommandCancelled(args.GlobalCommandName);
    });

    private void OnCommandFailed(object? sender, CommandEventArgs args) => Guarded(() =>
    {
      if (ActiveRun is { } run) run.CommandBroken(args.GlobalCommandName);
      else if (!Ledger.IsClosed) Ledger.CommandFinished(args.GlobalCommandName);
    });

    private void OnModelessOperation(object? sender, ModelessOperationEventArgs args) => Guarded(() =>
    {
      if (Ledger.IsClosed || ActiveRun != null) return;
      Ledger.Close("something was edited in the drawing from a palette after it");
    });

    private void OnObjectErased(object? sender, ObjectErasedEventArgs args) => Changed(args?.DBObject);
    private void OnObjectChanged(object? sender, ObjectEventArgs args) => Changed(args?.DBObject);

    /// <summary>
    /// A setting kept in the drawing, such as the current layer. Civil 3D
    /// changes some on its own, so outside an Undo it is no sign of work.
    /// </summary>
    private void OnSettingChanged(object? sender, SettingChangedEventArgs args) => ActiveRun?.SettingChanged(args?.Name);

    /// <summary>Runs inside Civil 3D's own notifications, possibly very often: decide at once and touch little.</summary>
    private void Changed(AcDbObject? changed)
    {
      var run = ActiveRun;
      if (run == null && (Ledger.IsClosed || _ownCommandRunning)) return;
      try
      {
        if (changed == null) return;
        var id = changed.ObjectId;
        if (id.IsNull) return;
        var className = id.ObjectClass?.Name ?? "An object";
        if (WriteFootprint.IsView(className)) return;
        if (run != null)
        {
          run.ObjectTouched(id.Handle.Value, className);
        }
        else
        {
          var expected = WriteFootprint.IsContainer(className) || Stopwatch.GetTimestamp() <= _followUpUntil;
          if (expected) Ledger.ObjectFollowedUp(id.Handle.Value);
          else Ledger.ObjectChanged($"{className} {id.Handle}");
          StopWhenIdle();
        }
      }
      catch (Exception)
      {
        // Never let a notification handler throw into the host.
      }
    }

    private void Guarded(Action action)
    {
      try
      {
        action();
        StopWhenIdle();
      }
      catch (Exception)
      {
        // Never let a notification handler throw into the host.
      }
    }
  }
}

internal enum UndoOutcome
{
  /// <summary>The write is taken back.</summary>
  Undone,
  /// <summary>The steps that were undone held no change, so the write is still there.</summary>
  NothingFound,
  /// <summary>The step was somebody else's; REDO has put it back.</summary>
  PutBack,
  /// <summary>Civil 3D broke off, or the state could not be read. Nobody can say what the drawing holds.</summary>
  Uncertain,
}

/// <summary>What is left of a write in the drawing.</summary>
internal readonly record struct WriteTraces(int AddedPresent, int ErasedMissing, IReadOnlyDictionary<string, int> AddedByType);

/// <summary>
/// One Undo of one write. AutoCAD's U takes back one step, so U is sent until
/// a step changed something; then the drawing is compared with what the write
/// had left. If the step was not the write, REDO puts it back at once. It is
/// driven by the end events of those commands, because no other command may
/// come between an U and its REDO.
/// </summary>
internal sealed class UndoRun
{
  /// <summary>Steps without a change that nobody announced, such as a view change with the mouse wheel.</summary>
  private const int SpareSteps = 3;
  private const int MaxSteps = 60;

  private readonly Document _document;
  private readonly UndoableWrite _write;
  private readonly UndoLedger _ledger;
  private readonly HashSet<long> _modified;
  private readonly HashSet<long> _touched = new();
  private readonly TaskCompletionSource<UndoOutcome> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
  private WriteTraces _before;
  /// <summary>The first few things the step changed, for the message when it was not the write.</summary>
  private readonly List<string> _changed = new();
  private const int MaxNamed = 3;
  private bool _redoing;

  internal UndoRun(Document document, UndoableWrite write, UndoLedger ledger)
  {
    _document = document;
    _write = write;
    _ledger = ledger;
    _modified = new HashSet<long>(write.Footprint.Modified);
  }

  internal Task<UndoOutcome> Completion => _completion.Task;
  internal bool IsFinished => _completion.Task.IsCompleted;
  internal int Steps { get; private set; }
  /// <summary>What of the write is still there after the Undo.</summary>
  internal WriteTraces Left { get; private set; }
  /// <summary>How many of the objects the write modified were changed by the Undo.</summary>
  internal int Reverted => _modified.Count(_touched.Contains);

  /// <summary>No spare step when a change of a surface lies somewhere below: one U too many would reach it.</summary>
  private int StepLimit => Math.Min(MaxSteps, 1 + _write.EmptyStepsAbove + (_ledger.HasNeverUndo ? 0 : SpareSteps));

  internal void Begin()
  {
    _before = DrawingChangeTracker.FindTraces(_document.Database, _write.Footprint);
    if (!HasTraces && _write.Proof.Count == 0)
    {
      throw UndoLedger.Refuse(_modified.Count == 0
        ? "what it added or erased is no longer as it left it."
        : $"{UndoLedger.ChangedAgain}, so nobody can tell which Undo step is the write.");
    }
    SendUndo();
  }

  /// <summary>Something the write added or erased can still be seen in the drawing.</summary>
  private bool HasTraces => _before.AddedPresent > 0 || _before.ErasedMissing > 0;

  /// <summary>
  /// Whether the step just taken back was the write. A write is one step, so
  /// what it added or erased must have gone back with it. A changed object
  /// alone says so only when the write is the last one that changed it.
  /// </summary>
  private bool WasTheWrite => HasTraces
    ? Left.AddedPresent < _before.AddedPresent || Left.ErasedMissing < _before.ErasedMissing
    : _write.Proof.Overlaps(_touched);

  internal void ObjectTouched(long handle, string className)
  {
    if (_touched.Add(handle)) Name($"{className} {new Handle(handle)}");
  }

  /// <summary>The step held a setting of the drawing, so it is not an empty one that may be passed over.</summary>
  internal void SettingChanged(string? name) => Name($"the setting {name}");

  private void Name(string what)
  {
    if (_changed.Count < MaxNamed && !_changed.Contains(what)) _changed.Add(what);
  }

  /// <summary>What the foreign step changed, for example: AcDbLine 2F, the setting CLAYER.</summary>
  internal string ForeignStep { get; private set; } = string.Empty;

  private void StartStep()
  {
    _touched.Clear();
    _changed.Clear();
  }

  internal void CommandEnded(string name)
  {
    if (_redoing)
    {
      if (IsRedo(name)) FinishRedo();
      return;
    }
    if (!string.Equals(name, "U", StringComparison.OrdinalIgnoreCase)) return;
    try
    {
      Left = DrawingChangeTracker.FindTraces(_document.Database, _write.Footprint);
    }
    catch (Exception)
    {
      Finish(UndoOutcome.Uncertain);
      return;
    }
    if (WasTheWrite)
    {
      Finish(UndoOutcome.Undone);
      return;
    }
    if (_changed.Count == 0)
    {
      if (Steps < StepLimit) SendUndo();
      else Finish(UndoOutcome.NothingFound);
      return;
    }
    _redoing = true;
    ForeignStep = string.Join(", ", _changed);
    StartStep();
    Send("_.REDO");
  }

  /// <summary>Cancelled or failed; the plugin's own commands around it do not count.</summary>
  internal void CommandBroken(string name)
  {
    if (string.Equals(name, "U", StringComparison.OrdinalIgnoreCase) || IsRedo(name)) Finish(UndoOutcome.Uncertain);
  }

  internal void DrawingClosed() => Finish(UndoOutcome.Uncertain);

  /// <summary>The wait ended; a command that still arrives changes the answer no more.</summary>
  internal void GiveUp() => Finish(UndoOutcome.Uncertain);

  private void FinishRedo() => Finish(_changed.Count > 0 ? UndoOutcome.PutBack : UndoOutcome.Uncertain);

  private void Finish(UndoOutcome outcome)
  {
    if (!_completion.TrySetResult(outcome)) return;
    UndoWatch.ExpectFollowUp();
    if (outcome == UndoOutcome.Undone) _ledger.Remove(_write);
    else _ledger.Close("an Undo of it did not find it as the last step");
  }

  private void SendUndo()
  {
    Steps++;
    StartStep();
    Send("_.U");
  }

  private void Send(string command) => _document.SendStringToExecute(command + "\n", false, false, false);

  private static bool IsRedo(string name)
    => string.Equals(name, "REDO", StringComparison.OrdinalIgnoreCase)
      || string.Equals(name, "MREDO", StringComparison.OrdinalIgnoreCase);
}
