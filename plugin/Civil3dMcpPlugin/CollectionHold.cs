using System.Runtime;
using System.Runtime.InteropServices;

namespace Civil3DMcpPlugin;

/// <summary>
/// Keeps .NET from collecting garbage while Civil 3D builds subassemblies by
/// itself. It does so once a write has ended, for example for the corridors
/// that are set to rebuild automatically. On a copy of a large model it
/// crashed or hung there in 7 of 26 writes, and in none of 64 with the
/// collection held (docs/validation/daily-work-recipes-6563254-2026-12-25.md).
/// </summary>
internal static class CollectionHold
{
  /// <summary>The amount the live series was made with.</summary>
  private const long DefaultBytes = 512L * 1024 * 1024;
  /// <summary>What has to be left for Civil 3D and everybody else after that.</summary>
  private const long Reserve = 2048L * 1024 * 1024;
  internal static long? BytesOverrideForTests { get; set; }
  internal static long? AvailableOverrideForTests { get; set; }

  /// <summary>
  /// From here on nothing is collected until this process has used so much
  /// more memory; .NET then ends the hold itself, so nobody has to. A hold
  /// that is still there starts anew, with the full amount. False when the
  /// computer is short of memory; the write goes on without the hold then.
  /// </summary>
  internal static bool Begin()
  {
    try
    {
      if (GCSettings.LatencyMode == GCLatencyMode.NoGCRegion) GC.EndNoGCRegion();
    }
    catch (InvalidOperationException)
    {
      // It ended by itself in between.
    }
    var bytes = BytesOverrideForTests ?? DefaultBytes;
    // Asked beforehand, because .NET does not refuse cleanly: it takes all that
    // is left, says no, and gives it back only later (tried with .NET 8.0.34).
    if (Available() is { } available && available < bytes + Reserve) return false;
    try
    {
      return GC.TryStartNoGCRegion(bytes);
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
