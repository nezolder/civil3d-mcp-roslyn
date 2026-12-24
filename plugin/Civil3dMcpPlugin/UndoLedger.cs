namespace Civil3DMcpPlugin;

/// <summary>
/// What a committed write left in the drawing, kept so that its Undo can be
/// checked. Handles only: they stay valid when objects come and go, and hold
/// nothing of the drawing open.
/// </summary>
/// <param name="FirstNewHandle">The drawing's next free handle before the write.</param>
/// <param name="EndHandle">The next free handle after it; new objects lie between the two.</param>
internal sealed record WriteFootprint(
  long FirstNewHandle,
  long EndHandle,
  int Added,
  IReadOnlyList<long> Erased,
  IReadOnlyList<long> Modified,
  bool Truncated = false)
{
  /// <summary>Name of an existing surface that the script itself changed; null when it changed none.</summary>
  internal string? ChangedSurface { get; init; }

  /// <summary>
  /// Why this write is not undone; null for a normal one. Seen on 2025.2.6:
  /// after a change of a TIN surface (a breakline, its height, its style)
  /// Civil 3D's Undo ended Civil 3D in one drawing, also without this plugin;
  /// in another it ran without a word and left the change, but not every time.
  /// </summary>
  internal string? NeverUndo => ChangedSurface is { } surface
    ? $"it changed the surface \"{surface}\", and Civil 3D 2025 cannot be trusted to undo that: it has ended, and it has " +
      "left the change in place without a word. Do not press Undo for it in Civil 3D either. Change the surface back with a new write."
    : null;

  internal bool ChangedNothing => Added == 0 && Erased.Count == 0 && Modified.Count == 0;

  /// <summary>
  /// Changes with a zoom or a pan and says nothing about the content of the
  /// drawing. The AcMapDM ones are Map 3D's display map, which every Civil 3D
  /// drawing has: seen live, a zoom, a pan and the Undo of each modify it.
  /// </summary>
  internal static bool IsView(string className) => className is
    "AcDbViewportTableRecord" or "AcDbViewportTable" or "AcMapDMMap" or "AcMapDMBaseElement";

  /// <summary>
  /// Holds other objects, and reports a change whenever something is put into
  /// it or taken out. The content raises its own event, so a changed container
  /// says something only when nothing else changed: a renamed block, say.
  /// AcDbAssocNetwork is AutoCAD's list of associative parts (dimensions,
  /// hatches): it was seen to change by itself, seconds after a rebuild.
  /// </summary>
  internal static bool IsContainer(string className) => className is
    "AcDbDictionary" or "AcDbSortentsTable" or "AcDbBlockTable" or "AcDbBlockTableRecord" or "AcDbLayerTable"
    or "AcDbAssocNetwork";

  /// <param name="touched">The objects that were in the drawing before the write and that it changed or erased.</param>
  internal static WriteFootprint Of(
    long firstNewHandle, long endHandle, int added,
    IEnumerable<(long Handle, string ClassName, bool Erased)> touched, bool truncated, int limit)
  {
    var erased = new List<long>();
    var modified = new List<long>();
    var containers = new List<long>();
    foreach (var (handle, className, isErased) in touched)
    {
      if (IsView(className)) continue;
      var target = isErased ? erased : IsContainer(className) ? containers : modified;
      if (target.Count < limit) target.Add(handle);
      else truncated = true;
    }
    // Without the containers such a write would pass for one that changed
    // nothing, and the Undo of the write before it would run over it.
    if (added == 0 && erased.Count == 0 && modified.Count == 0) modified = containers;
    return new WriteFootprint(firstNewHandle, endHandle, added, erased, modified, truncated);
  }
}

/// <summary>A write that is one Undo step in Civil 3D.</summary>
internal sealed record UndoableWrite(
  string WriteId, string? Description, DateTimeOffset FinishedAtUtc, WriteFootprint Footprint)
{
  /// <summary>Values that Civil 3D's Undo leaves as the write set them, as they were before it.</summary>
  internal KeptValues? KeptBefore { get; init; }

  /// <inheritdoc cref="WriteFootprint.NeverUndo"/>
  internal string? NeverUndo => Footprint.NeverUndo;

  /// <summary>Undo steps on top of this one that changed nothing: previews, refused writes, a zoom.</summary>
  internal int EmptyStepsAbove { get; set; }

  /// <summary>
  /// The objects it modified that nobody touched since. Only these show that a
  /// step taken back was this write: on any other object the step may be the
  /// later change.
  /// </summary>
  internal HashSet<long> Proof { get; } = new(Footprint.Modified);
}

