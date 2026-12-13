using Autodesk.Civil.DatabaseServices.Styles;
using Autodesk.Civil.Settings;

namespace Autodesk.Civil.Settings
{
  public enum DrawingUnitType { Meters, Feet }
  public enum ImperialToMetricConversionType { InternationalFoot, UsSurveyFoot }
}

namespace Autodesk.Civil.DatabaseServices.Styles
{
  public sealed class BandStyle(double height) : RecipeFixtures.DbObject
  {
    public double BandHeight => height;
  }

  public sealed class SectionViewStyle : RecipeFixtures.DbObject
  {
    public SectionViewStyle GraphStyle => this;
    public double VerticalExaggeration => 1.0;
  }
}

namespace RecipeFixtures
{
  public enum PlotPaperUnit { Inches, Millimeters, Pixels }
  public enum StdScaleType { StdScale1To1, ScaleToFit }
  public sealed record Layout(string LayoutName, PlotPaperUnit PlotPaperUnits, double Width, double Height, double CustomScale,
    double Numerator = 1, double Denominator = 1, StdScaleType StdScaleType = StdScaleType.StdScale1To1)
  {
    public bool UseStandardScale => true;
    public Layout CustomPrintScale => this;
    public Viewport[]? Windows { get; init; }
    public ObjectId[] GetViewports() => Windows?.Select(v => v.ObjectId).ToArray() ?? new ObjectId[] { new(new(1)), new(new(2)) };
    public Viewport Read(ObjectId id) => Windows?.Single(v => v.ObjectId == id)
      ?? (id.Handle.Value == 2 ? new Viewport(2, Width, Height, CustomScale) : throw new InvalidOperationException("Paper viewport"));
  }
  public sealed class Viewport : DbObject
  {
    public Viewport(long id, double width, double height, double scale, bool clip = false)
    {
      Handle = new Handle(id);
      Width = width; Height = height; CustomScale = scale; NonRectClipOn = clip;
    }
    public double Width { get; }
    public double Height { get; }
    public double CustomScale { get; }
    public bool NonRectClipOn { get; }
    public string Layer => "V";
  }

  public sealed record SectionViewBandItem(ObjectId BandStyleId, double Gap);
  public sealed record Extents3d(Point3d MinPoint, Point3d MaxPoint);
  public sealed class SheetView : DbObject
  {
    public ObjectId StyleId { get; set; }
    public Point3d Location => new(10, 2, 0);
    public double OffsetLeft => -5;
    public double OffsetRight => 5;
    public double ElevationMin => 0;
    public double ElevationMax => 17;
    public SheetView Bands => this;
    public List<SectionViewBandItem> Bottom = new(), Top = new();
    public List<SectionViewBandItem> GetBottomBandItems() => Bottom;
    public List<SectionViewBandItem> GetTopBandItems() => Top;
  }

