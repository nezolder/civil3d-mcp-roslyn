namespace Civil3DMcpPlugin;

public sealed class RpcTcpServer
{
  public static bool ThrowOnStart { get; set; }
  public static bool ThrowAddressInUseOnDefaultPort { get; set; }
  private readonly int _requestedPort;

  public RpcTcpServer(
    int port,
    Func<string, CancellationToken, Task<string>> handler)
  {
    _requestedPort = port;
  }

  public int BoundPort { get; private set; }

  public void Start()
  {
    if (ThrowOnStart) throw new InvalidOperationException("expected listener start failure");
    if (ThrowAddressInUseOnDefaultPort && _requestedPort == PluginRuntime.DefaultPort)
    {
      throw new System.Net.Sockets.SocketException(
        (int)System.Net.Sockets.SocketError.AddressAlreadyInUse
      );
    }
    BoundPort = _requestedPort == 0 ? 48123 : _requestedPort;
  }

  public void Stop() { }
}

/// <summary>
/// Stands in for the reader of corridor targets and the like. A test says
/// what the drawing holds at each reading: before the call, after it was
/// taken back, and after the values were set back.
/// </summary>
internal static class KeptValueReader
{
  public static Queue<KeptValues> Readings { get; } = new();
  public static List<string> Calls { get; } = new();

  internal static KeptValues Read(
    Autodesk.AutoCAD.DatabaseServices.Database database, Autodesk.Civil.ApplicationServices.CivilDocument civilDocument, KeptKinds kinds)
  {
    Calls.Add($"read {kinds}, transactions {database.TransactionManager.ActiveCount}");
    return Readings.Dequeue();
  }

  internal static KeptOutcome SetBack(
    Autodesk.AutoCAD.DatabaseServices.Database database, Autodesk.Civil.ApplicationServices.CivilDocument civilDocument, KeptValues before)
  {
    Calls.Add($"set back {before.Kinds}, transactions {database.TransactionManager.ActiveCount}, "
      + $"locks {Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument!.ActiveLockCount}");
    return KeptValues.Outcome(before, Readings.Dequeue(), Readings.Dequeue());
  }
}

/// <summary>
/// Stands in for the tracker that reads the drawing through the Autodesk API.
/// A test says what the "script" changed; the double records how it was used.
/// </summary>
internal sealed class DrawingChangeTracker : IDisposable
{
  /// <summary>Fills the list of the next tracked write; null means nothing changed.</summary>
  public static Action<ChangeList>? Changes { get; set; }
  public static bool FailToStart { get; set; }
  /// <summary>What the check after a failed script finds; null means the check itself failed.</summary>
  public static int? LeftAfterFailure { get; set; } = 0;
  public static int FailedCount { get; private set; }
  public static int StartCount { get; private set; }
  public static int DisposeCount { get; private set; }
  public static int? LastItemLimit { get; private set; }
  public static bool? LastPreview { get; private set; }
  public static bool? LastCommitted { get; private set; }
  /// <summary>Transactions that were open when the tracker was told the script had ended.</summary>
  public static int? ActiveTransactionsAtCapture { get; private set; }
  /// <summary>Transactions still open when the result was read back; must be zero.</summary>
  public static int? ActiveTransactionsAtFinish { get; private set; }

  internal const string EventsEnvironmentVariable = "CIVIL3D_MCP_CHANGE_EVENTS";
  /// <summary>What the next committed writes left; null as when it could not be read.</summary>
  public static Func<WriteFootprint?>? NextFootprint { get; set; }
  /// <summary>What of a write the drawing still shows.</summary>
  public static Func<WriteFootprint, WriteTraces>? Traces { get; set; }
  internal WriteFootprint? Footprint { get; private set; }

  internal static WriteTraces FindTraces(
    Autodesk.AutoCAD.DatabaseServices.Database database, WriteFootprint footprint)
    => Traces!(footprint);

  private readonly Autodesk.AutoCAD.DatabaseServices.Database _database;
  private readonly int _itemLimit;

  private DrawingChangeTracker(Autodesk.AutoCAD.DatabaseServices.Database database, int itemLimit)
  {
    _database = database;
    _itemLimit = itemLimit;
  }

