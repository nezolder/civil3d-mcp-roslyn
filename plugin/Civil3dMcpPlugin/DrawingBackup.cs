using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Civil3DMcpPlugin;

/// <summary>
/// Copies the drawing file as it is on disk before a write runs. The copy is
/// taken from the saved file, which is why a backup is normally combined with
/// the "drawing has no unsaved changes" check.
///
/// Copies would pile up without limit, so the plugin keeps a list of the
/// copies it made itself. A file that has not changed since its last copy is
/// not copied again, and after a new copy the older ones of the same drawing
/// in the same folder are thinned. Only files from that list are ever removed,
/// and only while they still have the size and time they were written with.
/// </summary>
internal static class DrawingBackup
{
  internal const string DirectoryEnvironmentVariable = "CIVIL3D_MCP_BACKUP_DIR";
  internal const string IndexEnvironmentVariable = "CIVIL3D_MCP_BACKUP_INDEX";
  internal const string ThinningEnvironmentVariable = "CIVIL3D_MCP_BACKUP_THINNING";
  internal const string KeepLatestEnvironmentVariable = "CIVIL3D_MCP_BACKUP_KEEP_LATEST";
  internal const string KeepAllDaysEnvironmentVariable = "CIVIL3D_MCP_BACKUP_KEEP_ALL_DAYS";
  internal const string KeepDailyDaysEnvironmentVariable = "CIVIL3D_MCP_BACKUP_KEEP_DAILY_DAYS";
  internal const string MaxMegabytesEnvironmentVariable = "CIVIL3D_MCP_BACKUP_MAX_MB";
  internal const int DefaultKeepLatest = 3;
  internal const int DefaultKeepAllDays = 3;
  /// <summary>0 means that the first copy of a day is kept without a time limit.</summary>
  internal const int DefaultKeepDailyDays = 0;
  internal const int DefaultMaxMegabytes = 5000;
  /// <summary>How many removed copies a receipt names; the count is always exact.</summary>
  internal const int MaxListedRemovals = 10;
  private const string FailedCode = "CIVIL3D.BACKUP_FAILED";
  private const int MaxNameAttempts = 100;
  private const int IndexLockAttempts = 20;

  /// <summary>Where copies made by the plugin are thinned.</summary>
  internal enum ThinningScope
  {
    /// <summary>Nothing is ever removed.</summary>
    Off,
    /// <summary>Only in the plugin's own default folder.</summary>
    Own,
    /// <summary>In every folder the plugin wrote a copy to.</summary>
    All,
  }

  internal sealed record Settings(
    ThinningScope Scope, int KeepLatest, int KeepAllDays, int KeepDailyDays, long MaxBytes)
  {
    internal static Settings FromEnvironment() => new(
      ReadScope(Environment.GetEnvironmentVariable(ThinningEnvironmentVariable)),
      ReadNumber(KeepLatestEnvironmentVariable, DefaultKeepLatest, 1, 1000),
      ReadNumber(KeepAllDaysEnvironmentVariable, DefaultKeepAllDays, 0, 3650),
      ReadNumber(KeepDailyDaysEnvironmentVariable, DefaultKeepDailyDays, 0, 36500),
      ReadNumber(MaxMegabytesEnvironmentVariable, DefaultMaxMegabytes, 0, 10_000_000) * 1024L * 1024L);

    private static ThinningScope ReadScope(string? value)
      => value?.Trim().ToLowerInvariant() switch
      {
        "off" or "0" => ThinningScope.Off,
        "own" => ThinningScope.Own,
        _ => ThinningScope.All,
      };

    /// <summary>A setting that cannot be read never widens what is removed: it falls back to the default.</summary>
    private static int ReadNumber(string name, int fallback, int minimum, int maximum)
    {
      var value = Environment.GetEnvironmentVariable(name);
      return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
        && parsed >= minimum && parsed <= maximum
        ? parsed
        : fallback;
    }
  }

  /// <summary>One copy the plugin made, as it was right after it was written.</summary>
  internal sealed record Entry(
    string Path,
    string Source,
    long Bytes,
    DateTime SourceWriteUtc,
    DateTime CopyWriteUtc,
    DateTime CreatedLocal);

