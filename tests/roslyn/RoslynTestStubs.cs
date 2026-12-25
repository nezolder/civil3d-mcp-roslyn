// Minimal stand-ins so the real RoslynExecutor compiles and runs scripts
// without Autodesk assemblies. Every namespace the executor imports must exist.

namespace Autodesk.AutoCAD.ApplicationServices
{
  public class ApplicationServicesStub { }
  public class Document
  {
    public void SendStringToExecute(string command, bool activate, bool wrapUpInactiveDoc, bool echo) { }
  }
  public class DocumentCollection { }
  // Extension methods, as in the real assembly.
  public static class DocumentCollectionExtension
  {
    public static Document Open(this DocumentCollection documents, string fileName) => new();
    public static Document Add(this DocumentCollection documents, string templateFileName) => new();
  }
}
namespace Autodesk.AutoCAD.EditorInput { public class EditorInputStub { } }
namespace Autodesk.AutoCAD.Geometry
{
  public readonly record struct Point2d(double X, double Y);
  public readonly record struct Point3d(double X, double Y, double Z);
  public readonly record struct Vector2d(double X, double Y);
  public readonly record struct Vector3d(double X, double Y, double Z);
  public readonly record struct Scale2d(double X, double Y);
  public readonly record struct Scale3d(double X, double Y, double Z);
}
namespace Autodesk.AutoCAD.Runtime
{
  public class RuntimeStub { }
  // Same simple names as System.Exception and Autodesk.Civil.ErrorStatus, as in the real host.
  public class Exception : System.Exception { }
  public enum ErrorStatus { OK = 0, KeyNotFound = 1 }
}
namespace Autodesk.Civil
{
  public class CivilStub { }
  public enum ErrorStatus { Unknown = 0 }
}
namespace Autodesk.Civil.ApplicationServices { public class CivilApplicationServicesStub { } }
namespace Autodesk.Civil.Settings { public class SettingsStub { } }

namespace Autodesk.AutoCAD.DatabaseServices
{
  public class TransactionManager { public List<object> GetAllObjects() => new(); }
  public readonly record struct Extents2d(
    Autodesk.AutoCAD.Geometry.Point2d MinPoint, Autodesk.AutoCAD.Geometry.Point2d MaxPoint);
  public readonly record struct Extents3d(
    Autodesk.AutoCAD.Geometry.Point3d MinPoint, Autodesk.AutoCAD.Geometry.Point3d MaxPoint);

  public readonly struct Handle
  {
    public Handle(long value) => Value = value;
    public long Value { get; }
    public override string ToString() => Value.ToString("X", System.Globalization.CultureInfo.InvariantCulture);
  }

  public readonly struct ObjectId
  {
    private readonly bool _hasValue;
    private readonly Handle _handle;
    public ObjectId(Handle handle) { _hasValue = true; _handle = handle; }
    public bool IsNull => !_hasValue;
    public bool IsValid => _hasValue;
    public Handle Handle => _handle;
  }

  public enum OpenMode { ForRead, ForWrite }
  public class DBObject { }

  public class Entity
  {
    public string Name { get; set; } = "entity";
    public string Layer { get; set; } = "0";
  }

  // The real AutoCAD and Civil assemblies both declare these simple names.
  public class Surface { }
  public class Section { }
  public class Table { }
}

namespace Autodesk.Civil.DatabaseServices
{
  public class Alignment : Autodesk.AutoCAD.DatabaseServices.Entity
  {
    public double Length => 12.5;
    public void PointLocation(double s, double d, ref double x, ref double y) { x = s + 1000; y = 2000 - d; }
    public void StationOffset(double x, double y, ref double s, ref double d) { s = x - 1000; d = 2000 - y; }
    public double StartingStation => 0;
  }

  public class DBObject { }
  public class Entity : Autodesk.AutoCAD.DatabaseServices.Entity { }