/// <summary>The newest write of a drawing for the health reply; immutable.</summary>
internal sealed record LastWriteInfo(
  string WriteId, string? Description, DateTimeOffset FinishedAtUtc, bool Undoable, string? Reason);

/// <summary>
/// Knows which of the plugin's own writes are still the newest work in one
/// drawing. AutoCAD's Undo takes back the last step whoever made it, so a
/// write may be undone by the plugin only while nothing else happened since.
/// The first foreign command or change closes the ledger: everything below it
/// is then out of reach. In doubt it closes, because a refusal costs one
/// Ctrl+Z by hand and a wrong Undo costs somebody's work.
///
/// Holds no Autodesk object. Safe from any thread.
/// </summary>
internal sealed class UndoLedger
{
  internal const int Capacity = 20;

  internal const string ChangedAgain =
    "the objects it changed were changed again after it, by Civil 3D itself or by another add-in";

  /// <summary>
  /// Commands that look, move the view or save: an Undo step of theirs takes
  /// back nothing in the drawing. Any other command that ends closes the
  /// ledger, also one that changed no object but, say, a setting.
  /// </summary>
  private static readonly HashSet<string> PassiveCommands = new(StringComparer.OrdinalIgnoreCase)
  {
    "ZOOM", "PAN", "-PAN", "RTZOOM", "RTPAN", "REGEN", "REGENALL", "REDRAW", "REDRAWALL",
    "LIST", "DIST", "ID", "MEASUREGEOM", "PROPERTIES", "PROPERTIESCLOSE", "QSAVE",
    "TEXTSCR", "GRAPHSCR", "HELP",
    "C3DMCPSTATUS", "C3DMCPSTART", "C3DMCPSTOP", "C3DMCPRESET",
  };

  private readonly object _sync = new();
  private readonly List<UndoableWrite> _writes = new();
  /// <summary>
  /// Why a write is never undone, by its id. Kept while the drawing is open:
  /// other work after such a write closes the ledger, but a user who presses
  /// Undo often enough still reaches it.
  /// </summary>
  private readonly Dictionary<string, string> _neverUndo = new(StringComparer.OrdinalIgnoreCase);
  private string? _closedBecause;
  private string? _pendingCommand;
  private LastWriteInfo? _lastWrite;

  /// <summary>Any thread: the newest write and whether it can be undone.</summary>
  internal LastWriteInfo? LastWrite => Volatile.Read(ref _lastWrite);

  /// <summary>Nothing to watch: no write is left that could be undone.</summary>
  internal bool IsClosed { get { lock (_sync) return _writes.Count == 0; } }

  /// <summary>Somewhere on Civil 3D's Undo list is a write that must not be undone.</summary>
  internal bool HasNeverUndo { get { lock (_sync) return _neverUndo.Count > 0; } }

  /// <summary>A committed write. One that changed no object is only an empty step on the write before it.</summary>
  internal void Add(UndoableWrite write)
  {
    lock (_sync)
    {
      if (write.Footprint.ChangedNothing)
      {
        AddEmptyStep();
        return;
      }
      _closedBecause = null;
      _pendingCommand = null;
      _writes.Add(write);
      if (write.NeverUndo is { } never) _neverUndo[write.WriteId] = never;
      if (_writes.Count > Capacity) _writes.RemoveAt(0);
      Publish(write, write.NeverUndo);
    }
  }

  /// <summary>An Undo step of the plugin that left the drawing as it was.</summary>
  internal void AddEmptyStep()
  {
    lock (_sync)
    {
      if (_writes.Count > 0) _writes[^1].EmptyStepsAbove++;
    }
  }

  /// <summary>Something else happened in the drawing; no earlier write can be undone any more.</summary>
  internal void Close(string reason)
  {
    lock (_sync)
    {
      if (_writes.Count == 0) return;
      var newest = _writes[^1];
      _writes.Clear();
      _pendingCommand = null;
      _closedBecause = reason;
      Publish(newest, newest.NeverUndo ?? reason);
    }
  }

