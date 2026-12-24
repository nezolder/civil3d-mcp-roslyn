global using Handle = RecipeFixtures.Handle;
global using ObjectId = RecipeFixtures.ObjectId;
global using DBObject = RecipeFixtures.DbObject;
global using Point2d = RecipeFixtures.Point2d;
global using Point3d = RecipeFixtures.Point3d;
using RecipeFixtures;
using Autodesk.Civil.DatabaseServices;
using Autodesk.Civil.DatabaseServices.Styles;
using static Autodesk.Civil.DatabaseServices.Styles.SubassemblySubentityStyleType;
using static Autodesk.Civil.DatabaseServices.Styles.CodeSetStyleItemType;

// Roslyn imports these namespaces. The simulated Civil types themselves
// come from the same project that executes individual recipe fixtures.
namespace Autodesk.AutoCAD.ApplicationServices { public class ApplicationStub { } }
namespace Autodesk.AutoCAD.DatabaseServices
{
  public readonly record struct Extents2d(Point2d MinPoint, Point2d MaxPoint);
  public readonly record struct Extents3d(Point3d MinPoint, Point3d MaxPoint);
}
namespace Autodesk.AutoCAD.EditorInput { public class EditorStub { } }
namespace Autodesk.AutoCAD.Runtime { public class RuntimeStub { } }
namespace Autodesk.AutoCAD.Geometry
{
  public readonly record struct Vector2d(double X, double Y);
  public readonly record struct Vector3d(double X, double Y, double Z);
  public readonly record struct Scale2d(double X, double Y);
  public readonly record struct Scale3d(double X, double Y, double Z);
}
namespace Autodesk.Civil.ApplicationServices { public class CivilStub { } }
namespace Autodesk.Civil.Settings { public class SettingsStub { } }

namespace Civil3DMcpPlugin
{
  public sealed class ScriptContext
  {
    internal const string Instance = "abcdef01020304050607080901020304";
    internal string[]? QueryNames { get; init; }
    internal object[] QueryValues { get; set; } = Array.Empty<object>();
    public T QueryInput<T>(int index) => (T)QueryValues[index];
    public CivilDocument CivilDoc { get; } = new();
    public object Document => this;
    public Database Database { get; } = new();
    public Transaction Transaction { get; }
    public string? DrawingFile => null;
    public RoadMath Road { get; } = new();
    public bool ResultFilesEnabled { get; init; }
    internal ResultSource Source => new(Instance, Database.Filename, Database.FingerprintGuid, "active", "read", null);

    public Dictionary<string, object?> SaveTable(string name, System.Collections.IEnumerable rows, bool compact = false)
      => ResultFiles.SaveTable(name, rows, ResultFilesEnabled, DateTime.Now, Source, compact);

