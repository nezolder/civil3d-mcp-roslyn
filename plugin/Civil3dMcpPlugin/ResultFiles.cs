using System.Collections;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Civil3DMcpPlugin;

/// <summary>
/// The plugin's result folder: where a long table (<c>SaveTable</c>) and a
/// result too large for the reply are written, so that the assistant gets a
/// summary and a path instead of thousands of rows. The files stay on this
/// computer; the reply carries only their path. Like the image folder it is
/// the plugin's scratch space: files older than <see cref="KeepFor"/> are
/// removed, and the oldest go first while the folder is over
/// <see cref="MaxFolderBytes"/>.
/// </summary>
internal static class ResultFiles
{
  internal const string DirectoryEnvironmentVariable = "CIVIL3D_MCP_RESULT_DIR";

  /// <summary>Long enough to come back to a result later in a working day or the next one.</summary>
  internal static readonly TimeSpan KeepFor = TimeSpan.FromDays(3);

  /// <summary>Size of the folder above which the oldest files are removed.</summary>
  internal const long MaxFolderBytes = 300L * 1024 * 1024;

  /// <summary>Rows of one table; a longer sequence stops here and says so.</summary>
  internal const int MaxTableRows = 1_000_000;

  /// <summary>Bytes of one table file; a larger table stops here and says so.</summary>
  internal const long MaxTableBytes = 100L * 1024 * 1024;

  /// <summary>Rows of a table shown in the reply.</summary>
  internal const int SampleRows = 5;

  /// <summary>Columns summarised in the reply; a wider table names how many more it has.</summary>
  internal const int MaxSummaryColumns = 200;

  /// <summary>Different texts counted per column; past this the count says "at least".</summary>
  internal const int MaxDistinctTexts = 1000;

  /// <summary>Characters of inline rows (<c>items</c>) kept without result files: one reply's worth.</summary>
  internal const int MaxInlineCharacters = ResultSerializer.MaxResultCharacters;

  /// <summary>A text longer than this is counted for <c>distinct</c> by its hash, not kept whole.</summary>
  internal const int MaxKeptDistinctText = 256;

  /// <summary>A node whose JSON is longer than this is spread over several lines of a result file.</summary>
  internal const int LineCharacters = 1000;

  /// <summary>Nested objects in a row are summarised by dotted column names down to this depth.</summary>
  private const int FlattenDepth = 3;

  private static readonly string[] OwnExtensions = { ".json", ".jsonl" };

  /// <summary>
  /// Accented letters stay readable in the file (and searchable with a plain
  /// text search); the reply itself is written as before.
  /// </summary>
  private static readonly JsonSerializerOptions FileJson = new()
  {
    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
  };

  private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

  internal static string ResolveDirectory()
  {
    var configured = Environment.GetEnvironmentVariable(DirectoryEnvironmentVariable);
    if (!string.IsNullOrWhiteSpace(configured) && Path.IsPathFullyQualified(configured))
    {
      return Path.GetFullPath(configured);
    }

    return Path.Combine(
      Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
      "Civil3dMcpRoslyn",
      "results");
  }

  /// <summary>
  /// A new file path in the result folder, dated and unique:
  /// <c>20261208-170512-points-1a2b3c4d.jsonl</c>. The folder is tidied first.
  /// </summary>
  internal static string NewPath(string name, string extension, DateTime now)
  {
    var directory = ResolveDirectory();
    Directory.CreateDirectory(directory);
    Prune(directory, now);
    var file = now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
      + "-" + CleanName(name) + "-" + Guid.NewGuid().ToString("N")[..8] + extension;
    return Path.Combine(directory, file);
  }

  /// <summary>Letters a-z, digits, '-' and '_', at most 40 of them; "table" when nothing is left.</summary>
  internal static string CleanName(string? name)
  {
    var builder = new StringBuilder();
    foreach (var character in name ?? "")
    {
      if (builder.Length == 40) break;
      builder.Append(character is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '_'
        ? character
        : '_');
    }
    var cleaned = builder.ToString().Trim('_');
    return cleaned.Length == 0 ? "table" : cleaned;
  }

