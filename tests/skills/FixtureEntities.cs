// Only used by RecipeFixtures. These names also allow the fully qualified
// types in a recipe to be resolved without rewriting any Civil calls.
using RecipeFixtures;

namespace Autodesk.Civil.DatabaseServices;

public class Entity : DbObject
{
  public bool IsReferenceObject { get; set; }
  public bool IsReferenceValid { get; set; } = true;
  public bool IsReferencedSourceExisting { get; set; } = true;
  public bool IsReferenceStale { get; set; }
  public string StyleName => "Default";
  public string Layer => "0";
  public string Description { get; set; } = "";
  public void UpgradeOpen() { }
}
public enum AlignmentType { Centerline, Offset }
public enum ProfileType { EG, FG, Superimposed, CorridorFeature, OffsetProfile }
public enum ProfileUpdateType { Static, Dynamic }
public enum StationEquationType { Increasing, Decreasing }
public record StationEquation(double RawStationBack, double StationBack, double StationAhead, StationEquationType EquationType);
public sealed class SurveyFigure : Entity { }
public partial class Alignment : Entity
{
  public List<ObjectId> Profiles { get; } = new();
  public List<ObjectId> GetProfileIds() => Profiles;
  public List<ObjectId> Groups { get; } = new();
  public List<ObjectId> GetSampleLineGroupIds() => Groups;
  public List<StationEquation> StationEquations { get; } = new();
  public double StartingStation { get; set; }
  public double EndingStation { get; set; } = 200;
  public double EndingStationWithEquations { get; set; } = 200;
  public Func<double, double, Point2d>? PlanPoint { get; set; }
  public Func<double, double, (double Station, double Offset)>? Projection { get; set; }
  public void PointLocation(double station, double offset, ref double east, ref double north)
  {
    if (PlanPoint != null)
    {
      var p = PlanPoint(station, offset);
      east = p.X;
      north = p.Y;
      return;
    }
    if (offset > 20) throw new Autodesk.Civil.PointNotOnEntityException();
    east = station - Origin;
    north = offset;
  }
  public AlignmentType AlignmentType { get; set; }
  public Alignment OffsetAlignmentInfo => this;
  public ObjectId ParentAlignmentId { get; set; }
  public double Origin { get; init; }
  public Alignment Entities => this;
  public int Count => Components.Count;
  public List<AlignmentEntity> Components { get; } = new();
  public double Length { get; set; } = 200;
  public AlignmentEntity GetEntityByOrder(int index) => Components[index];
  public Func<double, string>? StationText { get; set; }
  public string GetStationStringWithEquations(double raw) => StationText != null ? StationText(raw)
    : "display-" + raw.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
  public AlignmentEntity EntityAtStation(double raw) => new AlignmentArc();
  public void StationOffset(double x, double y, ref double station, ref double offset)
  {
    if (Projection != null)
    {
      (station, offset) = Projection(x, y);
      return;
    }
    station = Origin + x;
    offset = y;
  }
}
public class Profile : Entity
{
  public ObjectId AlignmentId { get; set; }
  public ObjectId DataSourceId { get; set; }
  public ObjectId ParentProfileId { get; set; }
  public ObjectId ParentAlignmentId { get; set; }
  public ProfileType ProfileType { get; set; } = ProfileType.FG;
  public ProfileUpdateType UpdateMode { get; set; } = ProfileUpdateType.Dynamic;
  public Profile OffsetParameters => ProfileType == ProfileType.OffsetProfile ? this : throw new InvalidOperationException();
  public ProfileEntityCollection Entities { get; }
  public ProfilePVICollection PVIs { get; }
  public Profile()
  {
    PVIs = new(this);
    Entities = new(this);
  }
  /// <summary>Range and heights follow the PVIs, as in a layout profile that is being edited.</summary>
  public bool Live { get; set; }
  private double _start, _end = 200;
  public double StartingStation { get => Live ? PVIs[0].Station : _start; set => _start = value; }
  public double EndingStation { get => Live ? PVIs[^1].Station : _end; set => _end = value; }
  public Func<double, double> Elevations { get; set; } = _ => 90;
  public double ElevationAt(double station) => Elevations(station);
  public double Grade { get; set; } = 0.015;
  public double GradeAt(double station) => Grade;
}
public enum ProfileEntityType { None, Tangent, ParabolaSymmetric, Circular }
public class AlignmentEntity
{
  public List<AlignmentSubEntity> Parts { get; } = new();
  public int SubEntityCount => Parts.Count;
  public AlignmentSubEntity this[int index] => Parts[index];
  public string EntityType => "Arc";
  public int EntityId => 4;
}
public record AlignmentSubEntity(Point2d StartPoint, Point2d EndPoint)
{
  public double StartStation { get; init; }
  public double EndStation { get; init; }
  public double Length { get; init; }
}
public record AlignmentSubEntityLine(Point2d A, Point2d B) : AlignmentSubEntity(A, B);
public record AlignmentSubEntityArc(Point2d A, Point2d B, Point2d CenterPoint, bool Clockwise) : AlignmentSubEntity(A, B)
{
  public double Radius => CenterPoint.GetDistanceTo(StartPoint);
}
public class AlignmentArc : AlignmentEntity
{
  public double Radius => 320;
}
public class ProfileEntity
{
  public virtual double StartStation { get; set; } = 20;
  public virtual double EndStation { get; set; } = 40;
  public double Length { get; init; }
  public string EntityType => "Symmetric";
  public ProfileEntityConstraintType Constraint1 { get; set; } = ProfileEntityConstraintType.Free;
  public EntityVerticalConstraintType Constraint2 { get; set; } = EntityVerticalConstraintType.CurveLength;
}
public class ProfileParabolaSymmetric : ProfileEntity
{
  public double PVIStation => 30;
  public double PVIElevation => 90.5;
  public virtual double K { get; set; } = 22;
  public double Radius => 100 * K;
  public virtual double HighLowPointStation => double.NaN;
}
public class FeatureLine : Entity
{
  public double Length2D { get; set; }
  public int CurvesCount { get; set; }
  public Point3dCollection Points { get; } = new(Array.Empty<Point3d>());
  public List<double> Bulges { get; } = new();
  public Point3dCollection GetPoints(Autodesk.Civil.FeatureLinePointType type) => Points;
  public double GetBulge(int index) => Bulges[index];
}
public class Surface : Entity
{
  public bool IsOutOfDate { get; set; }
  public void Rebuild() => IsOutOfDate = false;
  public Func<double, double, double> Elevations { get; set; } = (_, _) => 0;
  public double FindElevationAtXY(double x, double y) => Elevations(x, y);
}
public sealed record TinSurfaceVertex(Point3d Location);
// Civil 3D 2025 ends when a script walks through the triangles of a surface that has none.
public sealed class TinSurfaceTriangleCollection : List<TinSurfaceTriangle>
{
  public new IEnumerator<TinSurfaceTriangle> GetEnumerator() =>
    Count > 0 ? ((IEnumerable<TinSurfaceTriangle>)this).GetEnumerator() : throw new AccessViolationException("Civil 3D ends here.");
}
public class TinSurface : Surface
{
  public List<TinSurfaceVertex> Vertices { get; } = new();
  public List<object> Operations { get; } = new();
  public TinSurfaceTriangleCollection Triangles { get; } = new();
  public TinSurfaceTriangleCollection GetTriangles(bool includeInvisible) =>
    includeInvisible ? throw new InvalidOperationException() : Triangles;
  public (double MinimumElevation, double MaximumElevation, int NumberOfPoints) GetGeneralProperties()
    => Vertices.Count + Triangles.Count > 0 ? (10, 20, Vertices.Count) : throw new InvalidOperationException("The surface has no point or triangle.");
  // Only the square XY lookup is used by the name-selection tests.
  public IEnumerable<TinSurfaceVertex> GetVerticesInsideBorder(Point3dCollection border) => Vertices.Where(v =>
    v.Location.X >= border.Min(p => p.X) && v.Location.X <= border.Max(p => p.X)
    && v.Location.Y >= border.Min(p => p.Y) && v.Location.Y <= border.Max(p => p.Y));
  public void DeleteVertices(List<TinSurfaceVertex> selected)
  {
    Vertices.RemoveAll(selected.Contains);
    Operations.Add(new object());
  }
}
public sealed class Assembly : Entity
{
  public string Type => "Other";
  public string CodeSetStyleName => "Codes";
  public Point3d Location => new(0, 0, 0);
  public List<object> OffsetAssemblies { get; } = new();
  public List<AssemblyGroup> Groups { get; } = new();
}
public sealed class OffsetAssembly
{
  public List<AssemblyGroup> Groups { get; } = new();
}
public sealed record AssemblyGroup(string Name, ObjectId[] Ids)
{
  public ObjectId[] GetSubassemblyIds() => Ids;
}
public sealed record LayoutItem(params string[] Codes);
public sealed class Subassembly : Entity
{
  public List<LayoutItem> Points { get; } = new();
  public List<LayoutItem> Links { get; } = new();
  public List<LayoutItem> Shapes { get; } = new();
  public sealed record Parameter(string Key, string DisplayName, object Value, int DisplayOrder);
  public List<Parameter> ParamsDouble { get; } = new();
  public List<Parameter> ParamsLong { get; } = new();
  public List<Parameter> ParamsBool { get; } = new();
  public List<Parameter> ParamsString { get; } = new();
  public sealed record Generator(string MacroOrClassName, string ProjectOrAssemblyName, string GeometryGenerateMode);
  public Generator? GeometryGenerator { get; set; }
  public bool IsFromSubassemblyComposer => false;
  public bool HasSide { get; set; }
  public string Side { get; set; } = "Both";
  public ObjectId SubassemblyHookTo => ObjectId.Null;
  public int PointIndexHookTo => 0;
  public Point2d OffsetToAssembly => new(0, 0);
  public bool AttachedToOffsetAssembly => OffsetAssemblyName != null;
  public string? OffsetAssemblyName { get; set; }
  public SubassemblyStatus Status { get; set; }
}
public enum SubassemblyStatus { UpToDate, OutOfDate, FileNotFound }