    // Reconstruct independent observations of the fixture for each query,
    // preserving handles and GUIDs, like successive reads of one drawing.
    internal ScriptContext(string phase)
    {
      Database.FingerprintGuid = "22222222-2222-2222-2222-222222222222";
      Transaction = new(Database);
      var stock = phase == "hungarian";
      var custom = phase == "custom";
      if (phase == "survey")
      {
        string[] labels = ["K|?", "K|?", "k|?", " K|? ", "天 30", ""];
        for (int i = 0; i < 2100; i++)
          CivilDoc.CogoPoints.Add(Database.Add(0x60000 + i, new CogoPoint {
            PointNumber = (uint)(i + 1), RawDescription = labels[i % labels.Length], Easting = 650000 + i, Northing = 200000
          }));
      }
      if (stock)
        CivilDoc.CodeSetStyles.Add(Database.Add(0x71, new CodeSetStyle { Name = "Codes", Items = {
          new(LinkType, DefaultItemType, "<default>"), new(LinkType, NormalItemType, "Burkolat"),
        } }));
      if (custom)
      {
        long styleId = 0x59001;
        void AddStyle(List<ObjectId> family, string name) =>
          family.Add(Database.Add(styleId++, new StyleBase { Name = name }));
        AddStyle(CivilDoc.AlignmentStyles, "軸 \"A\" / α");
        AddStyle(CivilDoc.AlignmentStyles, "I");
        AddStyle(CivilDoc.AlignmentStyles, "i");
        AddStyle(CivilDoc.AlignmentStyles, "İ");
        AddStyle(CivilDoc.AlignmentLabelSetStyles, "Út, szelvény");
        AddStyle(CivilDoc.ProfileStyles, "I\u0301v");
        AddStyle(CivilDoc.ProfileLabelSetStyles, "平面");
        AddStyle(CivilDoc.ProfileViewStyles, "مقطع");
        AddStyle(CivilDoc.ProfileViewBandSetStyles, "Band (β)");
        CivilDoc.CodeSetStyles.Add(Database.Add(0x71, new CodeSetStyle { Name = "記号 / θ", Items = {
          new(MarkerType, NormalItemType, "R"), new(LinkType, NormalItemType, "R", "right", "design"),
          new(ShapeType, NormalItemType, "R"), new(ShapeType, NormalItemType, "unused"),
          new(LinkType, DefaultItemType, "<default>"), new(LinkType, NoCodeItemType, "<none>"),
        } }));
      }
      string AxisCode(int direction) => !custom ? "Tető" : direction < 0 ? "左/0" : "R";
      string EdgeCode(int direction) => !custom ? "FSSz" : direction < 0 ? " B-ή,左 " : "r";
      string SurfaceCode(int direction) => custom ? AxisCode(direction) : "Burkolat";
      var lower = custom ? "Top" : "Datum";
      var lowerAxis = custom ? "ø / «a»" : "Tető_Ágyazat";
      var lowerEdge = custom ? "层边 \"A,B\"\\1" : "FSSz_Ágyazat";
      var main = new Corridor { Name = "Road A", IsOutOfDate = phase == "stale" };
      var alignment = new Alignment {
        Name = "Axis", EndingStation = 1000, EndingStationWithEquations = 1000, Length = 1000,
        PlanPoint = (s, o) => new(s, -o), Projection = (x, y) => (x, -y),
        Components = { new() { Parts = {
          new AlignmentSubEntityLine(new(0, 0), new(1000, 0)) { EndStation = 1000 }
        } } }
      };
      var axis = Database.Add(0x20, alignment);
      CivilDoc.Alignments.Add(axis);
      var design = Database.Add(0x21, new Profile { Name = "Design", AlignmentId = axis, EndingStation = 1000, Grade = 0 });
      var left = Database.Add(0x23, new Subassembly { Name = "Lane", HasSide = true, Side = "Left" });
      var right = Database.Add(0x24, new Subassembly { Name = "Lane", HasSide = true, Side = "Right" });
      var assembly = Database.Add(0x25, new Assembly { Name = "Standard", Groups = {
        new("Left", [left]), new("Right", [right]),
      } });
      if (stock || custom)
      {
        main.PointLabels = [AxisCode(-1), EdgeCode(-1), AxisCode(1), EdgeCode(1), lowerAxis, lowerEdge];
        main.LinkLabels = [SurfaceCode(-1), SurfaceCode(1), lower, "∑ P"];
        main.ShapeLabels = [AxisCode(-1), AxisCode(1), "層-α"];
        main.CorridorSurfaces.Add(new("Surface A", ObjectId.Null) { LinkLabels = [SurfaceCode(-1), SurfaceCode(1)] });
        foreach (var direction in new[] { -1, 1 })
        {
          var part = (Subassembly)Transaction.GetObject(direction < 0 ? left : right, OpenMode.ForRead);
          part.Points.AddRange([new(AxisCode(direction)), new(EdgeCode(direction))]);
          part.Links.Add(new(SurfaceCode(direction)));
          part.Shapes.Add(new(AxisCode(direction), "層-α"));
        }
      }
      var target = Database.Add(phase == "retargeted" ? 0x27 : 0x26,
        new Polyline(new(0, -3.5, 0), new(1000, -3.5, 0)) { Closed = false });
      CivilDoc.CorridorCollection.Add(Database.Add(0x10, main));
      CivilDoc.AssemblyCollection.Add(assembly);
      var baseline = new Baseline
      {
        Alignment = axis, Profile = design, EndStation = 1000,
        BaselineGuid = Guid.Parse("33333333-3333-3333-3333-333333333333"),
        Built = stock ? [0, 25, 50, 75, 100] : Enumerable.Range(0, 101).Select(i => i * 10d).ToArray(),
      };
      main.Baselines.Add(baseline);
      // Constant fill area 10 at 10-unit intervals, with a zero initial row.
      var group = new SampleLineGroup { Name = "Sections", ParentAlignmentId = axis };
      alignment.Groups.Add(Database.Add(0x30, group));
      var list = Guid.Parse("55555555-5555-5555-5555-555555555555");
      group.MaterialLists.Add(new("Soil", list, 1));
      group.Reports[list] = baseline.Built.Select((s, i) =>
      {
        var id = Database.Add(0x100 + i, new SampleLine(s));
        group.Lines.Add(id);
        return new QTOSectionalResult(id, "Line " + i, s, new(s * 10, i == 0 ? 0 : 100));
      }).ToArray();
      if (phase == "before")
      {
        baseline.Transitions!.Add(new() { Items = {
          new(560, 570, "Right", "Slope") { StartValue = -0.025, EndValue = -0.008 },
          new(590, 600, "Right", "Slope") { StartValue = -0.008, EndValue = -0.025 },
        } });
      }
      var region = new BaselineRegion
      {
        EndStation = 1000, AssemblyId = assembly, RegionGUID = Guid.Parse("44444444-4444-4444-4444-444444444444"),
      };
      region.Targets!.Add(new() { TargetIds = new() { target } });
      region.AppliedAssemblies.Values.AddRange(baseline.Built);
      baseline.BaselineRegions.Add(region);
      foreach (var station in baseline.Built)
      {
        var applied = new AppliedAssembly { AssemblyId = assembly };
        foreach (var dir in new[] { -1, 1 })
        {
          var sub = new AppliedSubassembly { SubassemblyId = dir < 0 ? left : right };
          if (stock || custom)
          {
            // The custom lower link rises 0.5% and is named "Top". Following
            // that name instead of the selected surface reverses the sign.
            sub.Points.AddRange([
              new(0, -0.2, lowerAxis) { East = station, North = 0 },
              new(dir * 3.6, custom ? -0.182 : -0.272, lowerEdge) { East = station, North = -dir * 3.6 },
              new(0, 0, AxisCode(dir)) { East = station, North = 0 },
              new(dir * 3.6, -0.072, EdgeCode(dir)) { East = station, North = -dir * 3.6 }]);
            sub.Links.Add(new(lower, sub.Points[0], sub.Points[1]));
            sub.Links.Add(new(SurfaceCode(dir), sub.Points[3], sub.Points[2]));
            sub.Links[1].CorridorCodes.Add(custom ? "∑ P" : AxisCode(dir));
            var outside = new CalculatedLink("", sub.Points[1], sub.Points[3]);
            var inside = new CalculatedLink("", sub.Points[2], sub.Points[0]);
            if (custom) sub.Links.AddRange([outside, inside]);
            // Area = mean edge thickness times horizontal width.
            sub.Shapes.Add(new(custom ? 0.558 : 0.72, AxisCode(dir), "層-α")
            {
              CalculatedLinks = { sub.Links[0], outside, sub.Links[1], inside }
            });
            applied.Subs.Add(sub);
            continue;
          }
          var slope = phase == "before" && dir > 0 && station is >= 570 and <= 590 ? -0.8 : -2.5;
          var moved = phase == "moved" && dir < 0 && station == 600;
          var x = station + (moved ? 0.003 : 0);
          var y = moved ? 0.004 : 0;
          sub.Points.AddRange([new(0, 0, "Crown") { East = x, North = y },
            new(dir * 3.5, 3.5 * slope / 100, "ETW") { East = x, North = y - dir * 3.5 }]);
          sub.Links.Add(new("Top", sub.Points[0], sub.Points[1]));
          applied.Subs.Add(sub);
        }
        baseline.Applied[station] = applied;
      }
    }
  }
}
