using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace RecipeFixtures;

/// <summary>
/// Run complete recipe bodies against small in-memory Civil objects. This verifies
/// branching, aggregation and the public result shape without loading any native DLL.
/// The separate metadata compilation checks the actual Autodesk member signatures.
/// </summary>
internal sealed class Recipes(string root, IReadOnlyList<MetadataReference> platform)
{
  private readonly Dictionary<(string Recipe, Func<string, string>? Extract), Type> _compiled = new();

  /// <param name="shorten">Leaves out repeated cases (long lists of Civil types) that the
  /// metadata compilation checks. The parameters are still substituted.</param>
  internal Model Create(string recipe, Func<string, string>? extractGuard = null, Func<string, string>? shorten = null)
  {
    var key = (recipe, extractGuard);
    if (!_compiled.TryGetValue(key, out var type))
    {
      var file = Path.Combine(root, "skills", recipe + ".skill.md");
      var text = File.ReadAllText(file);
      var body = Regex.Match(text, @"```csharp\r?\n([\s\S]*?)\r?\n```").Groups[1].Value;
      if (body.Length == 0) throw new InvalidOperationException("Missing recipe body " + recipe);
      if (shorten != null) body = shorten(body);
      // Substitute just the defaults of declared parameters. Keep all validation,
      // object selection and calculations as shipped.
      if (extractGuard != null)
      {
        body = extractGuard(body);
      }
      else
      {
        var metadata = text[..text.IndexOf("```csharp", StringComparison.Ordinal)];
        foreach (Match match in Regex.Matches(metadata, @"(?m)^  - name: (\w+)\s*$"))
        {
          var name = match.Groups[1].Value;
          var declaration = new Regex($@"(?m)^((?:var|int|double|long|bool|string) {name} = )([^\r\n]+);(?=\r?$)");
          if (declaration.Matches(body).Count != 1)
            throw new InvalidOperationException($"Expected one {name} declaration in {recipe}");
          body = declaration.Replace(body, "$1Input(\"" + name + "\", $2);");
        }
      }

      var source = $$"""
        #nullable disable
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Text;
        using RecipeFixtures;
        using Autodesk.Civil.DatabaseServices;
        public sealed class Probe : Model
        {
          public override object Run()
          {
        #line 1 "{{recipe}}"
        {{body}}
          }
        }
        """;
      var compilation = CSharpCompilation.Create("Fixture" + _compiled.Count,
        new[] { CSharpSyntaxTree.ParseText(source) },
        platform, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
      using var image = new MemoryStream();
      var result = compilation.Emit(image);
      if (!result.Success)
        throw new InvalidOperationException($"Cannot build {recipe} fixture.\n" + string.Join("\n",
          result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
      image.Position = 0;
      type = AssemblyLoadContext.Default.LoadFromStream(image).GetType("Probe", throwOnError: true)!;
      _compiled.Add(key, type);
    }
    return (Model)Activator.CreateInstance(type)!;
  }
}

public abstract class Model
{
  public abstract object Run();
  public JsonNode Read() => JsonSerializer.SerializeToNode(Run(), Serializer)!;
  private static readonly JsonSerializerOptions Serializer = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

  public readonly Dictionary<string, object> Inputs = new();
  protected T Input<T>(string name, T defaultValue) => Inputs.TryGetValue(name, out var input) ? (T)input : defaultValue;
  protected object RejectWrite(string reason, object? details = null) => new { success = false, error = reason, details };
  public readonly CivilDocument CivilDoc = new();
  public readonly Civil3DMcpPlugin.RoadMath Road = new();
  public bool ResultFilesEnabled { get; set; } = true;
  public JsonArray? StoredRows { get; private set; }
  protected Dictionary<string, object> SaveTable(string name, System.Collections.IEnumerable rows, bool compact = false)
  {
    if (!ResultFilesEnabled || !compact) throw new InvalidOperationException("Unexpected file output");
    StoredRows = new JsonArray();
    foreach (var row in rows)
    {
      var stored = JsonSerializer.SerializeToNode(row, Serializer);
      // The plugin cuts such a list and calls the file incomplete.
      if (stored is JsonObject fields && fields.Any(field => field.Value is JsonArray { Count: > 1000 })) throw new InvalidOperationException("A list of a stored row is too long");
      StoredRows.Add(stored);
    }
    return new() { ["resultRef"] = "synthetic", ["rows"] = StoredRows.Count, ["complete"] = true };
  }
  public string? DrawingFile { get; set; }
  /// <summary>Reading it with drawingFile throws, as in the plugin.</summary>
  public Model Document => DrawingFile == null ? this : throw new InvalidOperationException("Document and Editor belong to the active drawing");
  public bool IsNamedDrawing { get; set; } = true;
  public readonly Database Database = new();
  public readonly Transaction Transaction;
  protected Model() => Transaction = new Transaction(Database);
}

public readonly record struct Handle(long Value)
{
  public override string ToString() => Value.ToString("X", System.Globalization.CultureInfo.InvariantCulture);
}
public readonly record struct ObjectId(Handle Handle)
{
  public static ObjectId Null => default;
  public bool IsNull => this == Null;
  public bool IsValid => !IsNull;
  public bool IsErased => false;
}
public enum OpenMode { ForRead, ForWrite }
public class DbObject
{
  /// <summary>Set by a transaction that opened the object for write. Edits of a simulated object need it.</summary>
  public bool OpenForWrite { get; set; }
  public string Name { get; set; } = "";
  public Handle Handle { get; set; }
  public ObjectId ObjectId => new(Handle);
  public bool IsErased { get; set; }
}
public sealed partial class Database
{
  internal readonly Dictionary<ObjectId, DbObject> Objects = new();
  public ObjectId Add(long handle, DbObject item)
  {
    item.Handle = new Handle(handle);
    Objects.Add(item.ObjectId, item);
    return item.ObjectId;
  }
  public ObjectId GetObjectId(bool create, Handle handle, int unused)
  {
    if (create || !Objects.ContainsKey(new(handle))) throw new ArgumentException("No such handle");
    return new ObjectId(handle);
  }
  public bool TryGetObjectId(Handle handle, out ObjectId id)
  {
    id = new ObjectId(handle);
    return Objects.ContainsKey(id);
  }
}
public sealed class Transaction(Database database) : IDisposable
{
  public int WriteOpens { get; private set; }
  public void Commit() { }
  public void Dispose() { }
  public DbObject GetObject(ObjectId id, OpenMode mode)
  {
    if (mode == OpenMode.ForWrite) WriteOpens++;
    if (id.IsNull || database.Objects[id].IsErased) throw new InvalidOperationException("Unavailable object");
    if (mode == OpenMode.ForWrite) database.Objects[id].OpenForWrite = true;
    return database.Objects[id];
  }
}
public sealed partial class CivilDocument
{
  public CivilDocument Styles => this;
  public readonly NamedStyleIds CodeSetStyles = new(), SectionStyles = new();
  public readonly List<ObjectId> Alignments = new();
  public List<ObjectId> GetAlignmentIds() => Alignments;
  public readonly List<ObjectId> Surfaces = new();
  public List<ObjectId> GetSurfaceIds() => Surfaces;
  public CivilDocument Settings => this;
  public CivilDocument DrawingSettings => this;
  public CivilDocument UnitZoneSettings => this;
  public string CoordinateSystemCode { get; set; } = "";
  public Autodesk.Civil.Settings.DrawingUnitType DrawingUnits { get; set; }
  public Autodesk.Civil.Settings.ImperialToMetricConversionType ImperialToMetricConversion { get; set; }
}

internal static partial class Cases
{
  private static void Check(bool condition, string message)
  {
    if (!condition) throw new InvalidOperationException("Fixture failure: " + message);
  }

  internal static void Run(string root, IEnumerable<string> platform)
  {
    var references = platform.Append(typeof(Model).Assembly.Location)
      .Distinct(StringComparer.OrdinalIgnoreCase).Select(path => MetadataReference.CreateFromFile(path)).ToArray();
    var recipes = new Recipes(root, references);
    StationMath();
    OffsetMath();
    Locations(recipes);
    Volumes(recipes);
    SectionInventory(recipes);
    Quantities(recipes);
    Targets(recipes);
    CheckOffsetTargets(recipes);
    CheckElevationTargets(recipes);
    RegionTargets(recipes);
    RegionFrequency(recipes);
    MissingSubassemblyFiles(recipes);
    RegionFindings(recipes);
    Inventory(recipes);
    DependencyGuard(recipes);
    SectionChecks(recipes);
    ProjectCodes(recipes);
    ProjectStyles(recipes);
    SectionSheets(recipes);
    SectionSources(recipes);
    GisFields(recipes);
    ObjectNames(recipes);
    PointDescriptions(recipes);
    CrossingPlans(recipes);
    SectionPages(recipes);
    RoadContext(recipes);
    RoadSections(recipes);
    SlopeReferences();
    CompareSections(recipes);
    Transitions(recipes);
    TransitionEdits(recipes);
    Dependencies(recipes);
    VerticalChecks(recipes);
    ProfileEdits(recipes);
    GroundComparison(recipes);
    RoadSamples(recipes);
    Superelevation(recipes);
    TemplateComparison(recipes);
    AsBuilt(recipes);
    LandXml(recipes);
    Hatches(recipes);
    SurfaceBoundaries(recipes);
    PipeNetworks(recipes);
  }
}