  /// <summary>
  /// Removes the plugin's own result files older than <see cref="KeepFor"/>,
  /// then the oldest while the folder holds more than
  /// <see cref="MaxFolderBytes"/>. Other files are never touched. Best
  /// effort: a file in use is tried again next time.
  /// </summary>
  internal static void Prune(string directory, DateTime now)
  {
    try
    {
      var own = new List<FileInfo>();
      foreach (var path in Directory.EnumerateFiles(directory))
      {
        if (!OwnExtensions.Contains(Path.GetExtension(path).ToLowerInvariant(), StringComparer.Ordinal)) continue;
        var file = new FileInfo(path);
        if (now - file.LastWriteTime > KeepFor)
        {
          TryDelete(file);
          continue;
        }
        own.Add(file);
      }

      var total = own.Sum(file => file.Length);
      foreach (var file in own.OrderBy(file => file.LastWriteTime))
      {
        if (total <= MaxFolderBytes) break;
        // Read before deleting: a deleted file no longer has a length.
        var length = file.Length;
        if (TryDelete(file)) total -= length;
      }
    }
    catch (Exception)
    {
      // The folder itself could not be read; nothing to tidy.
    }
  }

  private static bool TryDelete(FileInfo file)
  {
    try
    {
      file.Delete();
      return true;
    }
    catch (Exception)
    {
      // In use or protected: leave it.
      return false;
    }
  }

  /// <summary>
  /// Writes a whole result as JSON and returns the file's path. Small parts
  /// stay on one line and larger ones are spread over lines, one list item or
  /// property per line, so that a text search finds a row on a line of its own.
  /// </summary>
  internal static string WriteFullResult(JsonNode? result, DateTime now)
  {
    var path = NewPath("result", ".json", now);
    try
    {
      using (var writer = new StreamWriter(path, append: false, Utf8NoBom))
      {
        WriteNode(writer, result, indent: 0);
        writer.Write('\n');
      }
      return path;
    }
    catch
    {
      TryDelete(new FileInfo(path));
      throw;
    }
  }

  private static void WriteNode(TextWriter writer, JsonNode? node, int indent)
  {
    var compact = node?.ToJsonString(FileJson) ?? "null";
    if (compact.Length <= LineCharacters || node is not (JsonArray or JsonObject))
    {
      writer.Write(compact);
      return;
    }

    var inner = new string(' ', 2 * (indent + 1));
    var outer = new string(' ', 2 * indent);
    if (node is JsonArray array)
    {
      writer.Write("[\n");
      for (var index = 0; index < array.Count; index++)
      {
        writer.Write(inner);
        WriteNode(writer, array[index], indent + 1);
        writer.Write(index < array.Count - 1 ? ",\n" : "\n");
      }
      writer.Write(outer);
      writer.Write(']');
      return;
    }

    var properties = (JsonObject)node;
    writer.Write("{\n");
    var position = 0;
    foreach (var property in properties)
    {
      writer.Write(inner);
      writer.Write(JsonSerializer.Serialize(property.Key, FileJson));
      writer.Write(": ");
      WriteNode(writer, property.Value, indent + 1);
      writer.Write(++position < properties.Count ? ",\n" : "\n");
    }
    writer.Write(outer);
    writer.Write('}');
  }