  internal void CommandStarted(string name)
  {
    lock (_sync)
    {
      if (_writes.Count == 0) return;
      if (PassiveCommands.Contains(name)) AddEmptyStep();
      else if (_pendingCommand != null) Close(AfterCommand(_pendingCommand));
      else _pendingCommand = name;
    }
  }

  internal void CommandFinished(string name)
  {
    lock (_sync)
    {
      if (_pendingCommand != null && string.Equals(_pendingCommand, name, StringComparison.OrdinalIgnoreCase))
      {
        Close(AfterCommand(name));
      }
    }
  }

  /// <summary>Esc before the command changed an object: a step that holds nothing.</summary>
  internal void CommandCancelled(string name)
  {
    lock (_sync)
    {
      if (_pendingCommand == null || !string.Equals(_pendingCommand, name, StringComparison.OrdinalIgnoreCase)) return;
      _pendingCommand = null;
      AddEmptyStep();
    }
  }

  internal void ObjectChanged(string what) => Close($"{what} was changed in the drawing after it");

  /// <summary>
  /// A change just after a write, or of a container. It is most likely Civil
  /// 3D's own update of what depends on the write, so it does not close the
  /// ledger; but it can be an add-in's step as well, so the object proves
  /// nothing any more.
  /// </summary>
  internal void ObjectFollowedUp(long handle)
  {
    lock (_sync)
    {
      if (_writes.Count == 0) return;
      var newest = _writes[^1];
      if (!newest.Proof.Remove(handle) || newest.Proof.Count > 0) return;
      if (newest.Footprint.Added == 0 && newest.Footprint.Erased.Count == 0) Close(ChangedAgain);
    }
  }

  /// <summary>The write the caller named, when it is the next one to undo; otherwise a refusal that says why not.</summary>
  internal UndoableWrite Find(string writeId)
  {
    lock (_sync)
    {
      if (_neverUndo.TryGetValue(writeId, out var never)) throw Refuse(never);
      if (_writes.Count == 0)
      {
        if (_closedBecause == null || LastWrite is not { } last || !Same(last.WriteId, writeId)) throw Unknown(writeId);
        throw Refuse($"{_closedBecause}, so Civil 3D's Undo would take that back first.{Caution}");
      }
      if (_pendingCommand != null) throw Refuse($"the command {_pendingCommand} is running in Civil 3D.{Caution}");
      var newest = _writes[^1];
      if (Same(newest.WriteId, writeId)) return newest;
      var place = _writes.FindIndex(write => Same(write.WriteId, writeId));
      if (place < 0) throw Unknown(writeId);
      if (_writes.Skip(place).LastOrDefault(write => write.NeverUndo != null) is { } fixedWrite)
      {
        throw Refuse($"a later write ({fixedWrite.WriteId}) would have to be undone first, but {fixedWrite.NeverUndo}");
      }
      throw Refuse($"a later write ({newest.WriteId}{(newest.Description == null ? "" : $", \"{newest.Description}\"")}) " +
        "came after it. Undo that one first.");
    }
  }

  /// <summary>For an answer after which somebody could go on with Undo by hand; empty when nothing speaks against that.</summary>
  internal string Caution => !HasNeverUndo ? ""
    : " Do not press Undo in Civil 3D for it either: a write of this session changed a surface in this drawing, and " +
      "undoing that can end Civil 3D. Change the drawing back with a new write.";

  /// <summary>The write is undone; the one before it is the newest again.</summary>
  internal void Remove(UndoableWrite write)
  {
    lock (_sync)
    {
      _writes.Remove(write);
      if (_writes.Count > 0) Publish(_writes[^1], _writes[^1].NeverUndo);
      else Volatile.Write(ref _lastWrite, null);
    }
  }

  internal static JsonRpcDispatchException Refuse(string reason)
    => new("CIVIL3D.UNDO_REFUSED", $"The write was not undone and nothing was changed: {reason}");

  private JsonRpcDispatchException Unknown(string writeId)
    => Refuse($"no write {writeId} is known for the active drawing in this Civil 3D session. " +
      $"Only a write that changed an object, made since the drawing was opened, can be undone.{Caution}");

  private static string AfterCommand(string name) => $"the command {name} ran in the drawing after it";

  private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

  private void Publish(UndoableWrite write, string? reason)
    => Volatile.Write(ref _lastWrite, new LastWriteInfo(
      write.WriteId, write.Description, write.FinishedAtUtc, Undoable: reason == null, Reason: reason));
}
