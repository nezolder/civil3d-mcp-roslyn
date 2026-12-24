using System.Text.RegularExpressions;
using Autodesk.AutoCAD.Colors;
using Autodesk.Civil.DatabaseServices.Styles;
using Autodesk.Civil.Settings;
using RecipeFixtures;

namespace Autodesk.AutoCAD.Colors
{
  public enum ColorMethod { ByLayer, ByAci, ByColor }
  public sealed record Color(ColorMethod ColorMethod, short ColorIndex = 0, byte Red = 0, byte Green = 0, byte Blue = 0)
  {
    public bool IsByLayer => ColorMethod == ColorMethod.ByLayer;
    public bool IsByBlock => false;
    public bool IsByAci => ColorMethod == ColorMethod.ByAci;
    public bool IsByColor => ColorMethod == ColorMethod.ByColor;
    public bool HasBookName => false;
    public string BookName => "";
    public string ColorName => "";
  }
}

namespace Autodesk.AutoCAD.DatabaseServices
{
  public class Entity : DbObject
  {
    public string Layer { get; set; } = "0";
  }
}

namespace Autodesk.Civil.DatabaseServices.Styles
{
  public sealed class DisplayStyle
  {
    public bool Visible { get; set; } = true;
    public string Layer { get; set; } = "0";
    public Color Color { get; set; } = new(ColorMethod.ByLayer);
    public string Linetype { get; set; } = "ByLayer";
    public double LinetypeScale { get; set; } = 1;
    public LineWeight Lineweight { get; set; } = LineWeight.ByLayer;
  }
  public enum SurfaceDisplayStyleType { MajorContour, MinorContour, Points }
  public sealed class SurfaceStyle : StyleBase
  {
    public Dictionary<SurfaceDisplayStyleType, DisplayStyle> Plan { get; } = new() { [SurfaceDisplayStyleType.MajorContour] = new() };
    public DisplayStyle GetDisplayStylePlan(SurfaceDisplayStyleType type) => Plan[type];
    public DisplayStyle GetDisplayStyleModel(SurfaceDisplayStyleType type) => throw new InvalidOperationException();
    public DisplayStyle GetDisplayStyleSection() => new();
    public SurfaceStyle ContourStyle => this;
    public double MinorContourInterval { get; set; } = 0.5;
    public double MajorContourInterval { get; set; } = 2.5;
    public bool SmoothContours => false;
  }
  public enum ProfileViewDisplayStyleType { GraphTitle, GridAtHGP, ProfileHatch }
  public sealed class ProfileViewStyle : StyleBase
  {
    public DisplayStyle Hatch { get; } = new();
    public DisplayStyle GetDisplayStylePlan(ProfileViewDisplayStyleType type) => type switch
    {
      ProfileViewDisplayStyleType.GridAtHGP => throw new OperationCanceledException("This read ends Civil 3D."),
      ProfileViewDisplayStyleType.ProfileHatch => Hatch,
      _ => new()
    };
    public ProfileViewStyle GraphStyle => this;
    public double VerticalExaggeration => 10;
    public double VerticalScale => 1;
    public string Direction => "LeftToRight";
  }
  public sealed record Setting<T>(T Value);
  public enum LabelStyleComponentType { Text = 1, Line = 2, Tick = 8 }
  public class LabelStyleComponent : StyleBase
  {
    public LabelStyleComponent General => this;
    public Setting<bool> Visible { get; set; } = new(true);
  }
  public sealed class LabelStyleTextComponent : LabelStyleComponent
  {
    public LabelStyleTextComponent Text => this;
    public Setting<string> Contents { get; set; } = new("");
    public Setting<double> Height { get; set; } = new(0.002);
    public Setting<Color> Color { get; set; } = new(new Color(ColorMethod.ByLayer));
    public Setting<double> Angle { get; } = new(0);
    public Setting<double> XOffset { get; } = new(0);
    public Setting<double> YOffset { get; } = new(0);
  }
  public sealed class LabelStyleLineComponent : LabelStyleComponent
  {
    public LabelStyleLineComponent Line => this;
    public Setting<Color> Color { get; } = new(new Color(ColorMethod.ByLayer));
  }
  public sealed class LabelStyleBlockComponent : LabelStyleComponent
  {
    public LabelStyleBlockComponent Block => this;
    public Setting<string> BlockName => throw new OperationCanceledException("This read can end Civil 3D.");
    public Setting<double> BlockHeight { get; } = new(0);
    public Setting<Color> Color { get; } = new(new Color(ColorMethod.ByLayer));
  }
  public sealed class LabelStyle : StyleBase
  {
    public LabelStyle Properties => this;
    public LabelStyle Label => this;
    public Setting<string> TextStyle { get; set; } = new("Standard");
    public Setting<string> Layer { get; set; } = new("0");
    public Setting<bool> Visibility { get; set; } = new(true);
    public ObjectIdCollection Texts { get; } = new();
    public List<ObjectId> Children { get; } = new();
    public int ChildrenCount => Children.Count;
    public ObjectId this[int index] => Children[index];
    public bool IsSupportedComponent(LabelStyleComponentType type) => type != LabelStyleComponentType.Tick;
    public ObjectIdCollection GetComponents(LabelStyleComponentType type) => type switch
    {
      LabelStyleComponentType.Text => Texts,
      LabelStyleComponentType.Line => new(),
      _ => throw new InvalidOperationException()
    };
  }
  public sealed record StylesRoot(RecipeFixtures.CivilDocument Document)
  {
    public static implicit operator StylesRoot(RecipeFixtures.CivilDocument document) => new(document);
    public List<ObjectId> SurfaceStyles => Document.SurfaceStyles;
    public List<ObjectId> CodeSetStyles => Document.CodeSetStyles;
    public List<ObjectId> ProfileViewStyles => Document.ProfileViewStyles;
  }
  public sealed class LabelStylesRoot
  {
    public LabelStylesRoot PointLabelStyles => this;
    public List<ObjectId> LabelStyles { get; } = new();
  }
}