  /// <summary>What a backup request ended with.</summary>
  internal sealed record Outcome(string Path, bool Reused, ThinningReport? Thinning);

  /// <summary>What thinning did after a new copy.</summary>
  internal sealed record ThinningReport(int Kept, int RemovedCount, long RemovedBytes, IReadOnlyList<string> Removed)
  {
    internal JsonObject ToJson() => new()
    {
      ["kept"] = Kept,
      ["removedCount"] = RemovedCount,
      ["removedBytes"] = RemovedBytes,
      ["removed"] = new JsonArray(Removed.Select(path => (JsonNode?)JsonValue.Create(path)).ToArray()),
    };
  }

  /// <summary>Request value, then the environment setting, then the per-user default folder.</summary>
  internal static string ResolveDirectory(string? requestedDirectory)
  {
    if (!string.IsNullOrWhiteSpace(requestedDirectory)) return Path.GetFullPath(requestedDirectory);

    var configured = Environment.GetEnvironmentVariable(DirectoryEnvironmentVariable);
    if (!string.IsNullOrWhiteSpace(configured) && Path.IsPathFullyQualified(configured))
    {
      return Path.GetFullPath(configured);
    }

    return Path.Combine(
      Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
      "Civil3dMcpRoslyn",
      "backups");
  }

  /// <summary>
  /// Returns the full path of the new copy. Throws a refusal that tells the
  /// caller nothing was run when the copy cannot be made or verified.
  /// </summary>
  internal static string Create(string sourcePath, string? requestedDirectory, DateTime localNow)
  {
    string? destination = null;
    try
    {
      var directory = ResolveDirectory(requestedDirectory);
      Directory.CreateDirectory(directory);

      // The drawing is open in Civil 3D, so every sharing mode must be allowed.
      using var source = new FileStream(
        sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
      var expectedLength = source.Length;

      using (var target = OpenNewTarget(directory, sourcePath, localNow, out var createdPath))
      {
        // Only a file this call created may be removed again on failure.
        destination = createdPath;
        source.CopyTo(target);
        target.Flush(flushToDisk: true);
      }

      var written = new FileInfo(destination).Length;
      if (written != expectedLength)
      {
        throw new IOException(
          $"the copy has {written.ToString(CultureInfo.InvariantCulture)} bytes, " +
          $"the drawing file has {expectedLength.ToString(CultureInfo.InvariantCulture)}");
      }

      try
      {
        File.SetLastWriteTimeUtc(destination, File.GetLastWriteTimeUtc(sourcePath));
      }
      catch (Exception)
      {
        // The time stamp is a convenience only.
      }
      return destination;
    }
    catch (Exception ex) when (ex is not JsonRpcDispatchException)
    {
      TryDelete(destination);
      throw new JsonRpcDispatchException(
        FailedCode,
        $"The backup copy of the drawing could not be made, so nothing was run: {ex.Message}");
    }
  }

  /// <summary>
  /// The backup of a write: the newest copy when the file has not changed since
  /// it was made, else a new copy, after which older copies are thinned. Only
  /// the copy itself can fail the call; the list and the thinning are best
  /// effort and never do.
  /// </summary>
  internal static Outcome Ensure(string sourcePath, string? requestedDirectory, DateTime localNow)
    => Ensure(sourcePath, requestedDirectory, localNow, Settings.FromEnvironment());

  internal static Outcome Ensure(string sourcePath, string? requestedDirectory, DateTime localNow, Settings settings)
  {
    var reusable = TryFindReusable(sourcePath, requestedDirectory);
    if (reusable != null) return new Outcome(reusable, Reused: true, Thinning: null);

    var created = Create(sourcePath, requestedDirectory, localNow);
    ThinningReport? thinning = null;
    try
    {
      thinning = RegisterAndThin(sourcePath, created, localNow, settings);
    }
    catch (Exception)
    {
      // The copy exists and is named in the receipt. An unlisted copy is
      // simply never removed by the plugin.
    }
    return new Outcome(created, Reused: false, Thinning: thinning);
  }

  /// <summary>The list of copies; one JSON line per copy.</summary>
  internal static string ResolveIndexPath()
  {
    var configured = Environment.GetEnvironmentVariable(IndexEnvironmentVariable);
    if (!string.IsNullOrWhiteSpace(configured) && Path.IsPathFullyQualified(configured))
    {
      return Path.GetFullPath(configured);
    }

    return Path.Combine(
      Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
      "Civil3dMcpRoslyn",
      "backup-index.jsonl");
  }

  private static string? TryFindReusable(string sourcePath, string? requestedDirectory)
  {
    try
    {
      var indexPath = ResolveIndexPath();
      if (!File.Exists(indexPath)) return null;
      var directory = ResolveDirectory(requestedDirectory);
      var source = new FileInfo(sourcePath);
      if (!source.Exists) return null;

      List<Entry> entries;
      using (var stream = OpenIndex(indexPath, FileMode.Open, FileAccess.Read, FileShare.Read))
      {
        entries = ReadEntries(stream);
      }
      var newest = entries
        .Where(entry => SamePath(entry.Source, source.FullName) && SamePath(DirectoryOf(entry.Path), directory))
        .OrderBy(entry => entry.CreatedLocal)
        .ThenBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase)
        .LastOrDefault();
      if (newest == null) return null;

      // Unchanged means: the drawing file still has the size and the exact
      // time it had when it was copied, and the copy is still as written.
      if (source.Length != newest.Bytes || source.LastWriteTimeUtc != newest.SourceWriteUtc) return null;
      return IsAsWritten(newest) ? newest.Path : null;
    }
    catch (Exception)
    {
      // When in doubt a new copy is made.
      return null;
    }
  }