  // Shapes behind the hints for a member that does not exist: a base type whose
  // derived types have it, and a typed list with a few members of its own.
  public class AlignmentPart { public int PartId => 1; }
  public class AlignmentLinePart : AlignmentPart { public double StartStation => 0; }
  public class AlignmentArcPart : AlignmentPart { public double StartStation => 0; public double Radius => 5; }
  public class BoundaryPart { }
  public class BoundaryList
  {
    public string Title => "";
    public int Count => 0;
    public BoundaryPart this[int index] => new();
    public System.Collections.Generic.IEnumerator<BoundaryPart> GetEnumerator() { yield break; }
  }

  // Stands in for the real profile, whose grade points take a change also when
  // the profile is only open for read.
  public class Feature : Entity
  {
    public bool IsEditable => true;
    public static bool IsEditableFeature(Autodesk.AutoCAD.DatabaseServices.ObjectId id) => true;
  }
  public class Surveyed : Feature { }
  public class Point { public bool IsHidden => true; }
  public class Profile : Feature
  {
    public ProfilePVICollection PVIs { get; } = new();
  }
  public class ProfilePVICollection
  {
    public int Count { get; private set; }
    public void AddPVI(double station, double elevation) => Count++;
  }

  public class Corridor : Feature { public void Rebuild() { } }
  public static class QTOUtility { public static void GenerateXMLReport(string path) { } public static int Other() => 7; }

  // Stands in for the real group, whose section source list needs write access.
  public class SampleLineGroup : Entity
  {
    public List<string> GetSectionSources() => new() { "EG", "Corridor" };
  }

  public class Surface : Entity
  {
    public double GetBoundedVolumes(object polygon) => 1.5;
    public object GetGeneralProperties() => new();
  }
  public class TinVolumeSurface : Surface
  {
    public TinSurfaceTriangleCollection GetTriangles(bool includeInvisible) => new();
  }
  public class TinSurface : Surface
  {
    public TinSurfaceTriangleCollection Triangles => new();
    public TinSurfaceTriangleCollection GetTriangles(bool includeInvisible) => new();
  }
  public class TinSurfaceVertex { public TinSurfaceTriangleCollection Triangles => new(); }
  public class TinSurfaceTriangle { }
  // Without triangles the real one ends Civil 3D when it is walked over.
  public class TinSurfaceTriangleCollection : System.Collections.IEnumerable
  {
    public int Count => 0;
    public System.Collections.IEnumerator GetEnumerator() => Array.Empty<TinSurfaceTriangle>().GetEnumerator();
  }
  public class AppliedSubassembly
  {
    public object[] Parameters => new object[] { 1, 2 };
  }
  public class Section : Entity { }
  public class Table : Entity { }
}

namespace Autodesk.Civil.DatabaseServices.Styles
{
  public class SurfaceStyle { }
}

namespace Civil3DMcpPlugin
{
  /// <summary>Script globals; the real one wraps the active Civil document.</summary>
  public class ScriptContext
  {
    public int Value { get; set; } = 41;
    public RoadMath Road { get; } = new();
    internal string[]? QueryNames { get; init; }
    internal object[] QueryValues { get; set; } = Array.Empty<object>();
    public T QueryInput<T>(int index) => (T)QueryValues[index];
    public ScriptContext CivilDoc => this;
    public ScriptContext Transaction => this;
    public Autodesk.AutoCAD.DatabaseServices.ObjectId[] GetAlignmentIds()
      => new[] { new Autodesk.AutoCAD.DatabaseServices.ObjectId(new(10)) };
    public object GetObject(Autodesk.AutoCAD.DatabaseServices.ObjectId id, Autodesk.AutoCAD.DatabaseServices.OpenMode mode)
      => new Autodesk.Civil.DatabaseServices.Alignment { Name = "Főút" };
    public Autodesk.Civil.DatabaseServices.Profile GetProfile(Autodesk.AutoCAD.DatabaseServices.OpenMode mode) => new();
    public void Commit() => Value = -1;
  }

  /// <summary>Same shape as the plugin's exception in PluginRuntime.cs.</summary>
  public sealed class JsonRpcDispatchException : Exception
  {
    public JsonRpcDispatchException(string code, string message, bool operationCommitted = false)
      : base(message)
    {
      Code = code;
      OperationCommitted = operationCommitted;
    }

    public string Code { get; }
    public bool OperationCommitted { get; }
  }
}
