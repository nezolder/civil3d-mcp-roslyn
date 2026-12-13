using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Civil3DMcpPlugin;

/// <summary>Bounded row selection without an expression language or filesystem arguments.</summary>
internal sealed class ResultSlice
{
  private const int MaxLimit = 200;
  private const int MaxColumns = 64;
  private const int MaxFilters = 8;
  private const int MaxName = 128;
  private static readonly string[] Fields = { "resultRef", "collection", "offset", "limit", "select", "where",
    "compareTo", "distanceTolerance", "slopeTolerancePoints" };

  private readonly List<(Column Field, Func<JsonElement, bool> Match)> _filters = new();
  private readonly List<Column> _select = new();
  internal string Reference { get; }
  internal string? CompareTo { get; }
  internal double DistanceTolerance { get; }
  internal double SlopeTolerancePoints { get; }
  internal int Offset { get; }
  internal string? Collection { get; }
  private int Limit { get; }

  internal static JsonRpcDispatchException Invalid(string message) => new("CIVIL3D.INVALID_INPUT", message);

  internal static ResultSlice Parse(JsonObject? input)
    => input == null ? throw Invalid("Supply resultRef.") : new(input);

  private ResultSlice(JsonObject input)
  {
    if (input.Any(p => !Fields.Contains(p.Key, StringComparer.Ordinal)))
      throw Invalid("Use only resultRef and documented result page or comparison fields.");
    Reference = Ticket(input["resultRef"]);
    if (input.ContainsKey("compareTo"))
    {
      CompareTo = Ticket(input["compareTo"]);
      if (Reference == CompareTo || Reference[..32] != CompareTo[..32] || input.ContainsKey("collection"))
        throw Invalid("Use two distinct road_section archive references from the same Civil session and omit collection.");
      DistanceTolerance = Tolerance("distanceTolerance");
      SlopeTolerancePoints = Tolerance("slopeTolerancePoints");
    }
    else if (input.ContainsKey("distanceTolerance") || input.ContainsKey("slopeTolerancePoints"))
      throw Invalid("Comparison tolerances require compareTo.");
    Offset = ReadInt("offset", 0, 0, ResultFiles.MaxTableRows);
    Limit = ReadInt("limit", 20, 1, MaxLimit);
    if (input.ContainsKey("collection")) Collection = Name(input["collection"]);
    if (input.ContainsKey("select"))
    {
      if (input["select"] is not JsonArray list || list.Count is < 1 or > MaxColumns)
        throw Invalid("Use 1..64 distinct column names in select.");
      _select.AddRange(list.Select(item => new Column(Name(item))));
      if (_select.Select(c => c.Name).Distinct(StringComparer.Ordinal).Count() != _select.Count)
        throw Invalid("Use distinct column names in select.");
    }
    if (input.ContainsKey("where"))
    {
      if (input["where"] is not JsonObject filters || filters.Count is < 1 or > MaxFilters)
        throw Invalid("Supply 1..8 fields in where.");
      foreach (var (name, value) in filters)
      {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxName) throw Invalid("Invalid filter name.");
        _filters.Add((new Column(name), Predicate(value)));
      }
    }
    else if (CompareTo != null)
      _filters.Add((new Column("attention"), item => item.ValueKind == JsonValueKind.True));

    static string Ticket(JsonNode? node)
    {
      if (node is not JsonValue id || !id.TryGetValue<string>(out var text) || text == null
        || text.Length != 65 || text[32] != '.' || !Guid.TryParseExact(text[..32], "N", out _) ||
        !Guid.TryParseExact(text[33..], "N", out _))
        throw Invalid("Use an unchanged resultRef from a table or fullResult.");
      return text;
    }

    double Tolerance(string name)
    {
      if (!input.ContainsKey(name)) return 0;
      if (input[name] is JsonValue value && value.TryGetValue<double>(out var x) && double.IsFinite(x) && x >= 0)
        return x;
      throw Invalid($"Use a finite nonnegative {name}.");
    }

    int ReadInt(string name, int fallback, int min, int max)
    {
      if (!input.ContainsKey(name)) return fallback;
      if (input[name] is JsonValue value && value.TryGetValue<int>(out var i) && i >= min && i <= max) return i;
      throw Invalid($"Use an integer {name} between {min} and {max}.");
    }

