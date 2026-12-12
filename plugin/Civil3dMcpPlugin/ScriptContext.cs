using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.Civil.ApplicationServices;

namespace Civil3DMcpPlugin;

/// <summary>
/// Globals exposed to Roslyn scripts. Every property here is accessible
/// directly by name in the C# code sent by the AI.
/// </summary>
public class ScriptContext
{
  private const string NoDocumentMessage =
    "Document and Editor belong to the active drawing, and this call reads the saved file named by drawingFile. " +
    "Use Database, Transaction and CivilDoc, which point at that file; DrawingFile is its path.";

  private readonly Document? _document;
  private readonly Editor? _editor;
  private readonly DrawingSwitchSlot? _drawingSwitch;
  private List<string>? _newImages;

  /// <summary>The active drawing. Not available when the call reads drawingFile.</summary>
  public Document Document => _document ?? throw new InvalidOperationException(NoDocumentMessage);
  public CivilDocument CivilDoc { get; }
  public Database Database { get; }
  public Transaction Transaction { get; }
  public RoadMath Road { get; } = new();
  // Supplied by the named-read optimization only, never by a cached script.
  internal string[]? QueryNames { get; init; }
  internal object[] QueryValues { get; set; } = Array.Empty<object>();
  /// <summary>Reads one typed argument from this execution of a named query.</summary>
  public T QueryInput<T>(int index) => (T)QueryValues[index];
  /// <summary>The active drawing's editor. Not available when the call reads drawingFile.</summary>
  public Editor Editor => _editor ?? throw new InvalidOperationException(NoDocumentMessage);

  /// <summary>
  /// The saved drawing file this read looks at instead of the active drawing
  /// (input drawingFile), or null when the call works on the active drawing.
  /// </summary>
  public string? DrawingFile { get; }

  public ScriptContext(
    Document document,
    CivilDocument civilDoc,
    Database database,
    Transaction transaction)
    : this(document, civilDoc, database, transaction, null, null)
  {
  }

  /// <summary>
  /// drawingFile set: the globals point at a database read from that file, and
  /// Document and Editor are not available. drawingSwitch set: the script may
  /// ask for one drawing to be opened or activated after the call.
  /// </summary>
  internal ScriptContext(
    Document? document,
    CivilDocument civilDoc,
    Database database,
    Transaction transaction,
    string? drawingFile,
    DrawingSwitchSlot? drawingSwitch)
  {
    _document = drawingFile == null ? document : null;
    _editor = _document?.Editor;
    CivilDoc = civilDoc;
    Database = database;
    Transaction = transaction;
    DrawingFile = drawingFile;
    _drawingSwitch = drawingSwitch;
  }

  /// <summary>
  /// Hands a PNG or JPEG file back with the result, so that the assistant
  /// sees it: <c>return new { sheet = name, picture = ImageFile(path) };</c>.
  /// At most four images per result, two megabytes each.
  /// </summary>
  public ScriptImage ImageFile(string path) => new(path);

  /// <summary>
  /// A new file path in the plugin's own image folder, for a picture or PDF
  /// that only has to live until it is returned. Unedited generated files
  /// can be removed after a day. Extension: png, jpg, jpeg or pdf.
  /// </summary>
  public string NewImagePath(string extension = "png")
  {
    var path = ScriptImages.NewPath(extension, DateTime.Now);
    (_newImages ??= new()).Add(path);
    return path;
  }

  // ImageFile can also point at existing user files. Only paths handed
  // out as temporary output by this call belong to the plugin.
  internal void RegisterImages()
  {
    if (_newImages == null) return;
    foreach (var path in _newImages) ScratchFiles.Remember(path);
  }

  /// <summary>
  /// Whether this call can produce result files for local use or snapshot pages.
  /// </summary>
  public bool ResultFilesEnabled { get; internal init; }
  internal ResultSource? ResultSource { get; set; }

  /// <summary>
  /// Writes a long list to a JSON Lines file in the plugin's result folder,
  /// one row per line converted like a result, and returns a short summary
  /// to put in the result instead of the rows:
  /// <c>{file, rows, columns, sample (first 5 rows), summary (per column: count, empty, min, max, distinct)}</c>.
  /// <c>return SaveTable("points", rows);</c> The assistant reads or searches
  /// the file for details. Files there are removed after three days. When the
  /// client cannot read local files nothing is written: <c>file</c> is null
  /// and the first 1000 rows come back under <c>items</c>.
  /// </summary>
  public Dictionary<string, object?> SaveTable(string name, System.Collections.IEnumerable rows)
    => ResultFiles.SaveTable(name, rows, ResultFilesEnabled, DateTime.Now, ResultSource);

  /// <summary>
  /// With compact enabled, omit the sample and generic statistics of an
  /// on-disk table when a script supplies its own engineering summary.
  /// The normal inline fallback is unchanged when files are disabled.
  /// </summary>
  public Dictionary<string, object?> SaveTable(string name, System.Collections.IEnumerable rows, bool compact)
    => ResultFiles.SaveTable(name, rows, ResultFilesEnabled, DateTime.Now, ResultSource, compact);

  /// <summary>
  /// Return this marker from a write to refuse it before commit, save and
  /// drawing switch. Only the marker has this meaning. A plain object with
  /// fields named success or error remains an ordinary script result.
  /// </summary>
  public object RejectWrite(string reason, object? details = null) => new WriteRejection(reason, details);

  internal sealed record WriteRejection(string Reason, object? Details);

  /// <summary>
  /// Asks Civil 3D to open or bring to the front the drawing at this full .dwg
  /// path once this write call has ended: the call's own changes go to the
  /// drawing it started on, and the receipt's drawingSwitch says which drawing
  /// is active afterwards. A drawing that is not open yet is opened read-only
  /// unless openReadOnly is false. Drawings are never closed. One switch per
  /// call; a preview does not switch.
  /// </summary>
  public string ActivateDrawingAfterCall(string path, bool openReadOnly = true)
  {
    if (_drawingSwitch == null)
    {
      throw new InvalidOperationException(
        "Switching drawings needs a write call (civil3d_execute); a read does not change the active drawing.");
    }
    return _drawingSwitch.Ask(path, openReadOnly);
  }
}