  /// <summary>
  /// <c>SaveTable(name, rows)</c>: each row is converted like a result (same
  /// numbers, names and shapes) and written as one line of JSON (JSON Lines).
  /// The return value holds the file, the row count, the columns, the first
  /// rows and a per-column summary. With <paramref name="toFile"/> false (the
  /// client cannot read local files) nothing is written and the first rows
  /// come back inline under <c>items</c> instead: at most
  /// <see cref="ResultSerializer.MaxCollectionItems"/> of them and about
  /// <see cref="MaxInlineCharacters"/> characters, with <c>itemsCut</c> saying
  /// how many came back and why when rows were left out.
  /// </summary>
  internal static Dictionary<string, object?> SaveTable(string name, IEnumerable rows, bool toFile, DateTime now)
  {
    ArgumentNullException.ThrowIfNull(rows);
    var report = new RowConversionReport();
    var columns = new TableColumns();
    var sample = new JsonArray();
    var items = toFile ? null : new JsonArray();
    long itemCharacters = 0;
    string? itemsCutBy = null;
    var count = 0;
    long bytes = 0;
    string? stoppedBy = null;
    int? knownTotal = rows is ICollection collection ? collection.Count : null;

    string? path = null;
    StreamWriter? writer = null;
    try
    {
      if (toFile)
      {
        path = NewPath(name, ".jsonl", now);
        writer = new StreamWriter(path, append: false, Utf8NoBom);
      }

      foreach (var row in rows)
      {
        ScriptCancellation.ThrowIfCancellationRequested();
        if (count == MaxTableRows)
        {
          stoppedBy = "rows";
          break;
        }
        // Counted per row and added only once the row is kept, so a row
        // refused by the byte limit leaves no trace in the summary.
        var rowReport = new RowConversionReport();
        var node = ResultSerializer.ConvertRow(row, $"$[{count}]", rowReport);
        if (writer != null)
        {
          var line = node?.ToJsonString(FileJson) ?? "null";
          var lineBytes = Utf8NoBom.GetByteCount(line) + 1;
          if (bytes + lineBytes > MaxTableBytes)
          {
            stoppedBy = "bytes";
            break;
          }
          writer.Write(line);
          writer.Write('\n');
          bytes += lineBytes;
        }
        report.Add(rowReport, ResultSerializer.MaxNonFinitePaths);
        columns.Add(node);
        if (sample.Count < SampleRows) sample.Add(ForReply(node));
        if (items != null && itemsCutBy == null)
        {
          // Rows past what one reply can carry are not kept: a thousand long
          // rows would otherwise all sit in Civil 3D's memory first.
          var shown = ForReply(node);
          var size = shown?.ToJsonString().Length ?? 4;
          if (items.Count == ResultSerializer.MaxCollectionItems) itemsCutBy = "items";
          else if (items.Count > 0 && itemCharacters + size > MaxInlineCharacters) itemsCutBy = "size";
          else
          {
            items.Add(shown);
            itemCharacters += size + 1;
          }
        }
        count++;
      }
      writer?.Dispose();
      writer = null;
    }
    catch
    {
      writer?.Dispose();
      if (path != null) TryDelete(new FileInfo(path));
      throw;
    }

    var result = new Dictionary<string, object?>
    {
      ["file"] = path,
      ["rows"] = count,
    };
    if (stoppedBy != null)
    {
      result["stopped"] = new JsonObject
      {
        ["reason"] = stoppedBy,
        ["limit"] = stoppedBy == "rows" ? MaxTableRows : MaxTableBytes,
        ["total"] = knownTotal,
      };
    }
    result["columns"] = columns.Names(MaxSummaryColumns);
    if (columns.Count > MaxSummaryColumns) result["moreColumns"] = columns.Count - MaxSummaryColumns;
    if (items != null)
    {
      result["items"] = items;
      if (itemsCutBy != null)
      {
        result["itemsCut"] = new JsonObject { ["returned"] = items.Count, ["reason"] = itemsCutBy };
      }
    }
    else
    {
      result["sample"] = sample;
    }
    result["summary"] = columns.Summary(count, MaxSummaryColumns);
    if (report.Truncations > 0) result["rowsWithCutLists"] = report.Truncations;
    if (report.NonFiniteCount > 0)
    {
      result["nonFinite"] = new JsonObject
      {
        ["count"] = report.NonFiniteCount,
        ["paths"] = new JsonArray(report.NonFinitePaths.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()),
      };
    }
    return result;
  }

  /// <summary>
  /// Levels of nesting a row may keep when it is shown in the reply. The
  /// reply puts it two levels down (table, sample) and a script may wrap the
  /// table twice more before the result's depth limit; a deeper row is shown
  /// as its JSON text, so a table that was written is never refused for it.
  /// </summary>
  internal const int MaxReplyRowDepth = 4;

  private static JsonNode? ForReply(JsonNode? row)
    => Depth(row) > MaxReplyRowDepth ? JsonValue.Create(row!.ToJsonString(FileJson)) : row?.DeepClone();

  private static int Depth(JsonNode? node) => node switch
  {
    JsonObject properties => 1 + properties.Select(property => Depth(property.Value)).DefaultIfEmpty(0).Max(),
    JsonArray array => 1 + array.Select(Depth).DefaultIfEmpty(0).Max(),
    _ => 0,
  };