    static string Name(JsonNode? node)
    {
      if (node is JsonValue value && value.TryGetValue<string>(out var name)
        && !string.IsNullOrWhiteSpace(name) && name.Length <= MaxName) return name;
      throw Invalid("Use a nonempty field name up to 128 characters.");
    }
  }

  private static Func<JsonElement, bool> Predicate(JsonNode? value)
  {
    if (value == null) return item => item.ValueKind == JsonValueKind.Null;
    if (value is JsonObject range)
    {
      if (range.Count == 0 || range.Any(p => p.Key is not ("min" or "max")))
        throw Invalid("Use inclusive min and/or max in a range.");
      var min = range.ContainsKey("min") ? Number(range["min"]) : double.NegativeInfinity;
      var max = range.ContainsKey("max") ? Number(range["max"]) : double.PositiveInfinity;
      if (max < min) throw Invalid("A range cannot end before its start.");
      return item =>
      {
        double n;
        if (item.ValueKind == JsonValueKind.Number) n = item.GetDouble();
        else if (item.ValueKind != JsonValueKind.String ||
          !double.TryParse(item.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out n)) return false;
        return double.IsFinite(n) && n >= min && n <= max;
      };
    }
    if (value is JsonValue scalar)
    {
      if (scalar.TryGetValue<bool>(out var b)) return item => item.ValueKind == (b ? JsonValueKind.True : JsonValueKind.False);
      if (scalar.TryGetValue<string>(out var s) && s != null && s.Length <= 512)
        return item => item.ValueKind == JsonValueKind.String && item.ValueEquals(s);
      if (scalar.GetValueKind() == JsonValueKind.Number)
      {
        var n = Number(scalar);
        return item => item.ValueKind == JsonValueKind.Number && item.GetDouble() == n;
      }
    }
    throw Invalid("Use null, a boolean, a finite number, a string up to 512 characters or a numeric range.");

    static double Number(JsonNode? node)
    {
      if (node is JsonValue v && v.TryGetValue<double>(out var x) && double.IsFinite(x)) return x;
      throw Invalid("Use finite numbers in range limits.");
    }
  }

  internal object ReadDocument(JsonElement root, object source, CancellationToken token)
  {
    var rows = root;
    JsonElement? header = null;
    if (root.ValueKind == JsonValueKind.Object)
    {
      var field = Collection ?? "rows";
      if (!root.TryGetProperty(field, out rows) || rows.ValueKind != JsonValueKind.Array)
      {
        if (Collection != null) throw Invalid("The selected top-level collection is missing or is not a list.");
        var lists = root.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Array)
          .Select(p => p.Name).Take(12).ToArray();
        if (lists.Length != 0)
          throw Invalid("Select a top-level collection from the original result, for example " +
            string.Join(", ", lists.Select(name => name[..Math.Min(name.Length, MaxName)])) + ".");
        return Read(new[] { root }.Skip(Offset), 1, source, null, token);
      }
      if (root.TryGetProperty("columns", out var headers))
      {
        if (field == "rows" && headers.ValueKind == JsonValueKind.Array) header = headers;
        if (headers.ValueKind == JsonValueKind.Object && headers.TryGetProperty(field, out var fields)
          && fields.ValueKind == JsonValueKind.Array) header = fields;
      }
    }
    else if (Collection != null) throw Invalid("Omit collection for a root list or scalar.");
    if (rows.ValueKind != JsonValueKind.Array) return Read(new[] { rows }.Skip(Offset), 1, source, null, token);
    return Read(rows.EnumerateArray().Skip(Offset), rows.GetArrayLength(), source, header, token);
  }

  internal object Read(IEnumerable<JsonElement> items, int total, object source,
    JsonElement? header, CancellationToken token)
  {
    if (Offset > total) throw Invalid("The offset exceeds the stored row count.");
    var named = new Dictionary<string, int>(StringComparer.Ordinal);
    if (header is JsonElement names)
    {
      int i = 0;
      foreach (var column in names.EnumerateArray())
      {
        if (column.ValueKind == JsonValueKind.String && column.GetString() is { } name && !named.TryAdd(name, i))
          named[name] = -1; // repeated name, use numeric indices instead
        i++;
      }
    }

    // Include escaped names and the source. Keep a fixed allowance for counters
    // and reserve ten characters per row for the comma and its optional index.
    var columns = _select.Count > 0 ? JsonSerializer.SerializeToNode(_select.Select(c => c.Name)) : null;
    var budget = ResultSerializer.MaxResultCharacters - 512 - JsonSerializer.Serialize(source).Length
      - JsonSerializer.Serialize(Collection).Length - (columns?.ToJsonString().Length ?? 0);
    if (columns == null && header.HasValue)
      columns = Copy(header.Value, ref budget);
    if (budget <= 0) throw Invalid("The header exceeds the reply limit. Select fewer columns.");
    var rows = new JsonArray();
    var indices = new List<int>();
    var position = Offset;
    var omitted = 0;
    var missingFilterRows = 0;
    bool sizeCut = false;
    foreach (var item in items)
    {
      token.ThrowIfCancellationRequested();
      var include = true;
      foreach (var filter in _filters)
      {
        var field = filter.Field.Read(item, named);
        if (field.ValueKind == JsonValueKind.Undefined) { missingFilterRows++; include = false; break; }
        if (include && (field.ValueKind == JsonValueKind.Array ? !field.EnumerateArray().Any(filter.Match) : !filter.Match(field)))
          include = false; // still count missing fields independently of the filter order
      }
      if (!include) { position++; continue; }

      var missing = 0;
      var left = budget - 10;
      JsonNode? row;
      if (_select.Count == 0) row = Copy(item, ref left);
      else
      {
        var projection = new JsonArray();
        left -= _select.Count + 1; // brackets and commas
        foreach (var column in _select)
        {
          var field = column.Read(item, named);
          if (field.ValueKind == JsonValueKind.Undefined) { missing++; projection.Add(null); left -= 4; }
          else projection.Add(Copy(field, ref left));
          if (left < 0) break;
        }
        row = projection;
      }

      // Never split an item, even if a limit lands inside a station's geometry.
      if (left < 0)
      {
        if (rows.Count == 0) throw Invalid($"Row {position} exceeds the reply limit. Select fewer columns.");
        sizeCut = true;
        break;
      }
      budget = left;
      omitted += missing;
      rows.Add(row);
      if (_filters.Count > 0) indices.Add(position);
      position++;
      if (rows.Count == Limit) break;
    }
    return new
    {
      snapshot = source, collection = Collection, totalRows = total, offset = Offset,
      scanned = position - Offset, returned = rows.Count, sizeCut,
      nextOffset = position < total ? position : (int?)null,
      missingFilterRows, missingSelectedValues = omitted,
      indices = _filters.Count == 0 ? null : indices, columns, rows,
    };
  }

  // Only a complete, detached value can leave the JsonDocument of a stored
  // line. Stop as soon as the projection no longer fits, even if columns overlap.
  private static JsonNode? Copy(JsonElement value, ref int remaining)
  {
    var lowerBoundBudget = remaining;
    if (!MayFit(value, ref lowerBoundBudget)) { remaining = -1; return null; }
    var text = JsonSerializer.Serialize(value);
    remaining -= text.Length;
    return remaining < 0 ? null : JsonNode.Parse(text);

    // Rule out very large values before allocating an escaped representation.
    // A lower bound is sufficient. The exact count above handles escaping.
    static bool MayFit(JsonElement item, ref int limit)
    {
      if (--limit < 0) return false; // every JSON value occupies at least one character
      switch (item.ValueKind)
      {
        case JsonValueKind.String: return (limit -= item.GetString()!.Length + 1) >= 0;
        case JsonValueKind.Array:
          if (item.GetArrayLength() * 2 > limit) return false;
          limit -= item.GetArrayLength();
          foreach (var child in item.EnumerateArray()) if (!MayFit(child, ref limit)) return false;
          break;
        case JsonValueKind.Object:
          foreach (var entry in item.EnumerateObject())
            if ((limit -= entry.Name.Length + 3) < 0 || !MayFit(entry.Value, ref limit)) return false;
          break;
      }
      return true;
    }
  }

  // Parse each path once per request. SaveTable advertises a literal dotted
  // key as [a.b] so it can coexist with the nested column a.b.
  private sealed class Column(string name)
  {
    internal string Name { get; } = name;
    private readonly string[] _keys = Keys(name).ToArray();

    private static IEnumerable<string> Keys(string path)
    {
      var start = 0;
      while (start < path.Length)
      {
        var end = path.IndexOf('.', start);
        if (end < 0) end = path.Length;
        if (path[start] == '[' && end < path.Length)
        {
          var close = path.IndexOf("].", start, StringComparison.Ordinal);
          if (close < 0 && path[^1] == ']') close = path.Length - 1;
          if (close > end)
          {
            yield return path[(start + 1)..close];
            start = close + 2;
            continue;
          }
        }
        yield return path[start..end];
        start = end + 1;
      }
      if (start == path.Length) yield return "";
    }

    internal JsonElement Read(JsonElement item, Dictionary<string, int> named)
    {
      if (Name == "$") return item;
      if (item.ValueKind == JsonValueKind.Array && named.TryGetValue(Name, out var col))
        return col >= 0 && col < item.GetArrayLength() ? item[col] : default;
      foreach (var key in _keys)
      {
        if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value)) item = value;
        else if (item.ValueKind == JsonValueKind.Array &&
          int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < item.GetArrayLength())
          item = item[index];
        else return default;
      }
      return item;
    }
  }
}
