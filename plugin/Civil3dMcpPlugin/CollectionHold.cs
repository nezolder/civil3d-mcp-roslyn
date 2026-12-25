using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.ApplicationServices;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

namespace Civil3DMcpPlugin;

/// <summary>
/// Keeps .NET from collecting garbage while Civil 3D builds subassemblies by
/// itself. It does so once a write has ended, for example for the corridors
/// that are set to rebuild automatically. On a copy of a large model it
/// crashed or hung there in 7 of 26 writes, and in none of 64 with the
/// collection held (docs/validation/daily-work-recipes-6563254-2026-12-25.md).
///
/// What was held up is caught up on Civil 3D's main thread, at a moment when it
/// builds nothing and every drawing is still open: some seconds after the last
/// write, or before a drawing is closed. Left to itself the collection came
/// while Civil 3D was closing, and the .NET objects that stand for objects of
/// the drawing then reached for a drawing that was gone: Civil 3D ended with an
/// access violation in 8 of 8 closings after a write.
/// </summary>
internal static class CollectionHold
{
  /// <summary>The amount the live series was made with.</summary>
  private const long DefaultBytes = 512L * 1024 * 1024;
  /// <summary>What has to be left for Civil 3D and everybody else after that.</summary>
  private const long Reserve = 2048L * 1024 * 1024;
  /// <summary>
  /// Civil 3D has begun its own rebuild 40-60 ms after a write. Whether it pauses between two corridors is not known,
  /// so this is generous: waiting costs only memory, and a drawing that is closed earlier does not wait for it.
  /// </summary>
  private static readonly TimeSpan DefaultRest = TimeSpan.FromSeconds(30);
  /// <summary>The clean-up runs on a thread of .NET; Civil 3D does not wait for it longer than this.</summary>
  private static readonly TimeSpan CleanUpWait = TimeSpan.FromSeconds(5);
  internal static TimeSpan? RestOverrideForTests { get; set; }
  private static bool _initialized;
  private static bool _owed;
  private static long _heldSince;

  internal static long? BytesOverrideForTests { get; set; }
  internal static long? AvailableOverrideForTests { get; set; }

  /// <summary>Main thread, as everything below that is not about the memory.</summary>
  internal static void Initialize()
  {
    if (_initialized) return;
    _initialized = true;
    App.Idle += OnIdle;
    App.DocumentManager.DocumentToBeDestroyed += OnDocumentToBeDestroyed;
  }

  internal static void Terminate()
  {
    if (!_initialized) return;
    _initialized = false;
    App.Idle -= OnIdle;
    App.DocumentManager.DocumentToBeDestroyed -= OnDocumentToBeDestroyed;
  }

  private static void OnIdle(object? sender, EventArgs args)
  {
    if (!_owed || Stopwatch.GetElapsedTime(_heldSince) < (RestOverrideForTests ?? DefaultRest)) return;
    // Another call or a command of the user may just be at work with the drawing.
    if (PluginRuntime.GetStatus().OperationInProgress) return;
    if (App.DocumentManager.MdiActiveDocument is { Editor.IsQuiescent: false }) return;
    CatchUp();
  }

  private static void OnDocumentToBeDestroyed(object? sender, DocumentCollectionEventArgs args) => CatchUp();

  /// <summary>Ends the hold and collects now, with the main thread waiting, so that nothing touches a drawing meanwhile.</summary>
  private static void CatchUp()
  {
    if (!_owed) return;
    _owed = false;
    try
    {
      End();
      GC.Collect();
      Task.Run(GC.WaitForPendingFinalizers).Wait(CleanUpWait);
    }
    catch (Exception)
    {
      // .NET collects by itself later on.
    }
  }

  private static void End()
  {
    try
    {
      if (GCSettings.LatencyMode == GCLatencyMode.NoGCRegion) GC.EndNoGCRegion();
    }
    catch (InvalidOperationException)
    {
      // It ended by itself in between.
    }
  }

  /// <summary>
  /// From here on nothing is collected until this process has used so much
  /// more memory, or until <see cref="CatchUp"/>. A hold that is still there
  /// starts anew, with the full amount. False when the computer is short of
  /// memory; the write goes on without the hold then.
  /// </summary>
  internal static bool Begin()
  {
    End();
    var bytes = BytesOverrideForTests ?? DefaultBytes;
    // Asked beforehand, because .NET does not refuse cleanly: it takes all that
    // is left, says no, and gives it back only later (tried with .NET 8.0.34).
    if (Available() is { } available && available < bytes + Reserve) return false;
    try
    {
      if (!GC.TryStartNoGCRegion(bytes)) return false;
      _owed = true;
      _heldSince = Stopwatch.GetTimestamp();
      return true;
    }
    catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
    {
      return false;
    }
  }

  /// <summary>The memory this process can still get, page file included; null when nobody can tell.</summary>
  private static long? Available()
  {
    if (AvailableOverrideForTests is { } given) return given;
    if (!OperatingSystem.IsWindows()) return null;
    var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
    return GlobalMemoryStatusEx(ref status) ? (long)Math.Min(status.AvailablePageFile, long.MaxValue) : null;
  }

  [StructLayout(LayoutKind.Sequential)]
  private struct MemoryStatus
  {
    internal uint Length;
    internal uint Load;
    internal ulong TotalPhysical;
    internal ulong AvailablePhysical;
    internal ulong TotalPageFile;
    internal ulong AvailablePageFile;
    internal ulong TotalVirtual;
    internal ulong AvailableVirtual;
    internal ulong AvailableExtendedVirtual;
  }

  [DllImport("kernel32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