  private static ThinningReport? RegisterAndThin(string sourcePath, string createdPath, DateTime localNow, Settings settings)
  {
    var copy = new FileInfo(createdPath);
    var source = new FileInfo(sourcePath);
    var added = new Entry(
      copy.FullName, source.FullName, copy.Length, source.LastWriteTimeUtc, copy.LastWriteTimeUtc, localNow);

    var indexPath = ResolveIndexPath();
    Directory.CreateDirectory(Path.GetDirectoryName(indexPath)!);
    // Several Civil 3D instances share the list: it is held alone while it is
    // read, thinned and written back.
    using var stream = OpenIndex(indexPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    var entries = ReadEntries(stream);
    entries.RemoveAll(entry => SamePath(entry.Path, added.Path));
    entries.Add(added);

    var report = Thin(entries, added, localNow, settings);
    WriteEntries(stream, entries);
    return report;
  }

  /// <summary>
  /// Removes what the rule does not keep from the list and from the disk.
  /// Thinning looks only at the copies of the same drawing in the folder of
  /// the new copy; the size limit only at the plugin's own default folder.
  /// </summary>
  private static ThinningReport? Thin(List<Entry> entries, Entry added, DateTime localNow, Settings settings)
  {
    var directory = DirectoryOf(added.Path);
    // Copies somebody removed by hand are forgotten. Only this folder is
    // looked at: it was just written to, so it can be reached.
    entries.RemoveAll(entry => SamePath(DirectoryOf(entry.Path), directory) && !File.Exists(entry.Path));
    if (settings.Scope == ThinningScope.Off) return null;
    var ownDirectory = ResolveDirectory(null);
    var inOwnDirectory = SamePath(directory, ownDirectory);
    if (settings.Scope == ThinningScope.Own && !inOwnDirectory) return null;

    var removed = new List<Entry>();
    var group = entries
      .Where(entry => SamePath(entry.Source, added.Source) && SamePath(DirectoryOf(entry.Path), directory))
      .ToList();
    foreach (var entry in SelectRemovals(
      group, localNow, settings.KeepLatest, settings.KeepAllDays, settings.KeepDailyDays))
    {
      // The copy of the write that is about to run always stays, also when
      // the clock went back and it does not sort as the newest.
      if (SamePath(entry.Path, added.Path)) continue;
      if (RemoveCopy(entries, entry)) removed.Add(entry);
    }

    if (inOwnDirectory && settings.MaxBytes > 0)
    {
      var own = entries
        .Where(entry => SamePath(DirectoryOf(entry.Path), ownDirectory))
        .OrderBy(entry => entry.CreatedLocal)
        .ThenBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase)
        .ToList();
      var total = own.Sum(entry => entry.Bytes);
      foreach (var entry in own)
      {
        if (total <= settings.MaxBytes) break;
        // The copy of the write that is about to run always stays.
        if (SamePath(entry.Path, added.Path)) continue;
        total -= entry.Bytes;
        if (RemoveCopy(entries, entry)) removed.Add(entry);
      }
    }

    var kept = entries.Count(entry =>
      SamePath(entry.Source, added.Source) && SamePath(DirectoryOf(entry.Path), directory));
    return new ThinningReport(
      kept,
      removed.Count,
      removed.Sum(entry => entry.Bytes),
      removed.Take(MaxListedRemovals).Select(entry => entry.Path).ToList());
  }