  /// <summary>Column names in order of first appearance, and what each holds.</summary>
  private sealed class TableColumns
  {
    private readonly Dictionary<string, ColumnStats> _byName = new(StringComparer.Ordinal);
    private readonly List<string> _order = new();
    // Columns past the summarised ones are only counted, up to a bound, so a
    // table whose rows keep bringing new names cannot fill memory.
    private readonly HashSet<string> _more = new(StringComparer.Ordinal);
    private const int MaxCountedMoreColumns = 10_000;

    public int Count => _order.Count + _more.Count;

    public void Add(JsonNode? row)
    {
      if (row is JsonObject properties && properties.Count > 0)
      {
        foreach (var property in properties) Flatten(property.Value, Segment(property.Key), 1);
      }
      else
      {
        Stats("value")?.Add(row);
      }
    }

    private void Flatten(JsonNode? node, string name, int depth)
    {
      if (node is JsonObject properties && properties.Count > 0 && depth < FlattenDepth)
      {
        foreach (var property in properties) Flatten(property.Value, name + "." + Segment(property.Key), depth + 1);
        return;
      }
      Stats(name)?.Add(node);
    }

    /// <summary>
    /// A key that holds a dot itself is bracketed, so that a dictionary key
    /// "a.b" and the nested path a → b stay two columns.
    /// </summary>
    private static string Segment(string key) => key.Contains('.') ? "[" + key + "]" : key;

    private ColumnStats? Stats(string name)
    {
      if (_byName.TryGetValue(name, out var stats)) return stats;
      if (_order.Count >= MaxSummaryColumns)
      {
        if (_more.Count < MaxCountedMoreColumns) _more.Add(name);
        return null;
      }
      stats = new ColumnStats();
      _byName[name] = stats;
      _order.Add(name);
      return stats;
    }

    public JsonArray Names(int limit)
      => new(_order.Take(limit).Select(name => (JsonNode?)JsonValue.Create(name)).ToArray());

    public JsonObject Summary(int rows, int limit)
    {
      var summary = new JsonObject();
      foreach (var name in _order.Take(limit)) summary[name] = _byName[name].ToJson(rows);
      return summary;
    }
  }

  /// <summary>
  /// count: rows with a value; empty: rows without one (missing, null or an
  /// empty text); min and max of the numbers; distinct texts; trues of a
  /// yes/no column.
  /// </summary>
  private sealed class ColumnStats
  {
    private int _count;
    private int _numbers;
    private double _min = double.PositiveInfinity;
    private double _max = double.NegativeInfinity;
    private readonly HashSet<string> _texts = new(StringComparer.Ordinal);
    private bool _moreTexts;
    private int _booleans;
    private int _trues;

    public void Add(JsonNode? node)
    {
      if (node is null) return;
      if (node is JsonValue value)
      {
        switch (value.GetValueKind())
        {
          case JsonValueKind.Null:
            return;
          case JsonValueKind.String:
            var text = value.GetValue<string>();
            if (text.Length == 0) return;
            // Long texts are told apart by a hash, so a thousand distinct
            // long texts per column are not all held in memory.
            var key = text.Length <= MaxKeptDistinctText
              ? "=" + text
              : "#" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
            if (_texts.Count < MaxDistinctTexts) _texts.Add(key);
            else if (!_texts.Contains(key)) _moreTexts = true;
            break;
          case JsonValueKind.Number:
            var number = double.Parse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);
            _numbers++;
            _min = Math.Min(_min, number);
            _max = Math.Max(_max, number);
            break;
          case JsonValueKind.True:
            _booleans++;
            _trues++;
            break;
          case JsonValueKind.False:
            _booleans++;
            break;
        }
      }
      _count++;
    }

    public JsonObject ToJson(int rows)
    {
      var json = new JsonObject { ["count"] = _count, ["empty"] = rows - _count };
      if (_numbers > 0)
      {
        json["min"] = ResultSerializer.RoundNumber(_min);
        json["max"] = ResultSerializer.RoundNumber(_max);
      }
      if (_texts.Count > 0)
      {
        json[_moreTexts ? "distinctAtLeast" : "distinct"] = _texts.Count;
      }
      if (_booleans > 0) json["trues"] = _trues;
      return json;
    }
  }
}