  internal static DrawingChangeTracker? Start(
    Autodesk.AutoCAD.DatabaseServices.Database database, int itemLimit)
  {
    StartCount++;
    LastItemLimit = itemLimit;
    return FailToStart ? null : new DrawingChangeTracker(database, itemLimit);
  }

  internal void BeforeTransactionEnds(
    Autodesk.AutoCAD.DatabaseServices.Transaction transaction, bool preview)
  {
    LastPreview = preview;
    ActiveTransactionsAtCapture = _database.TransactionManager.ActiveCount;
  }

  internal ChangeList? Finish(bool committed, bool preview)
  {
    LastCommitted = committed;
    ActiveTransactionsAtFinish = _database.TransactionManager.ActiveCount;
    if (!committed && !preview) return null;
    if (committed) Footprint = NextFootprint?.Invoke();
    var list = new ChangeList(_itemLimit) { Preview = preview };
    Changes?.Invoke(list);
    if (preview) list.LeftAfterPreview ??= 0;
    return list;
  }

  internal ChangeList FinishFailed()
  {
    FailedCount++;
    ActiveTransactionsAtFinish = _database.TransactionManager.ActiveCount;
    return ChangeList.AfterFailure(LeftAfterFailure);
  }

  public void Dispose() => DisposeCount++;

  public static void Reset()
  {
    LeftAfterFailure = 0;
    NextFootprint = null;
    Traces = null;
    FailedCount = 0;
    Changes = null;
    FailToStart = false;
    StartCount = 0;
    DisposeCount = 0;
    LastItemLimit = null;
    LastPreview = null;
    LastCommitted = null;
    ActiveTransactionsAtCapture = null;
    ActiveTransactionsAtFinish = null;
  }
}

/// <summary>
/// Stand-in for the plugin's DrawingModifiedFlag: takes the test drawing's
/// DBMOD back to zero and counts the calls.
/// </summary>
internal static class DrawingModifiedFlag
{
  public static int ClearCount { get; private set; }
  public static bool Fail { get; set; }

  internal static bool TryClear(Autodesk.AutoCAD.DatabaseServices.Database database)
  {
    ClearCount++;
    if (Fail) return false;
    Autodesk.AutoCAD.ApplicationServices.Application.DbMod = 0;
    return true;
  }

  public static void Reset()
  {
    ClearCount = 0;
    Fail = false;
  }
}

/// <summary>Stands in for the accessibility reader, which exists on Windows only.</summary>
internal static class DialogTextReader
{
  internal static WindowContent? Read(IntPtr handle, string? title) => null;
}

public static class RoslynExecutor
{
  private static int _activeCount;
  private static int _callCount;
  private static int _maxActiveCount;

  public const int MaxTimeoutSeconds = 1_800;

  public static Func<string, ScriptContext, Task<object?>> Handler { get; set; } =
    (_, _) => Task.FromResult<object?>("ok");

  /// <summary>Notes the real executor would find for a script; none by default.</summary>
  internal static Func<string, IEnumerable<ApiNote>>? NoteHandler { get; set; }

  /// <summary>Script limit the dispatcher passed on the most recent call.</summary>
  public static TimeSpan? LastTimeLimit { get; private set; }

  /// <summary>Whether the most recent call came from civil3d_query.</summary>
  public static bool? LastReadOnly { get; private set; }

  /// <summary>Whether the most recent call was a write preview.</summary>
  public static bool? LastPreview { get; private set; }

  public static int ActiveCount => Volatile.Read(ref _activeCount);
  public static int CallCount => Volatile.Read(ref _callCount);
  public static int MaxActiveCount => Volatile.Read(ref _maxActiveCount);

  internal static async Task<object?> ExecuteAsync(
    string code,
    ScriptContext context,
    InternalBenchmarkMeasurement? benchmarkMeasurement,
    OperationProgress? progress = null,
    CancellationToken cancellationToken = default,
    TimeSpan? timeLimit = null,
    bool readOnly = false,
    List<ApiNote>? apiNotes = null,
    bool preview = false)
  {
    LastTimeLimit = timeLimit;
    LastReadOnly = readOnly;
    LastPreview = preview;
    if (apiNotes != null && NoteHandler != null) apiNotes.AddRange(NoteHandler(code));
    progress?.SetStage(OperationStage.RunningScript);
    Interlocked.Increment(ref _callCount);
    var active = Interlocked.Increment(ref _activeCount);
    SetMaximum(active);
    try
    {
      return await Handler(code, context);
    }
    finally
    {
      Interlocked.Decrement(ref _activeCount);
    }
  }