  /// <summary>
  /// The copies of one drawing in one folder that the rule lets go. What
  /// stays: the newest <paramref name="keepLatest"/>; every copy of the last
  /// <paramref name="keepAllDays"/> days, today included; and of each older
  /// day its first copy, for <paramref name="keepDailyDays"/> days back, or
  /// without a time limit when that is 0.
  /// </summary>
  internal static List<Entry> SelectRemovals(
    IReadOnlyCollection<Entry> group, DateTime localNow, int keepLatest, int keepAllDays, int keepDailyDays)
  {
    var ordered = group
      .OrderBy(entry => entry.CreatedLocal)
      .ThenBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase)
      .ToList();
    var keep = new HashSet<Entry>(ordered.Skip(Math.Max(0, ordered.Count - Math.Max(1, keepLatest))));

    var firstFullDay = localNow.Date.AddDays(-(keepAllDays - 1));
    if (keepAllDays > 0) keep.UnionWith(ordered.Where(entry => entry.CreatedLocal.Date >= firstFullDay));

    var firstDailyDay = keepDailyDays > 0 ? localNow.Date.AddDays(-(keepDailyDays - 1)) : DateTime.MinValue;
    foreach (var day in ordered
      .Where(entry => entry.CreatedLocal.Date >= firstDailyDay)
      .GroupBy(entry => entry.CreatedLocal.Date))
    {
      keep.Add(day.First());
    }
    return ordered.Where(entry => !keep.Contains(entry)).ToList();
  }

  /// <summary>
  /// Takes the entry off the list, and the file off the disk when it is still
  /// the file the plugin wrote. A file that was changed, replaced or is not a
  /// copy of that drawing by name is left alone and only forgotten. Returns
  /// true when a file was removed.
  /// </summary>
  private static bool RemoveCopy(List<Entry> entries, Entry entry)
  {
    entries.RemoveAll(candidate => ReferenceEquals(candidate, entry));
    try
    {
      if (!IsAsWritten(entry) || !HasCopyName(entry)) return false;
      File.Delete(entry.Path);
      return true;
    }
    catch (Exception)
    {
      // A locked or unreachable copy stays; it is no longer on the list.
      return false;
    }
  }

  private static bool IsAsWritten(Entry entry)
  {
    var file = new FileInfo(entry.Path);
    // The time is the one read back from the copy right after it was written,
    // so it is compared exactly: a file system that later reports another
    // time only means that the copy is neither reused nor removed.
    return file.Exists
      && file.Length == entry.Bytes
      && file.LastWriteTimeUtc == entry.CopyWriteUtc;
  }

  /// <summary>The name the plugin gives a copy: drawing name, a dot, the stamp, the extension.</summary>
  private static bool HasCopyName(Entry entry)
  {
    var name = Path.GetFileName(entry.Path);
    var prefix = Path.GetFileNameWithoutExtension(entry.Source) + ".";
    var extension = Path.GetExtension(entry.Source);
    return name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
      && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
      && name.Length > prefix.Length + extension.Length;
  }

  private static string DirectoryOf(string path) => Path.GetDirectoryName(path) ?? string.Empty;

  private static bool SamePath(string left, string right)
    => string.Equals(
      left.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
      right.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
      StringComparison.OrdinalIgnoreCase);

  private static FileStream OpenIndex(string path, FileMode mode, FileAccess access, FileShare share)
  {
    for (var attempt = 1; ; attempt++)
    {
      try
      {
        return new FileStream(path, mode, access, share);
      }
      catch (IOException) when (attempt < IndexLockAttempts && File.Exists(path))
      {
        Thread.Sleep(25);
      }
    }
  }

  private static List<Entry> ReadEntries(FileStream stream)
  {
    var entries = new List<Entry>();
    stream.Position = 0;
    using var reader = new StreamReader(stream, new UTF8Encoding(false), false, 4096, leaveOpen: true);
    while (reader.ReadLine() is { } line)
    {
      if (string.IsNullOrWhiteSpace(line)) continue;
      try
      {
        var json = JsonNode.Parse(line)!.AsObject();
        entries.Add(new Entry(
          json["path"]!.GetValue<string>(),
          json["source"]!.GetValue<string>(),
          json["bytes"]!.GetValue<long>(),
          ParseUtc(json["sourceWriteUtc"]!.GetValue<string>()),
          ParseUtc(json["copyWriteUtc"]!.GetValue<string>()),
          DateTime.ParseExact(
            json["createdLocal"]!.GetValue<string>(), "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)));
      }
      catch (Exception)
      {
        // A line that cannot be read names no copy the plugin may remove.
      }
    }
    return entries;
  }

  private static void WriteEntries(FileStream stream, List<Entry> entries)
  {
    var text = new StringBuilder();
    foreach (var entry in entries)
    {
      text.Append(new JsonObject
      {
        ["path"] = entry.Path,
        ["source"] = entry.Source,
        ["bytes"] = entry.Bytes,
        ["sourceWriteUtc"] = entry.SourceWriteUtc.ToString("o", CultureInfo.InvariantCulture),
        ["copyWriteUtc"] = entry.CopyWriteUtc.ToString("o", CultureInfo.InvariantCulture),
        ["createdLocal"] = entry.CreatedLocal.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
      }.ToJsonString(IndexJsonOptions)).Append('\n');
    }
    var bytes = new UTF8Encoding(false).GetBytes(text.ToString());
    stream.Position = 0;
    stream.Write(bytes, 0, bytes.Length);
    stream.SetLength(bytes.Length);
    stream.Flush(flushToDisk: true);
  }

  private static DateTime ParseUtc(string value)
    => DateTime.ParseExact(value, "o", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

  private static readonly JsonSerializerOptions IndexJsonOptions = new()
  {
    WriteIndented = false,
    // Keep drawing paths with accented letters readable in the file.
    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
  };

  private static FileStream OpenNewTarget(
    string directory,
    string sourcePath,
    DateTime localNow,
    out string createdPath)
  {
    var name = Path.GetFileNameWithoutExtension(sourcePath);
    var extension = Path.GetExtension(sourcePath);
    var stamp = localNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
    for (var attempt = 1; ; attempt++)
    {
      var suffix = attempt == 1 ? string.Empty : "-" + attempt.ToString(CultureInfo.InvariantCulture);
      var candidate = Path.Combine(directory, $"{name}.{stamp}{suffix}{extension}");
      try
      {
        // CreateNew never overwrites an earlier copy.
        var stream = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        createdPath = candidate;
        return stream;
      }
      catch (IOException) when (File.Exists(candidate) && attempt < MaxNameAttempts)
      {
        // Another copy was made in the same second; try the next name.
      }
    }
  }

  private static void TryDelete(string? path)
  {
    try
    {
      if (path != null && File.Exists(path)) File.Delete(path);
    }
    catch (Exception)
    {
      // A partial copy that cannot be removed is still named in no receipt.
    }
  }
}