namespace RecipeFixtures
{
  public enum LineWeight { ByLayer = -1, LineWeight025 = 25, LineWeight050 = 50 }
  public class SymbolTable : DbObject, IEnumerable<ObjectId>
  {
    public List<ObjectId> Records { get; } = new();
    public IEnumerator<ObjectId> GetEnumerator() => Records.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
  }
  public class SymbolTableRecord : DbObject
  {
    public bool IsDependent { get; set; }
    public bool Annotative => false;
  }
  public sealed class LayerTableRecord : SymbolTableRecord
  {
    public Color Color { get; set; } = new(ColorMethod.ByAci, 7);
    public ObjectId LinetypeObjectId { get; set; }
    public LineWeight LineWeight { get; set; } = LineWeight.ByLayer;
    public bool IsPlottable { get; set; } = true;
    public (bool IsByAlpha, byte Alpha) Transparency => default;
    public string Description { get; set; } = "";
    public string PlotStyleName => "Normal";
    public bool IsOff { get; set; }
    public bool IsFrozen { get; set; }
    public bool IsLocked { get; set; }
  }
  public sealed class TextStyleTableRecord : SymbolTableRecord
  {
    public (string TypeFace, bool Bold, bool Italic) Font { get; set; } = ("", false, false);
    public string FileName { get; set; } = "txt.shx";
    public bool IsShapeFile { get; set; }
    public string BigFontFileName => "";
    public double TextSize { get; set; }
    public double XScale { get; set; } = 1;
    public double ObliquingAngle => 0;
  }
  public sealed class LinetypeTableRecord : SymbolTableRecord
  {
    public int NumDashes { get; set; }
    public double PatternLength { get; set; }
    public bool IsScaledToFit => false;
    public (double Length, ObjectId Style, int Shape, string Text)[] Pattern { get; set; } = { (1, default, 0, "") };
    public double DashLengthAt(int index) => Pattern[index].Length;
    public ObjectId ShapeStyleAt(int index) => Pattern[index].Style;
    public int ShapeNumberAt(int index) => Embedded(index).Shape;
    public string TextAt(int index) => Embedded(index).Shape == 0 ? Pattern[index].Text : throw new InvalidOperationException("a shape has no text");
    public double ShapeScaleAt(int index) => Embedded(index).Shape + 0.5;
    public double ShapeRotationAt(int index) => 0;
    public bool ShapeIsUcsOrientedAt(int index) => false;
    public bool ShapeIsUprightAt(int index) => true;
    public (double X, double Y) ShapeOffsetAt(int index) => (-0.05, 0);
    private (double Length, ObjectId Style, int Shape, string Text) Embedded(int index) =>
      Pattern[index].Style.IsNull ? throw new InvalidOperationException("a plain dash") : Pattern[index];
  }
  public sealed class DimStyleTableRecord : SymbolTableRecord
  {
    public double Dimscale { get; set; } = 1;
    public readonly double Dimtxt = 2.5, Dimasz = 2.5, Dimgap = 1, Dimexe = 1, Dimexo = 1, Dimlfac = 1, Dimrnd = 0;
    public readonly ObjectId Dimtxsty, Dimblk;
    public readonly int Dimdec = 2, Dimlunit = 2, Dimtad = 1;
    public readonly char Dimdsep = ',';
    public readonly string Dimpost = "";
    public readonly Color Dimclrd = new(ColorMethod.ByLayer), Dimclre = new(ColorMethod.ByLayer), Dimclrt = new(ColorMethod.ByLayer);
  }
  public sealed class BlockTableRecord : SymbolTable
  {
    public bool IsLayout { get; set; } = true;
    public bool IsFromExternalReference { get; init; }
    public bool IsFromOverlayReference => false;
    public bool IsResolved { get; init; } = true;
    public XrefStatus XrefStatus { get; set; } = XrefStatus.Resolved;
  }
  public enum XrefStatus { NotAnXref, Resolved, Unloaded, Unreferenced, FileNotFound, Unresolved }
  public sealed partial class Database
  {
    private ObjectId Table(string name) => Objects.First(o => o.Value is SymbolTable && o.Value.Name == name).Key;
    public ObjectId LayerTableId => Table("layers");
    public ObjectId TextStyleTableId => Table("text");
    public ObjectId DimStyleTableId => Table("dim");
    public ObjectId LinetypeTableId => Table("linetypes");
    public ObjectId BlockTableId => Table("blocks");
    public bool PlotStyleMode => true;
    public int Insunits => 6;
    public double Ltscale => 1;
  }
  public enum SettingsObjectLayerType { Alignment, Surface, Corridor }
  public sealed record ObjectLayer(string LayerName, string Modifier = "None", string ModifierValue = "");
  public sealed partial class CivilDocument
  {
    internal static CivilDocument? Saved;
    public static CivilDocument GetCivilDocument(Database side) => Saved!;
    public LabelStylesRoot LabelStyles { get; } = new();
    public Dictionary<SettingsObjectLayerType, ObjectLayer> ObjectLayers { get; } = new();
    public CivilDocument ObjectLayerSettings => this;
    public ObjectLayer GetObjectLayerSetting(SettingsObjectLayerType type) => ObjectLayers[type];
    public double DrawingScale { get; set; } = 500;
    public string AngularUnits => "Degree";
  }

