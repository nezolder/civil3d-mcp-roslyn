#nullable enable
using System;
using System.Collections.Generic;

namespace Civil3DMcpPlugin;

/// <summary>
/// Detached plan geometry of one offset target. Intersect the actual
/// segments with a section through (x, y) along positive Civil offset.
/// No tessellation, extensions, nearest-object choice or DWG entities.
/// </summary>
public sealed class OffsetPath
{
  // This is a geometric coincidence tolerance, independent of any project
  // tolerance for comparing the result with an edge in the built corridor.
  private const double Epsilon = 1e-8;
  private readonly List<Part> _parts = new();
  private Node? _tree;
  public int Count => _parts.Count;
  public double Length { get; private set; }

  public sealed record Crossings(double[] Offsets, bool Overlap);

  private readonly record struct Point(double X, double Y)
  {
    internal double Distance(Point b) => Math.Sqrt((X - b.X) * (X - b.X) + (Y - b.Y) * (Y - b.Y));
    internal bool Finite => double.IsFinite(X) && double.IsFinite(Y);
  }

  private readonly record struct Bounds(double X0, double Y0, double X1, double Y1)
  {
    internal Bounds Include(Point p) =>
      new(Math.Min(X0, p.X), Math.Min(Y0, p.Y), Math.Max(X1, p.X), Math.Max(Y1, p.Y));
    internal Bounds Union(Bounds b) =>
      new(Math.Min(X0, b.X0), Math.Min(Y0, b.Y0), Math.Max(X1, b.X1), Math.Max(Y1, b.Y1));
  }

  private sealed class Part
  {
    internal readonly Point A, B, Center;
    internal readonly Bounds Box;
    internal readonly double Radius, Length;
    private readonly double _start, _sweep;
    private readonly bool _clockwise;

    internal Part(Point a, Point b, Point? center = null, bool clockwise = false)
    {
      A = a;
      B = b;
      if (!a.Finite || !b.Finite || center is { Finite: false }) throw new ArgumentException("Non-finite target.");
      Box = new Bounds(a.X, a.Y, a.X, a.Y).Include(b);
      Length = a.Distance(b);
      if (center == null) return;
      Center = center.Value;
      Radius = a.Distance(Center);
      if (Radius <= Epsilon || Length <= Epsilon || Math.Abs(Radius - b.Distance(Center)) > Math.Max(Epsilon, 1e-10 * Radius))
        throw new ArgumentException("Indeterminate target arc.");
      _clockwise = clockwise;
      _start = Math.Atan2(a.Y - Center.Y, a.X - Center.X);
      _sweep = Angle(b);
      Length = Radius * _sweep;
      foreach (var p in new[] { new Point(Center.X + Radius, Center.Y), new Point(Center.X - Radius, Center.Y),
        new Point(Center.X, Center.Y + Radius), new Point(Center.X, Center.Y - Radius) })
        if (OnArc(p)) Box = Box.Include(p);
    }

    private double Angle(Point p)
    {
      var angle = Math.Atan2(p.Y - Center.Y, p.X - Center.X) - _start;
      if (_clockwise) angle = -angle;
      return angle < 0 ? angle + 2 * Math.PI : angle;
    }

    internal bool OnArc(Point p) => Angle(p) <= _sweep || A.Distance(p) <= Epsilon || B.Distance(p) <= Epsilon;
  }

  // Consecutive pieces of a road target are usually local. A balanced
  // hierarchy lets repeated sections skip whole ranges of those pieces.
  private sealed record Node(Bounds Box, int First, int Last, Node? Left = null, Node? Right = null);
  private Node Index(int first, int last)
  {
    if (last - first <= 8)
    {
      var box = _parts[first].Box;
      for (var i = first + 1; i < last; i++) box = box.Union(_parts[i].Box);
      return new(box, first, last);
    }
    var mid = first + (last - first) / 2;
    var left = Index(first, mid);
    var right = Index(mid, last);
    return new(left.Box.Union(right.Box), first, last, left, right);
  }

