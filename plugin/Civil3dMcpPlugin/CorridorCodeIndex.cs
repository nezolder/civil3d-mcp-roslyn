#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Civil3DMcpPlugin;

/// <summary>
/// Compact observations of built point, link and shape labels. A group represents
/// the same combination of labels, context and geometry role. It can contain
/// several physical items even in one station. No office vocabulary is assumed.
/// </summary>
public sealed class CorridorCodeIndex
{
  // Preserve case, Unicode, punctuation and spaces. Code sets are unordered.
  // Length prefixes distinguish e.g. ["a,b"] from ["a","b"] without escaping.
  private static string[] Labels(IEnumerable<string> source) =>
    source.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.Ordinal)
      .OrderBy(c => c, StringComparer.Ordinal).ToArray();
  private static string Key(IEnumerable<string> labels) =>
    string.Concat(labels.Select(c => c.Length.ToString(CultureInfo.InvariantCulture) + ":" + c));

  private sealed record Scope(string Regions, bool? Enabled, string? Assembly, string? Part);
  private sealed record Signature(Scope Scope, string Kind, string Codes, string Side,
    int Vertices, string First, string Last, string Boundary);
  private readonly record struct Extent(double MinOffset, double MaxOffset, double MinHeight, double MaxHeight)
  {
    internal string Side => MinOffset < 0 ? (MaxOffset > 0 ? "crossing" : "left") : MaxOffset > 0 ? "right" : "axis";
    internal Extent Union(Extent b) => new(Math.Min(MinOffset, b.MinOffset), Math.Max(MaxOffset, b.MaxOffset),
      Math.Min(MinHeight, b.MinHeight), Math.Max(MaxHeight, b.MaxHeight));
    internal double[] Values() => new[] { MinOffset, MaxOffset, MinHeight, MaxHeight };

    internal static Extent At(double offset, double relative)
    {
      if (!double.IsFinite(offset) || !double.IsFinite(relative)) throw new ArgumentException("Non-finite section position.");
      return new(offset, offset, relative, relative);
    }
  }

  private sealed record Observation(string Kind, string? Part, string[] Codes, Extent? Bounds,
    int Vertices, string[] First, string[] Last, string[][] Boundary, double? Area);

  /// <summary>Collect all observations before publishing any part of a station.</summary>
  public sealed class Section
  {
    private readonly List<Observation> _items = new();

    public void Point(string? part, string[] codes, double offset, double relative) =>
      _items.Add(new("point", part, Labels(codes), Extent.At(offset, relative), 0, [], [], [], null));

    public void Link(string? part, string[] codes, IReadOnlyList<(double offset, double relative, string[] codes)> vertices)
    {
      if (vertices.Count < 2) throw new ArgumentException("Incomplete link geometry.");
      var bounds = vertices.Select(p => Extent.At(p.offset, p.relative)).Aggregate((a, b) => a.Union(b));
      var first = vertices[0];
      var last = vertices[^1];
      // On a single side, make reversed links comparable. Crossing links
      // retain their actual traversal order and have no outward direction.
      if (bounds.Side != "crossing" && Math.Abs(first.offset) > Math.Abs(last.offset))
        (first, last) = (last, first);
      _items.Add(new("link", part, Labels(codes), bounds, vertices.Count,
        Labels(first.codes), Labels(last.codes), [], null));
    }

    public void Shape(string? part, string[] codes, double area, IEnumerable<string[]> boundaryLinks,
      IEnumerable<(double offset, double relative)> vertices)
    {
      if (!double.IsFinite(area)) throw new ArgumentException("Non-finite section area.");
      // Two shapes can have the same union of labels and still differ in
      // which labels share a physical link. Preserve repeated and empty sets.
      var links = boundaryLinks.Select(Labels).OrderBy(Key, StringComparer.Ordinal).ToArray();
      Extent? bounds = null;
      foreach (var (offset, relative) in vertices)
      {
        var p = Extent.At(offset, relative);
        bounds = bounds?.Union(p) ?? p;
      }
      _items.Add(new("shape", part, Labels(codes), bounds, links.Length, [], [], links, area));
    }

    internal void Publish(CorridorCodeIndex owner, string stationKey, Guid[] regions, bool? enabled, string? assembly)
    {
      var sorted = regions.OrderBy(g => g).ToArray();
      var ids = Key(sorted.Select(g => g.ToString("D")));
      foreach (var item in _items)
      {
        var scope = new Scope(ids, enabled, assembly, item.Part);
        var signature = new Signature(scope, item.Kind, Key(item.Codes), item.Bounds?.Side ?? "unknown",
          item.Vertices, Key(item.First), Key(item.Last), Key(item.Boundary.Select(Key)));
        if (!owner._groups.TryGetValue(signature, out var group))
        {
          group = new Group(signature, sorted, stationKey, item);
          owner._groups.Add(signature, group);
          owner._ordered.Add(group);
        }
        group.Include(stationKey, item);
        owner.Items++;
        if (item.Codes.Length == 0) owner.Uncoded++;
      }
    }
  }

  private sealed class Group(Signature signature, Guid[] regions, string firstKey, Observation sample)
  {
    private int _stations, _items, _atStation, _peak;
    private string? _lastKey;
    private Extent? _bounds = sample.Bounds;
    private double? _minArea = sample.Area, _maxArea = sample.Area;

    internal void Include(string key, Observation item)
    {
      if (_lastKey != key) { _lastKey = key; _atStation = 0; _stations++; }
      _peak = Math.Max(_peak, ++_atStation);
      _items++;
      if (item.Bounds is { } bounds) _bounds = _bounds?.Union(bounds) ?? bounds;
      if (item.Area is { } area)
      {
        _minArea = Math.Min(_minArea ?? area, area);
        _maxArea = Math.Max(_maxArea ?? area, area);
      }
    }

    internal object?[] Row(Dictionary<Scope, int> map, List<object> contexts)
    {
      var scope = signature.Scope;
      if (!map.TryGetValue(scope, out var context))
      {
        context = contexts.Count;
        map.Add(scope, context);
        contexts.Add(new { regionGuids = regions, rebuildEnabled = scope.Enabled,
          assemblyHandle = scope.Assembly, subassemblyHandle = scope.Part });
      }
      object? geometry = sample.Kind switch
      {
        "link" => new { vertices = sample.Vertices, firstPointCodes = sample.First, lastPointCodes = sample.Last },
        "shape" => new { area = new[] { _minArea, _maxArea }, links = sample.Vertices,
          boundaryCodes = sample.Boundary, uncodedLinks = sample.Boundary.Count(link => link.Length == 0) },
        _ => null
      };
      return [sample.Kind, sample.Codes, context, signature.Side, _stations, _items, _peak,
        firstKey, _lastKey, _bounds?.Values(), geometry];
    }
  }

  private readonly Dictionary<Signature, Group> _groups = new();
  // First observation order is stable across row pages of an unchanged station page.
  private readonly List<Group> _ordered = new();
  public int Items { get; private set; }
  public int Uncoded { get; private set; }
  public int Count => _ordered.Count;

  /// <summary>Use ordered, distinct raw stations. No Civil object crosses the section boundary.</summary>
  public void Add(Section section, string stationKey, Guid[] regions, bool? enabled, string? assembly) =>
    section.Publish(this, stationKey, regions, enabled, assembly);

  public (object[] contexts, object?[][] rows) Page(int offset, int limit)
  {
    var map = new Dictionary<Scope, int>();
    var contexts = new List<object>();
    var rows = _ordered.Skip(offset).Take(limit).Select(g => g.Row(map, contexts)).ToArray();
    return (contexts.ToArray(), rows);
  }
}