  internal static T RunWithScriptCancellation<T>(
    Func<T> action,
    CancellationToken cancellationToken,
    TimeSpan? timeLimit = null)
    => action();

  public static void Reset()
  {
    Volatile.Write(ref _activeCount, 0);
    Volatile.Write(ref _callCount, 0);
    Volatile.Write(ref _maxActiveCount, 0);
    Handler = (_, _) => Task.FromResult<object?>("ok");
    NoteHandler = null;
    LastTimeLimit = null;
  }

  private static void SetMaximum(int candidate)
  {
    while (true)
    {
      var observed = Volatile.Read(ref _maxActiveCount);
      if (candidate <= observed) return;
      if (Interlocked.CompareExchange(ref _maxActiveCount, candidate, observed) == observed)
      {
        return;
      }
    }
  }
}

/// <summary>
/// Stands in for reading a saved drawing file into a side database: a stub
/// database named after the file, or the failure the test sets.
/// </summary>
internal sealed class SideDrawing : IDisposable
{
  public static int OpenCount { get; private set; }
  public static int DisposeCount { get; private set; }
  public static string? LastPath { get; private set; }
  public static SideDrawing? Last { get; private set; }
  public static string FingerprintGuid { get; set; } = "side-fingerprint";
  public static JsonRpcDispatchException? Failure { get; set; }

  internal Autodesk.AutoCAD.DatabaseServices.Database Database { get; }
  internal Autodesk.AutoCAD.DatabaseServices.Transaction Transaction { get; }
  internal Autodesk.Civil.ApplicationServices.CivilDocument CivilDocument { get; } = new();
  internal DrawingFileInfo Info { get; }
  public bool Disposed { get; private set; }

  private SideDrawing(string path)
  {
    Database = new Autodesk.AutoCAD.DatabaseServices.Database { Filename = path, FingerprintGuid = FingerprintGuid };
    Transaction = Database.TransactionManager.StartTransaction();
    Info = new DrawingFileInfo(path, FingerprintGuid, null, null, 1);
  }

  internal static SideDrawing Open(string path)
  {
    OpenCount++;
    LastPath = path;
    if (Failure != null) throw Failure;
    Last = new SideDrawing(path);
    return Last;
  }

  public void Dispose()
  {
    if (Disposed) return;
    Disposed = true;
    DisposeCount++;
    Transaction.Dispose();
  }

  public static void Reset()
  {
    OpenCount = 0;
    DisposeCount = 0;
    LastPath = null;
    Last = null;
    FingerprintGuid = "side-fingerprint";
    Failure = null;
  }
}

/// <summary>Stands in for opening or activating a drawing after a write.</summary>
internal static class DrawingSwitch
{
  internal static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(60);
  public static int InitializeCount { get; private set; }
  public static int CallCount { get; private set; }
  public static DrawingSwitchRequest? LastRequest { get; private set; }
  /// <summary>Whether the operation gate was still held when the switch ran.</summary>
  public static bool? GateHeldDuringSwitch { get; private set; }

  public static Func<DrawingSwitchRequest, DrawingSwitchReport> Handler { get; set; } = DefaultHandler;

  internal static void Initialize() => InitializeCount++;
  internal static void Terminate() { }

  internal static Task<DrawingSwitchReport> RunAsync(DrawingSwitchRequest request, TimeSpan wait)
  {
    CallCount++;
    LastRequest = request;
    GateHeldDuringSwitch = PluginRuntime.GetStatus().OperationInProgress;
    return Task.FromResult(Handler(request));
  }

  private static DrawingSwitchReport DefaultHandler(DrawingSwitchRequest request) => new()
  {
    RequestedPath = request.Path,
    OpenReadOnly = request.OpenReadOnly,
    Done = true,
    Opened = true,
    ActiveDatabaseFilename = request.Path,
    ActiveFingerprintGuid = "switched-fingerprint",
    ActiveIsReadOnly = request.OpenReadOnly,
    Ms = 5,
  };

  public static void Reset()
  {
    CallCount = 0;
    LastRequest = null;
    GateHeldDuringSwitch = null;
    Handler = DefaultHandler;
  }
}