  internal static partial class Cases
  {
    private static void TemplateComparison(Recipes recipes)
    {
      // The other styles repeat the same calls on other types. The metadata compilation checks those.
      var model = recipes.Create("drawing/compare_with_template", shorten: body =>
      {
        // A Windows checkout has CRLF.
        body = body.ReplaceLineEndings("\n");
        body = Regex.Replace(body, @"        case Autodesk\.Civil\.DatabaseServices\.Styles\.(?!SurfaceStyle|ProfileViewStyle)\w+Style s:[\s\S]*?break;\n", "");
        return Regex.Replace(body, @"\(""(?!(?:surface|codeSet|profileView|label\.point)"")[\w.]+"", r => [\w.]+\),?", "")
          .Replace(".CodeSetStyles)\n", ".CodeSetStyles)");
      });
      var template = new Database { Filename = typeof(Model).Assembly.Location };
      var file = Path.ChangeExtension(Path.GetTempFileName(), ".dwt");
      File.WriteAllText(file, "");
      template.Filename = file;
      CivilDocument.Saved = new CivilDocument();
      Database.Saved = template;

      long serial = 100;
      T Put<T>(Database db, ICollection<ObjectId> owner, T item) where T : DbObject
      {
        owner.Add(db.Add(serial++, item));
        return item;
      }
      SymbolTable NewTable(Database db, string name)
      {
        var table = new SymbolTable { Name = name };
        db.Add(serial++, table);
        return table;
      }
      var tables = new Dictionary<(bool Own, string Name), SymbolTable>();
      foreach (var own in new[] { true, false })
        foreach (var name in new[] { "layers", "text", "dim", "linetypes", "blocks" })
          tables[(own, name)] = NewTable(own ? model.Database : template, name);
      LayerTableRecord Layer(bool own, string name) => Put(own ? model.Database : template, tables[(own, "layers")].Records, new LayerTableRecord { Name = name });

      try
      {
        var input = model.Inputs;
        Check(!(bool)model.Read()["success"]!, "template path is required");
        input["templatePath"] = file + ".missing.dwt";
        Check(((string?)model.Read()["error"])!.Contains("not found"), "missing template");
        input["templatePath"] = file;
        input["families"] = new[] { "surfce" };
        Check((string?)model.Read()["unknown"]![0] == "surfce", "unknown family rejected");
        input.Remove("families");

        Layer(true, "0"); Layer(false, "0");
        Layer(true, "U-TERV").Color = new(ColorMethod.ByAci, 1);
        Layer(false, "u-terv").Color = new(ColorMethod.ByColor, 0, 255, 10, 0);
        Layer(true, "Own"); Layer(true, "Unused"); Layer(false, "Missing");
        Layer(true, "base|U-TERV").IsDependent = true;
        var frozen = Layer(true, "Frozen"); Layer(false, "Frozen"); frozen.IsFrozen = true;
        foreach (var own in new[] { true, false })
          foreach (var type in new[] { SettingsObjectLayerType.Alignment, SettingsObjectLayerType.Surface, SettingsObjectLayerType.Corridor })
            (own ? model.CivilDoc : CivilDocument.Saved).ObjectLayers[type] = new("C-" + type);
        input["parts"] = new[] { "layers" };
        var space = Put(model.Database, tables[(true, "blocks")].Records, new BlockTableRecord());
        Put(model.Database, space.Records, new Autodesk.AutoCAD.DatabaseServices.Entity { Layer = "Own" });
        Put(model.Database, space.Records, new Autodesk.AutoCAD.DatabaseServices.Entity { Layer = "OWN" });
        var symbol = Put(model.Database, tables[(true, "blocks")].Records, new BlockTableRecord { IsLayout = false });
        Put(model.Database, symbol.Records, new Autodesk.AutoCAD.DatabaseServices.Entity { Layer = "Unused" });
        var layers = model.Read();
        var rows = layers["rows"]!.AsArray();
        Check((string?)layers["status"] == "differences" && (int?)layers["findingTotal"] == 4 &&
          (int?)layers["totals"]!["extra"] == 2 && (int?)layers["totals"]!["missing"] == 1, "layer totals without xref layers");
        Check((string?)rows[0]!["name"] == "U-TERV" && (int?)rows[0]!["differenceCount"] == 1 &&
          (string?)rows[0]!["differences"]![0]!["setting"] == "color" && (string?)rows[0]!["differences"]![0]!["drawing"] == "ACI 1" &&
          (string?)rows[0]!["differences"]![0]!["template"] == "RGB 255,10,0", "layer names ignore case, both colors are shown");
        Check((string?)rows[1]!["name"] == "Own" && (int?)rows[1]!["objects"] == 2 && (int?)rows[2]!["objects"] == 0 &&
          rows[3]!["objects"] == null && (string?)rows[3]!["kind"] == "missing", "objects counted on extra layers only");
        input["scanLimit"] = 1;
        var cut = model.Read();
        Check(!(bool)cut["layerUse"]!["complete"]! && (int?)cut["rows"]![1]!["objects"] == 1 && cut["rows"]![2]!["objects"] == null,
          "a cut count does not call a layer empty");
        input.Remove("scanLimit");
        input["compareLayerState"] = true;
        Check((int?)model.Read()["totals"]!["different"] == 2, "layer state is optional");
        input.Remove("compareLayerState");
        var civil = CivilDocument.Saved;
        CivilDocument.Saved = null;
        Check((bool)model.Read()["success"]!, "layers of a plain AutoCAD template");
        input["parts"] = new[] { "layers", "civilStyles" };
        Check(((string?)model.Read()["error"])!.Contains("no Civil 3D data"), "styles need a Civil 3D template");
        input["parts"] = new[] { "layers" };
        CivilDocument.Saved = civil;
        input["excludeNames"] = "own|un*";
        input["kinds"] = new[] { "extra", "missing" };
        input["limit"] = 1;
        var page = model.Read();
        Check((int?)page["findingTotal"] == 1 && (int?)page["totals"]!["different"] == 1 && page["nextRowOffset"] == null, "name patterns and kinds");
        input["nameFilter"] = "?";
        input.Remove("excludeNames");
        Check((string?)model.Read()["status"] == "matches", "wildcards");
        foreach (var key in new[] { "nameFilter", "kinds", "limit" }) input.Remove(key);

        // Civil styles, a component that a style lacks, and a style missing from one side.
        SurfaceStyle Surface(bool own, string name) => own ? Put(model.Database, model.CivilDoc.SurfaceStyles, new SurfaceStyle { Name = name })
          : Put(template, CivilDocument.Saved!.SurfaceStyles, new SurfaceStyle { Name = name });
        input["parts"] = new[] { "civilStyles" };
        Surface(true, "Terep"); Surface(false, "terep");
        var changed = Surface(true, "Terv"); Surface(false, "Terv");
        changed.Plan[SurfaceDisplayStyleType.MajorContour].Layer = "C-TOPO";
        changed.Plan[SurfaceDisplayStyleType.Points] = new() { Visible = false };
        changed.MinorContourInterval = 0.1;
        Put(model.Database, model.CivilDoc.CodeSetStyles, new CodeSetStyle { Name = "Codes" });
        Put(template, CivilDocument.Saved.CodeSetStyles, new CodeSetStyle { Name = "Codes" });
        var styles = model.Read();
        var terv = styles["rows"]![0]!;
        Check((string?)terv["family"] == "surface" && (int?)terv["differenceCount"] == 3 &&
          ((string?)terv["differences"]![1]!["drawing"])!.Contains("layer C-TOPO") && terv["differences"]![2]!["template"] == null,
          "display components and intervals");
        Check((int?)styles["totals"]!["extra"] == 1 && (int?)styles["totals"]!["missing"] == 1 && (int?)styles["totals"]!["different"] == 1 &&
          styles["summary"]!.AsArray().Count == 2, "Civil style names are exact");
        input["compareContents"] = false;
        Check((int?)model.Read()["totals"]!["different"] == 0, "names only");
        input.Remove("compareContents");
        CivilDocument.Saved.SurfaceStyles.Add(ObjectId.Null);
        var partial = model.Read();
        Check((string?)partial["status"] == "partial" && (int?)partial["unreadable"]!["template:surface"] == 1, "unreadable template style is reported");
        Check(partial["notCompared"] == null, "nothing is left out without a profile view style");
        var hatch = Put(model.Database, model.CivilDoc.ProfileViewStyles, new ProfileViewStyle { Name = "Old" });
        Put(template, CivilDocument.Saved.ProfileViewStyles, new ProfileViewStyle { Name = "Old" });
        hatch.Hatch.Visible = false;
        input["families"] = new[] { "profileView" };
        var views = model.Read();
        Check((int?)views["findingTotal"] == 1 && (string?)views["rows"]![0]!["differences"]![0]!["setting"] == "plan.ProfileHatch" && (string?)views["notCompared"]![0] == "profileView plan.GridAtHGP",
          "the grid at geometry points is never read, the components after it are");
        model.CivilDoc.ProfileViewStyles.Clear();
        CivilDocument.Saved.ProfileViewStyles.Clear();
        input["families"] = new[] { "codeSet" };
        Check((string?)model.Read()["status"] == "matches", "families limit the reading");
        input.Remove("families");

        // Label styles with a child and a changed text.
        LabelStyle Label(bool own, ICollection<ObjectId> owner, string name, string text)
        {
          var db = own ? model.Database : template;
          var style = Put(db, owner, new LabelStyle { Name = name });
          Put(db, style.Texts, new LabelStyleTextComponent { Name = "Pont", Contents = new(text) });
          Put(db, style.Texts, new LabelStyleBlockComponent { Name = "Jel" });
          return style;
        }
        input["parts"] = new[] { "labelStyles" };
        var ownParent = Label(true, model.CivilDoc.LabelStyles.LabelStyles, "Pontok", "<[Name]>");
        var otherParent = Label(false, CivilDocument.Saved.LabelStyles.LabelStyles, "Pontok", "<[Name]>");
        Label(true, ownParent.Children, "Magasság", "<[Elev(P2)]>");
        Label(false, otherParent.Children, "Magasság", "<[Elev(P3)]>");
        var labels = model.Read();
        Check((int?)labels["findingTotal"] == 1 && (string?)labels["rows"]![0]!["name"] == "Pontok > Magasság" &&
          (string?)labels["rows"]![0]!["differences"]![0]!["setting"] == "text.Pont.contents" &&
          (string?)labels["rows"]![0]!["differences"]![0]!["template"] == "<[Elev(P3)]>", "child label text");
        Check((string?)labels["notCompared"]![0] == "name of the block in label styles", "a block name is never read");

        // Object layers, units and the remaining tables.
        model.CivilDoc.ObjectLayers[SettingsObjectLayerType.Surface] = new("0", "Suffix", "-*");
        CivilDocument.Saved.DrawingScale = 1000;
        // The same names in another case are no difference.
        CivilDocument.Saved.ObjectLayers[SettingsObjectLayerType.Corridor] = new("c-corridor");
        Put(model.Database, tables[(true, "text")].Records, new TextStyleTableRecord { Name = "Small", FileName = "TXT.SHX" });
        Put(template, tables[(false, "text")].Records, new TextStyleTableRecord { Name = "Small", FileName = "txt.shx" });
        Put(model.Database, tables[(true, "text")].Records, new TextStyleTableRecord { Name = "Felirat", Font = ("Arial", false, true) });
        Put(template, tables[(false, "text")].Records, new TextStyleTableRecord { Name = "Felirat" });
        Put(template, tables[(false, "text")].Records, new TextStyleTableRecord { Name = "" });
        Put(model.Database, tables[(true, "dim")].Records, new DimStyleTableRecord { Name = "M500", Dimscale = 0.5 });
        Put(template, tables[(false, "dim")].Records, new DimStyleTableRecord { Name = "M500" });
        Put(model.Database, tables[(true, "linetypes")].Records, new LinetypeTableRecord { Name = "AXIS", NumDashes = 1, PatternLength = 10 });
        Put(template, tables[(false, "linetypes")].Records, new LinetypeTableRecord { Name = "AXIS", NumDashes = 1, PatternLength = 10 });
        // The same number of dashes and the same length, with other dashes, another text and another shape.
        void Linetype(bool own, string name, params (double, ObjectId, int, string)[] pattern) => Put(own ? model.Database : template,
          tables[(own, "linetypes")].Records, new LinetypeTableRecord { Name = name, NumDashes = pattern.Length, PatternLength = 1, Pattern = pattern });
        var (ownStyle, otherStyle, ownShapes, otherShapes) = (Style(true, "Gas"), Style(false, "GAS"), Style(true, "", @"C:\fonts\lt.shx"), Style(false, "", "LT.SHX"));
        ObjectId Style(bool own, string name, string? shapes = null) => Put(own ? model.Database : template, tables[(own, "text")].Records,
          new TextStyleTableRecord { Name = name, FileName = shapes ?? "txt.shx", IsShapeFile = shapes != null }).ObjectId;
        foreach (var own in new[] { true, false })
        {
          Linetype(own, "DASH", (own ? 0.75 : 0.5, default, 0, ""), (own ? -0.25 : -0.5, default, 0, ""));
          Linetype(own, "GAS", (0.5, default, 0, ""), (-0.5, own ? ownStyle : otherStyle, 0, own ? "GAS" : "G"));
          Linetype(own, "FENCE", (0.5, default, 0, ""), (-0.5, own ? ownShapes : otherShapes, own ? 132 : 133, ""));
          Linetype(own, "BUSH", (0.5, default, 0, ""), (-0.5, own ? ownShapes : otherShapes, 132, ""));
        }
        input["parts"] = new[] { "linetypes" };
        var lines = model.Read();
        Check((int?)lines["unreadable"]?.AsObject().Count is null or 0, "every dash is read: " + lines["unreadable"]?.ToJsonString());
        Check(string.Join("; ", lines["rows"]!.AsArray().Select(r => (string?)r!["name"] + ": " + string.Join(",", r!["differences"]!.AsArray()
            .Select(d => (string?)d!["setting"] + " " + (string?)d!["drawing"] + " / " + (string?)d!["template"]))))
          == "DASH: pattern 0.75, -0.25 / 0.5, -0.5; "
          + "FENCE: pattern 0.5, -0.5 [shape 132, lt.shx, scale 132.5, rotation 0 upright, offset -0.05 0] / 0.5, -0.5 [shape 133, lt.shx, scale 133.5, rotation 0 upright, offset -0.05 0]; "
          + "GAS: pattern 0.5, -0.5 [text GAS, GAS, scale 0.5, rotation 0 upright, offset -0.05 0] / 0.5, -0.5 [text G, GAS, scale 0.5, rotation 0 upright, offset -0.05 0]",
          "linetype patterns: " + lines["rows"]!.ToJsonString());
        foreach (var name in new[] { "DASH", "GAS", "FENCE" }) foreach (var own in new[] { true, false })
          tables[(own, "linetypes")].Records.Remove(tables[(own, "linetypes")].Records.First(id => (own ? model.Database : template).Objects[id] is LinetypeTableRecord l && l.Name == name));
        input["parts"] = new[] { "textStyles", "dimensionStyles", "linetypes", "objectLayers", "units" };
        var rest = model.Read();
        var found = rest["rows"]!.AsArray().Select(r => (string?)r!["family"] + ":" + (string?)r!["name"] + ":" +
          string.Join(",", r!["differences"]!.AsArray().Select(d => (string?)d!["drawing"] + "/" + (string?)d!["template"]))).ToArray();
        Check(found.SequenceEqual(new[] { "textStyles:Felirat:Arial italic/txt.shx", "dimensionStyles:M500:0.5/1",
          "objectLayers:Surface:0/C-Surface,Suffix -*/None", "units:drawing:500/1000" }), "other tables and settings: " + string.Join(" ", found));
        input["parts"] = new[] { "units" };
        model.CivilDoc.ImperialToMetricConversion = ImperialToMetricConversionType.UsSurveyFoot;
        string Units() => model.Read()["rows"]![0]!["differences"]!.ToJsonString();
        Check(!Units().Contains("foot"), "a metric drawing has no foot");
        var (ownUnits, otherUnits) = (model.CivilDoc.DrawingUnits, CivilDocument.Saved.DrawingUnits);
        model.CivilDoc.DrawingUnits = CivilDocument.Saved.DrawingUnits = DrawingUnitType.Feet;
        Check(Units().Contains("\"foot\"") && Units().Contains("UsSurveyFoot"), "international and survey foot: " + Units());
        (model.CivilDoc.DrawingUnits, CivilDocument.Saved.DrawingUnits) = (ownUnits, otherUnits);
        input.Remove("parts");
        Check((int?)model.Read()["findingTotal"] == 12, "all parts by default");
        Check(model.Transaction.WriteOpens == 0, "nothing opened for write");
      }
      finally
      {
        Database.Saved = null;
        CivilDocument.Saved = null;
        File.Delete(file);
      }
      Console.WriteLine("PASS template comparison of layers, symbol tables, Civil and label styles, object layers and units");
    }
  }
}