  internal static partial class Cases
  {
    // Execute the actual conversion and plan/fit blocks with known viewports, replacing native
    // object discovery and creation. No plot driver, DWG/drawing settings or template is loaded.
    private static void SectionSheets(Recipes recipes)
    {
      static string Slice(string source, string start, string end)
      {
        source = source.ReplaceLineEndings("\n");
        var i = source.IndexOf(start, StringComparison.Ordinal);
        var j = source.IndexOf(end, i, StringComparison.Ordinal);
        return source[i..j];
      }
      const string nameInputs = """
        var alignment = Input("axis", new Alignment());
        var parentAlignment = alignment;
        var nameIntegerDigits = 3;
        var nameDecimals = 2;
        var useCivilStationText = Input("civil", false);
        var stationValue = Input("value", 14.125);
        """;
      foreach (var (recipe, end) in new[] {
          ("sections/create_sample_lines", "// Requested stations"),
          ("sections/create_section_view_group", "var plannedNames =") })
      {
        var names = recipes.Create(recipe, code => nameInputs + "\n" + Slice(code, "string FormatStation(", end)
          + "return new { text = FormatStation(stationValue) };");
        Check((string?)names.Read()["text"] == "014.12", "default station text remains invariant");
        names.Inputs["civil"] = true;
        var alignment = new Autodesk.Civil.DatabaseServices.Alignment { StationText = s => "PK 0+014,13" };
        names.Inputs["axis"] = alignment;
        Check((string?)names.Read()["text"] == "PK 0+014,13", "use native punctuation verbatim");
        alignment.StationText = s => throw new InvalidOperationException();
        Check(names.Read()["text"] == null, "unreadable display does not silently select numeric formatting");
      }
      var rename = recipes.Create("sections/rename_sample_lines_by_station", code => nameInputs + "\n" + """
        var nameFormat = Input("format", "{km}+{m}");
        var usesKmParts = nameFormat.Contains("{km}");
        var placeholders = nameFormat.Contains("{station}") ? new[] { "station" } : Array.Empty<string>();
        """ + "\n" + Slice(code, "var stationToMetres =", "// Distance in plan") + "return new { text = BuildName(stationValue) };");
      rename.Inputs["value"] = 999.999;
      Check((string?)rename.Read()["text"] == "1+000.00", "round before kilometre boundary split");
      rename.CivilDoc.DrawingUnits = DrawingUnitType.Feet;
      rename.Inputs["value"] = 100000.0;
      Check((string?)rename.Read()["text"] == "30+480.00", "international foot to kilometre name");
      rename.CivilDoc.ImperialToMetricConversion = ImperialToMetricConversionType.UsSurveyFoot;
      Check((string?)rename.Read()["text"] == "30+480.06", "survey foot to kilometre name");
      rename.Inputs["civil"] = true;
      rename.Inputs["format"] = "路-{station}";
      rename.Inputs["axis"] = new Autodesk.Civil.DatabaseServices.Alignment { StationText = s => "1000+00,0" };
      Check((string?)rename.Read()["text"] == "路-1000+00,0", "foot-based native station formatting");

      static string Units(string code) => """
        var paperMmPerUnit = Input("paperMmPerUnit", double.NaN);
        var bandMmPerUnit = Input("bandMmPerUnit", double.NaN);
        var layouts = Input("layouts", Array.Empty<Layout>());
        var checkViewportHandle = Input("checkViewportHandle", "");
        """ + "\n" + Slice(code, "double? PaperMm(", "if (!double.IsFinite(modelMm))");
      var plan = recipes.Create("sections/plan_section_sheet_fit", code => Units(code) + """
        var referenceSourceHandle = "10";
        var sectionViewStyleName = "断面";
        var bandSetStyleName = "A";
        var layoutNames = "";
        var missingSections = new List<object>();
        if (Input("missing", false)) missingSections.Add(new object());
        var widthStep = 1.0;
        var heightStep = 0.1;
        var clearance = 0.5;
        var topClearance = 0.5;
        var reservedHeightMm = 10.0;
        var verticalExaggeration = 1.0;
        var bandsPaperMm = 0.01 * (bandMm ?? 0);
        var lines = new[] { (name:"K", station:100d, width:10d, low:100d, high:110d, left:5d, right:5d) }.ToList();
        """ + "\n" + Slice(code, "var wanted =", "try\n") + """
        foreach (var layout in layouts)
        {
            var selection = CheckViewport(layout, layout.Read);
            var modelViewport = selection.model;
            if (modelViewport == null)
            {
                skipped.Add(new { selection.reason, selection.choices });
                continue;
            }
        """ + "\n" + Slice(code, "var mm = LayoutMm(layout);", "tr.Commit();") +
        Slice(code, "var unknownLayouts =", "return new {\n    success = true,") +
        "return new { success = true, modelMm, bandMm, recommended, skipped, sheets = ordered.Select(p => p.plan).ToList() };");
      var metric = new Layout("毫米", PlotPaperUnit.Millimeters, 300, 200, 10);
      var inches = new Layout("Inch", PlotPaperUnit.Inches, 300 / 25.4, 200 / 25.4, 10 / 25.4);
      var pixel = metric with { PlotPaperUnits = PlotPaperUnit.Pixels, LayoutName = "Raster" };
      var scaled = metric with { LayoutName = "Scaled", Denominator = 2 };
      var fitted = metric with { LayoutName = "Fit", StdScaleType = StdScaleType.ScaleToFit };
      plan.Inputs["layouts"] = new[] { metric, inches, pixel, scaled, fitted };
      var sheets = plan.Read();
      Check(sheets["skipped"]!.AsArray().Count == 3 && sheets["sheets"]!.AsArray().Count == 2, "unknown plot setups separated");
      foreach (var row in sheets["sheets"]!.AsArray())
      {
        Check((string?)row!["scale"] == "1:100" && Math.Abs((double)row["modelViewport"]!["height"]! - 20) < 1e-10
          && Math.Abs((double)row["elevationHeight"]! - 18) < 1e-10 && (bool)row["fitsAll"]!,
          "same 300 x 200 mm viewport at 1:100 with 10 mm bands and 10 mm reserve");
      }
      var paper = new Viewport(1, 2000, 1000, 1);
      var section = new Viewport(0xB3, 300, 200, 10);
      var many = metric with { Windows = new[] { paper, new Viewport(0xA1, 600, 400, 5), section } };
      plan.Inputs["layouts"] = new[] { many };
      var candidates = plan.Read();
      Check(!(bool)candidates["success"]! && candidates["skipped"]![0]!["choices"]!.AsArray().Count == 2,
        "exclude paper and do not assume the largest viewport is the section window");
      plan.Inputs["checkViewportHandle"] = "1";
      Check(!(bool)plan.Read()["success"]!, "paper viewport cannot be selected");
      plan.Inputs["checkViewportHandle"] = "00b3";
      var checkedPlan = plan.Read()["recommended"]!;
      Check((string?)checkedPlan["createParams"]!["checkViewportHandle"] == "B3"
        && (string?)checkedPlan["scale"] == "1:100", "explicitly check a smaller model viewport by handle");
      plan.Inputs.Remove("checkViewportHandle");
      plan.Inputs["layouts"] = new[] { metric with { Windows = new[] { paper, section, new Viewport(5, 300, 200, 10) } } };
      Check((int?)plan.Read()["recommended"]!["modelViewports"] == 2, "equivalent rectangular windows share dimensions");
      plan.Inputs["missing"] = true;
      Check(plan.Read()["recommended"] == null, "missing reference section prevents an all-clear");
      plan.Inputs.Remove("missing");
      plan.Inputs["layouts"] = new[] { metric with { Windows = new[] { paper, new Viewport(3, 300, 200, 10, true) } } };
      var clipped = plan.Read();
      Check(clipped["recommended"] == null && clipped["sheets"]![0]!["fitsAll"] == null, "clipped area is unknown");
      plan.Inputs["layouts"] = new[] { scaled };
      Check(!(bool)plan.Read()["success"]!, "unknown scale cannot recommend");
      plan.Inputs["paperMmPerUnit"] = 0.5;
      var calibrated = plan.Read();
      Check((string?)calibrated["recommended"]!["scale"] == "1:200" &&
        (double?)calibrated["recommended"]!["createParams"]!["paperMmPerUnit"] == 0.5, "calibration passed to placement");
      plan.Inputs.Clear();
      plan.CivilDoc.DrawingUnits = DrawingUnitType.Feet;
      plan.Inputs["layouts"] = new[] { inches with { CustomScale = 0.1 } };
      var feet = plan.Read();
      Check((string?)feet["recommended"]!["scale"] == "1:120" && feet["bandMm"] == null, "feet do not imply a band unit");
      plan.CivilDoc.ImperialToMetricConversion = ImperialToMetricConversionType.UsSurveyFoot;
      Check(Math.Abs((double)plan.Read()["modelMm"]! - 304.8006096012192) < 1e-10, "survey foot");

      var fit = recipes.Create("sections/create_section_view_group", code => Units(code) + """
        var layoutMm = LayoutMm(layouts.Single());
        var clippedViewport = Input("clipped", false);
        var l = layouts.Single();
        (double width, double height, double customScale)? sheetViewport = (l.Width, l.Height, l.CustomScale);
        var ordered = new[] { (view:Input("view", new SheetView()), line:1) };
        """ + "\n" + Slice(code, "object sheetFit = null;", "var frames =") + """
        var frames = new List<Extents3d> { new(new Point3d(-1, -1, 0), new Point3d(31, 21, 0)) };
        """ + "\n" + Slice(code, "double? BandDepth(", "return new {\n    success = true,") + "return sheetFit;");
      var view = new SheetView { Name = "Q", StyleId = fit.Database.Add(1, new SectionViewStyle()) };
      view.Bottom.Add(new(fit.Database.Add(2, new BandStyle(0.008)), 0.002));
      fit.Inputs["view"] = view;
      foreach (var layout in new[] { metric, inches })
      {
        fit.Inputs["layouts"] = new[] { layout };
        Check((bool)fit.Read()["fitsAll"]!, "bottom depth fits");
        view.Top.Add(new(fit.Database.Add(layout == metric ? 3 : 4, new BandStyle(0.014)), 0.001));
        var overflow = fit.Read();
        Check(!(bool)overflow["fitsAll"]! && Math.Abs((double)overflow["notFitting"]![0]!["overflow"]!["top"]! - 0.5) < 1e-10,
          "upper band extends outside viewport by 0.5 model units");
        view.Top.Clear();
      }
      fit.Inputs["clipped"] = true;
      Check(fit.Read()["fitsAll"] == null, "cannot prove fit in a clipped window");
      fit.Inputs.Remove("clipped");
      fit.Inputs["layouts"] = new[] { pixel };
      Check(fit.Read()["fitsAll"] == null, "unverified layout unit");
      fit.CivilDoc.DrawingUnits = DrawingUnitType.Feet;
      fit.Inputs["layouts"] = new[] { inches };
      Check(fit.Read()["fitsAll"] == null, "unverified band unit");
      fit.Inputs["bandMmPerUnit"] = 100.0;
      Check((bool)fit.Read()["fitsAll"]!, "explicit band calibration");
      view.Top.Add(new(ObjectId.Null, 0.0));
      Check(fit.Read()["fitsAll"] == null, "unreadable band");
      Console.WriteLine("PASS Civil station names, mixed paper units, model feet, known scales, calibration, viewport selection and upper/lower band coverage");
    }
  }
}