  public void Line(double x0, double y0, double x1, double y1) => Add(new(new(x0, y0), new(x1, y1)));

  public void Arc(double x0, double y0, double x1, double y1, double cx, double cy, bool clockwise)
    => Add(new(new(x0, y0), new(x1, y1), new(cx, cy), clockwise));

  /// <summary>Bulge is the signed tangent of a quarter of the included angle in world XY.</summary>
  public void Bulge(double x0, double y0, double x1, double y1, double bulge)
  {
    if (!double.IsFinite(bulge)) throw new ArgumentException("Non-finite bulge.");
    if (bulge == 0) { Line(x0, y0, x1, y1); return; }
    var factor = (1 / bulge - bulge) / 4;
    Arc(x0, y0, x1, y1, x0 + (x1 - x0) / 2 - (y1 - y0) * factor,
      y0 + (y1 - y0) / 2 + (x1 - x0) * factor, bulge < 0);
  }

  private void Add(Part part)
  {
    if (!double.IsFinite(Length + part.Length)) throw new ArgumentException("Invalid target length.");
    if (part.Length == 0) return;
    Length += part.Length;
    _parts.Add(part);
    _tree = null;
  }

  public Crossings Intersect(double x, double y, double rightX, double rightY)
  {
    var scale = Math.Sqrt(rightX * rightX + rightY * rightY);
    if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(scale) || scale < Epsilon)
      throw new ArgumentException("Supply an origin and a nonzero direction of positive offset.");
    if (Count == 0) throw new InvalidOperationException("No plan geometry.");
    var dx = rightX / scale;
    var dy = rightY / scale;
    var hits = new List<double>();
    var overlap = false;
    double Offset(Point p) => (p.X - x) * dx + (p.Y - y) * dy;
    double Normal(Point p) => (p.Y - y) * dx - (p.X - x) * dy;

    void Visit(Node node)
    {
      var box = node.Box;
      var mid = new Point(box.X0 + (box.X1 - box.X0) / 2, box.Y0 + (box.Y1 - box.Y0) / 2);
      var extent = (Math.Abs(dy) * (box.X1 - box.X0) + Math.Abs(dx) * (box.Y1 - box.Y0)) / 2;
      if (Math.Abs(Normal(mid)) > extent + Epsilon) return;
      if (node.Left != null) { Visit(node.Left); Visit(node.Right!); return; }
      for (var i = node.First; i < node.Last; i++)
      {
        var part = _parts[i];
        if (part.Radius == 0)
        {
          var a = Normal(part.A);
          var b = Normal(part.B);
          if (Math.Abs(a) <= Epsilon && Math.Abs(b) <= Epsilon) overlap = true;
          else if (Math.Abs(a) <= Epsilon) hits.Add(Offset(part.A));
          else if (Math.Abs(b) <= Epsilon) hits.Add(Offset(part.B));
          else if ((a < 0) != (b < 0))
            hits.Add(Offset(part.A) + a / (a - b) * (Offset(part.B) - Offset(part.A)));
          continue;
        }
        var distance = Math.Abs(Normal(part.Center));
        if (distance > part.Radius + Epsilon) continue;
        var center = Offset(part.Center);
        var half = Math.Sqrt(Math.Max(0, (part.Radius - distance) * (part.Radius + distance)));
        void Root(double u)
        {
          if (part.OnArc(new(x + dx * u, y + dy * u))) hits.Add(u);
        }
        Root(center - half);
        if (half > Epsilon / 2) Root(center + half);
      }
    }

    Visit(_tree ??= Index(0, Count));
    hits.Sort();
    var unique = new List<double>();
    foreach (var hit in hits)
    {
      if (!double.IsFinite(hit)) throw new ArgumentException("Non-finite crossing.");
      if (unique.Count == 0 || hit - unique[^1] > Epsilon) unique.Add(hit);
    }
    return new(unique.ToArray(), overlap);
  }
}
