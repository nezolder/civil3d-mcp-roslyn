using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Civil3DMcpPlugin;

// Detached observations only. Never hold drawing objects, the script, or a
// path supplied by a lookup request. This is the time of serialization,
// which can be before commit, save, rollback or a subsequent rebuild.
internal sealed record ResultSource(string InstanceId, string DatabaseFilename, string FingerprintGuid,
  string Storage, string Call, string? WriteId);

/// <summary>Short-lived references to immutable output of this plugin process.</summary>
internal static class ResultPages
{
  internal const int Capacity = 128;
  internal static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);
  // A JSON Lines file is streamed. Bound the full-document parser separately.
  internal const long MaxDocumentBytes = 32 * 1024 * 1024;
  internal sealed record Ticket(string Reference, DateTimeOffset ExpiresAtUtc);
  private sealed record Entry(Ticket Ticket, ResultSource Source, DateTimeOffset CreatedAtUtc,
    string Path, ScratchFiles.Stamp Stamp, int? TableRows, bool Truncated, int NonFinite);

  private static readonly object Sync = new();
  private static readonly Dictionary<string, Entry> Registry = new(StringComparer.Ordinal);
  private static readonly Queue<string> Order = new();
  // Avoid concurrent large document parses. The Civil queue and status do not wait here.
  private static readonly SemaphoreSlim Reader = new(1, 1);

  internal static Ticket? Register(ResultSource? source, string path, ScratchFiles.Stamp? stamp,
    int? tableRows, bool truncated, int nonFinite, DateTimeOffset? clock = null)
  {
    if (source == null || stamp == null ||
      stamp.Bytes > (tableRows.HasValue ? ResultFiles.MaxTableBytes : MaxDocumentBytes)) return null;
    var now = clock ?? DateTimeOffset.UtcNow;
    var ticket = new Ticket(source.InstanceId + "." + Guid.NewGuid().ToString("N"), now + Lifetime);
    lock (Sync)
    {
      Trim(now, Capacity - 1);
      Registry.Add(ticket.Reference, new(ticket, source, now, path, stamp, tableRows, truncated, nonFinite));
      Order.Enqueue(ticket.Reference);
    }
    return ticket;
  }

  private static void Trim(DateTimeOffset now, int capacity)
  {
    while (Order.TryPeek(out var key) && (Order.Count > capacity || Registry[key].Ticket.ExpiresAtUtc <= now))
      Registry.Remove(Order.Dequeue());
  }

  private static Entry Lookup(string reference)
  {
    lock (Sync)
    {
      var now = DateTimeOffset.UtcNow;
      Trim(now, Capacity);
      if (Registry.TryGetValue(reference, out var item) && item.Ticket.ExpiresAtUtc > now)
        return item;
    }
    throw Unavailable();
  }

  private static JsonRpcDispatchException Unavailable() =>
    new("CIVIL3D.RESULT_UNAVAILABLE",
      "This snapshot is unknown, expired, changed or no longer readable. Check the original session. Never replay a write to recover a result.");

  internal static async Task<object> ReadAsync(JsonObject? parameters, CancellationToken cancellationToken)
  {
    var page = ResultSlice.Parse(parameters);
    await Reader.WaitAsync(cancellationToken).ConfigureAwait(false);
    try
    {
      var entry = Lookup(page.Reference);
      if (page.CompareTo != null)
        return await CompareAsync(page, Lookup(page.CompareTo), entry, cancellationToken).ConfigureAwait(false);
      using var file = await OpenAsync(entry, cancellationToken).ConfigureAwait(false);
      var source = Describe(entry);
      if (entry.TableRows is int rows)
      {
        if (page.Collection != null) throw ResultSlice.Invalid("A table already contains rows. Omit collection.");
        return page.Read(ReadLines(file, page.Offset, cancellationToken), rows, source, null, cancellationToken);
      }

      using var document = await JsonDocument.ParseAsync(file, cancellationToken: cancellationToken).ConfigureAwait(false);
      return page.ReadDocument(document.RootElement, source, cancellationToken);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
      or NotSupportedException or System.Security.SecurityException)
    {
      throw Unavailable();
    }
    finally { Reader.Release(); }
  }

  private static object Describe(Entry entry) => new
  {
    entry.Source.InstanceId, entry.Source.DatabaseFilename, entry.Source.FingerprintGuid,
    entry.Source.Storage, entry.Source.Call, entry.Source.WriteId,
    entry.CreatedAtUtc, entry.Ticket.ExpiresAtUtc, entry.Truncated, entry.NonFinite,
    format = entry.TableRows.HasValue ? "jsonl" : "json",
  };

  private static async Task<FileStream> OpenAsync(Entry entry, CancellationToken token)
  {
    if (!ScratchFiles.Matches(new FileInfo(entry.Path), entry.Stamp)) throw Unavailable();
    var file = new FileStream(entry.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
      FileOptions.Asynchronous | FileOptions.SequentialScan);
    try
    {
      if (file.Length != entry.Stamp.Bytes) throw Unavailable();
      var digest = await SHA256.HashDataAsync(file, token).ConfigureAwait(false);
      if (Convert.ToHexString(digest) != entry.Stamp.Sha256) throw Unavailable();
      file.Position = 0;
      return file;
    }
    catch { file.Dispose(); throw; }
  }

  private static async Task<object> CompareAsync(ResultSlice page, Entry before, Entry after, CancellationToken token)
  {
    static bool Eligible(Entry e) => e.Source.Call == "read" && e.TableRows is > 0 and <= 4000 &&
      e.Stamp.Bytes <= MaxDocumentBytes && !e.Truncated && e.NonFinite == 0;
    if (!Eligible(before) || !Eligible(after) || before.CreatedAtUtc > after.CreatedAtUtc)
      throw ResultSlice.Invalid("Use complete read archives. Set compareTo to the earlier road_section reference.");
    if (string.IsNullOrWhiteSpace(before.Source.DatabaseFilename) ||
      !string.Equals(before.Source.DatabaseFilename, after.Source.DatabaseFilename, StringComparison.OrdinalIgnoreCase) ||
      !Guid.TryParse(before.Source.FingerprintGuid, out var a) || !Guid.TryParse(after.Source.FingerprintGuid, out var b)
      || a == Guid.Empty || a != b)
      throw ResultSlice.Invalid("The archives must have the same drawing path and fingerprint.");
    using var first = await OpenAsync(before, token).ConfigureAwait(false);
    using var last = await OpenAsync(after, token).ConfigureAwait(false);
    SectionComparison.Output compared;
    try
    {
      compared = SectionComparison.Between(ReadLines(first, 0, token), ReadLines(last, 0, token),
        page.DistanceTolerance, page.SlopeTolerancePoints, token);
    }
    catch (ArgumentException ex) { throw ResultSlice.Invalid(ex.Message); }
    catch (JsonException) { throw ResultSlice.Invalid("Select two road_section archive tables."); }
    var source = new { before = Describe(before), after = Describe(after), comparison = compared.Summary };
    var observations = compared.Rows.Skip(page.Offset).Select(row => JsonSerializer.SerializeToElement(row));
    return page.Read(observations, compared.Rows.Count, source, null, token);
  }

  // The iterator holds one parsed line at a time. The page consumes each
  // element before requesting the next and retains only encoded reply values.
  private static IEnumerable<JsonElement> ReadLines(Stream file, int offset, CancellationToken cancellationToken)
  {
    using var input = new StreamReader(file, Encoding.UTF8, false, 65536, leaveOpen: true);
    int index = 0;
    while (input.ReadLine() is { } line)
    {
      cancellationToken.ThrowIfCancellationRequested();
      if (index++ < offset) continue;
      using var document = JsonDocument.Parse(line);
      yield return document.RootElement;
    }
  }
}
