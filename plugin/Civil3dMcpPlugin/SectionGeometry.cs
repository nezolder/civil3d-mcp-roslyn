#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Civil3DMcpPlugin;

/// <summary>
/// Section observations in signed offset and world elevation. Point codes and
/// optional link codes are selected by the caller before populating this object.
/// Never pair across applied subassembly instances, even for equal handles.
/// </summary>
public sealed class SectionGeometry
{
  private readonly List<Part> _parts = new();
  public readonly record struct Point(double Offset, double Z);
  public readonly record struct Segment(Point First, Point Last);

  public sealed class Part
  {
    internal readonly string? Handle;
    internal readonly HashSet<Point> InnerPoints = new();
    internal readonly HashSet<Point> OuterPoints = new();
    internal readonly List<Segment> Links = new();
    internal Part(string? handle) => Handle = handle;

    public void Inner(double offset, double z) => InnerPoints.Add(Valid(offset, z));
    public void Outer(double offset, double z) => OuterPoints.Add(Valid(offset, z));
    public void Link(double offsetA, double zA, double offsetB, double zB)
      => Links.Add(new(Valid(offsetA, zA), Valid(offsetB, zB)));

    private static Point Valid(double offset, double z)
    {
      if (!double.IsFinite(offset) || !double.IsFinite(z))
        throw new ArgumentException("Section offsets and elevations must be finite.");
      return new(offset, z);
    }

    internal bool Connected(Point inner, Point outer) => Links.Any(s =>
      (Same(s.First, inner) && Same(s.Last, outer)) || (Same(s.Last, inner) && Same(s.First, outer)));

    // Only absorb coordinate noise, never the station lookup tolerance.
    private static bool Same(Point a, Point b)
      => Math.Abs(a.Offset - b.Offset) <= 1e-8 && Math.Abs(a.Z - b.Z) <= 1e-8;
  }

  public Part AddPart(string? handle)
  {
    var part = new Part(handle);
    _parts.Add(part);
    return part;
  }

  public sealed record Measurement(string Status, string? SubassemblyHandle = null, Point? Inner = null,
    Point? Outer = null, double? Width = null, double? SlopePercent = null, bool? Direct = null);

  /// <summary>Negative percent means falling away from the baseline on either side.</summary>
  public Measurement Measure(string side, bool allowChord = false)
  {
    var sign = side switch
    {
      "left" => -1,
      "right" => 1,
      _ => throw new ArgumentException("Use left or right.", nameof(side))
    };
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
