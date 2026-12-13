#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Civil3DMcpPlugin;

/// <summary>
/// Section observations in signed offset, elevation and optional world XY. Point codes and
/// optional link codes are selected by the caller before populating this object.
/// Never pair across applied subassembly instances, even for equal handles.
/// </summary>
public sealed class SectionGeometry
{
  private readonly List<Part> _parts = new();
  public readonly record struct Point(double Offset, double Z, double? X = null, double? Y = null);
  public readonly record struct Segment(Point First, Point Last);

  public sealed class Part
  {
    internal readonly string? Handle;
    internal readonly HashSet<Point> InnerPoints = new();
    internal readonly HashSet<Point> OuterPoints = new();
    internal readonly List<Segment> Links = new();
    internal List<Point[]>? CodedLinks;
    internal Part(string? handle) => Handle = handle;

    public void Inner(double offset, double z) => Inner(new(offset, z));
    public void Outer(double offset, double z) => Outer(new(offset, z));
    public void Link(double offsetA, double zA, double offsetB, double zB)
      => Link(new(offsetA, zA), new(offsetB, zB));
    public void Inner(Point p) => InnerPoints.Add(Valid(p));
    public void Outer(Point p) => OuterPoints.Add(Valid(p));
    public void Link(Point a, Point b) => Links.Add(new(Valid(a), Valid(b)));

    /// <summary>One entire physical link. Never splice or split links to infer a lane.</summary>
    public void CodedLink(IEnumerable<Point> vertices) =>
      (CodedLinks ??= new()).Add(vertices.Select(Valid).ToArray());

    private static Point Valid(Point p)
    {
      if (!double.IsFinite(p.Offset) || !double.IsFinite(p.Z) ||
        p.X.HasValue != p.Y.HasValue || p.X is double x && !double.IsFinite(x) ||
        p.Y is double y && !double.IsFinite(y))
        throw new ArgumentException("Use finite offsets, elevations and optional XY pairs.");
      return p;
    }

    internal bool Connected(Point inner, Point outer) => Links.Any(s =>
      (Same(s.First, inner) && Same(s.Last, outer)) || (Same(s.Last, inner) && Same(s.First, outer)));

    // Only absorb coordinate noise, never the station lookup tolerance.
    private static bool Same(Point a, Point b)
      => Math.Abs(a.Offset - b.Offset) <= 1e-8 && Math.Abs(a.Z - b.Z) <= 1e-8 &&
        a.X.HasValue == b.X.HasValue &&
        (!a.X.HasValue || double.Hypot((a.X - b.X)!.Value, (a.Y - b.Y)!.Value) <= 1e-8);
  }

  public Part AddPart(string? handle)
  {
    var part = new Part(handle);
    _parts.Add(part);
    return part;
  }

  public sealed record Measurement(string Status, string? SubassemblyHandle = null, Point? Inner = null,
    Point? Outer = null, double? Width = null, double? SlopePercent = null, bool? Direct = null);

  private static int Sign(string side) => side switch
  {
    "left" => -1,
    "right" => 1,
    _ => throw new ArgumentException("Use left or right.", nameof(side))
  };

  /// <summary>Measure a unique two-vertex link even when point labels are absent or identical.</summary>
  public Measurement MeasureLink(string side)
  {
    var sign = Sign(side);
    Measurement? only = null;
    foreach (var part in _parts)
    {
      if (part.CodedLinks == null) continue;
      foreach (var vertices in part.CodedLinks)
      {
        if (vertices.Length < 2) return new("incompleteLink");
        var opposite = vertices.Any(p => sign * p.Offset < 0);
        if (opposite && !vertices.Any(p => sign * p.Offset > 0)) continue;
        if (only != null) return new("ambiguous");
        if (opposite) return new("crossing");
        if (vertices.Length != 2) return new("multiSegment");
        var inner = vertices[0];
        var outer = vertices[1];
        if (sign * outer.Offset < sign * inner.Offset) (inner, outer) = (outer, inner);
        var width = sign * (outer.Offset - inner.Offset);
        if (width <= 1e-9) return new("zeroWidth");
        var slope = 100 * (outer.Z - inner.Z) / width;
        if (!double.IsFinite(slope)) return new("nonFinite");
        only = new("measured", part.Handle, inner, outer, width, slope, true);
      }
    }
    return only ?? new("missingLink");
  }

  /// <summary>Negative percent means falling away from the baseline on either side.</summary>
  public Measurement Measure(string side, bool allowChord = false)
  {
    var sign = Sign(side);
    bool hasInner = false, hasOuter = false, samePart = false, zeroWidth = false, reversed = false, disconnected = false;
    Measurement? only = null;
    foreach (var part in _parts)
    {
      var inners = part.InnerPoints.Where(p => sign * p.Offset >= 0).ToArray();
      var outers = part.OuterPoints.Where(p => sign * p.Offset >= 0).ToArray();
      hasInner |= inners.Length > 0;
      hasOuter |= outers.Length > 0;
      if (inners.Length == 0 || outers.Length == 0) continue;
      samePart = true;
      foreach (var inner in inners)
      foreach (var outer in outers)
      {
        var width = sign * (outer.Offset - inner.Offset);
        if (width < 0) { reversed = true; continue; }
        if (width <= 1e-9) { zeroWidth = true; continue; }
        var direct = part.Connected(inner, outer);
        if (!direct && !allowChord) { disconnected = true; continue; }
        if (only != null) return new("ambiguous");
        var percent = 100 * (outer.Z - inner.Z) / width;
        if (!double.IsFinite(percent)) return new("nonFinite");
        only = new("measured", part.Handle, inner, outer, width, percent, direct);
      }
    }
    return only ?? new(!hasInner && !hasOuter ? "missingBoth" : !hasInner ? "missingInner" :
      !hasOuter ? "missingOuter" : !samePart ? "differentParts" : disconnected ? "noDirectLink" :
      zeroWidth ? "zeroWidth" : reversed ? "reversed" : "noPair");
  }
}
