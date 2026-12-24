---
name: compare_with_template
category: drawing
description: Compare the drawing's layers, text, dimension and line styles, Civil 3D styles, label styles, object layers and units with a template or reference DWG read from disk, and list what differs, what the template does not know and what is missing from the drawing
requires_write: false
aliases: ["stílusok és fóliák összevetése a sablonnal", "rajz ellenőrzése a sablonhoz képest", "eltérő fóliaszín vonalvastagság a sablontól", "sablonban nem szereplő fóliák és stílusok", "compare drawing layers and styles with a template", "layer standards check against a DWT", "find modified Civil 3D styles compared with the template"]
workflow_tags: ["style_check", "audit", "quality_control"]
tested_civil_version: "2025"
validation_summary: "Live 2025.2.6: a copy without difference and 173 planted changes among 3226 entries found exactly, in about 2 s; installed templates and 161 tutorial drawings compared. Office templates unverified live."
parameters:
  - name: templatePath
    type: string
    required: true
    description: Full path of the .dwt, .dwg or .dws file to compare with; it is read from disk and never opened in the editor
  - name: parts
    type: array
    required: false
    description: Any of layers, textStyles, dimensionStyles, linetypes, civilStyles, labelStyles, objectLayers and units (default all)
  - name: families
    type: array
    required: false
    description: Limit civilStyles and labelStyles to these family names as listed in the reply, such as surface, profileView or label.alignment.majorStation (default all)
  - name: nameFilter
    type: string
    required: false
    description: Name patterns separated by "|", with * and ? wildcards, case-insensitive; empty compares every name (default "")
  - name: excludeNames
    type: string
    required: false
    description: Name patterns separated by "|" to leave out, for example layers of a consultant (default "")
  - name: kinds
    type: array
    required: false
    description: Findings to list, any of different, extra (only in the drawing) and missing (only in the template); the counts cover all (default all)
  - name: compareContents
    type: bool
    required: false
    description: Compare the settings inside styles and layers too; false compares names only (default true)
  - name: compareLayerState
    type: bool
    required: false
    description: Also compare whether a layer is on, frozen and locked (default false)
  - name: countObjects
    type: bool
    required: false
    description: Count the objects of model space and the sheets on each layer that the template does not have (default true)
  - name: scanLimit
    type: int
    required: false
    description: Most objects read for that count, 1 to 2000000 (default 300000)
  - name: rowOffset
    type: int
    required: false
    description: Skip findings on unchanged inputs (default 0)
  - name: limit
    type: int
    required: false
    description: Findings to return, 1 to 500 (default 60)
---

## Code Template

```csharp
var templatePath = "";
var parts = new string[] { };
var families = new string[] { };
var nameFilter = "";
var excludeNames = "";
var kinds = new string[] { };
var compareContents = true;
var compareLayerState = false;
var countObjects = true;
var scanLimit = 300000;
var rowOffset = 0;
var limit = 60;

var culture = System.Globalization.CultureInfo.InvariantCulture;
var allParts = new[] { "layers", "textStyles", "dimensionStyles", "linetypes", "civilStyles", "labelStyles", "objectLayers", "units" };
var allKinds = new[] { "different", "extra", "missing" };
parts = parts == null || parts.Length == 0 ? allParts : parts;
kinds = kinds == null || kinds.Length == 0 ? allKinds : kinds;
families ??= new string[] { };
if (parts.Any(p => !allParts.Contains(p))) return new { success = false, error = "Unknown part.", available = allParts };
if (kinds.Any(k => !allKinds.Contains(k))) return new { success = false, error = "Use different, extra or missing in kinds." };
if (rowOffset < 0 || limit < 1 || limit > 500 || scanLimit < 1 || scanLimit > 2000000)
    return new { success = false, error = "Use a nonnegative rowOffset, a limit of 1..500 and a scanLimit of 1..2000000." };
var path = (templatePath ?? "").Trim();
if (path.Length == 0 || !System.IO.Path.IsPathRooted(path)
    || !new[] { ".dwt", ".dwg", ".dws" }.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant()))
    return new { success = false, error = "templatePath must be the full path of a .dwt, .dwg or .dws file." };
Func<string, bool> Patterns(string text, bool whenEmpty)
{
    var list = (text ?? "").Split('|').Select(p => p.Trim()).Where(p => p.Length > 0)
        .Select(p => new System.Text.RegularExpressions.Regex("^" + System.Text.RegularExpressions.Regex.Escape(p).Replace("\\*", ".*").Replace("\\?", ".") + "$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)).ToArray();
    return name => list.Length == 0 ? whenEmpty : list.Any(p => p.IsMatch(name));
}
var wanted = Patterns(nameFilter, true);
var unwanted = Patterns(excludeNames, false);
string Number(double value) => Math.Round(value, 9).ToString("R", culture);

// Host access starts here.
var file = new System.IO.FileInfo(path);
if (!file.Exists) return new { success = false, error = "The template file was not found.", templatePath = path };
if (string.Equals(file.FullName, Database.Filename, StringComparison.OrdinalIgnoreCase))
    return new { success = false, error = "templatePath is the drawing itself." };

string ColorText(Autodesk.AutoCAD.Colors.Color color) => color == null ? "none"
    : color.IsByLayer ? "ByLayer" : color.IsByBlock ? "ByBlock" : color.HasBookName ? color.BookName + "$" + color.ColorName
    : color.IsByAci ? "ACI " + color.ColorIndex.ToString(culture)
    : color.IsByColor ? "RGB " + color.Red.ToString(culture) + "," + color.Green.ToString(culture) + "," + color.Blue.ToString(culture)
    : color.ColorMethod.ToString();
string DisplayText(Autodesk.Civil.DatabaseServices.Styles.DisplayStyle display) => string.Join("; ", new[] {
    display.Visible ? "visible" : "hidden", "layer " + display.Layer, "color " + ColorText(display.Color),
    "linetype " + display.Linetype + " x" + Number(display.LinetypeScale), "lineweight " + display.Lineweight.ToString() });

// One read of a database: family, then name, then the settings as text.
var unreadable = new SortedDictionary<string, int>(StringComparer.Ordinal);
void Unread(string family) => unreadable[family] = unreadable.TryGetValue(family, out var seen) ? seen + 1 : 1;
var familyParts = new Dictionary<string, string>(StringComparer.Ordinal);

// Settings that hold the name of a layer, linetype, text style, block or font: compared without regard to case, as AutoCAD does.
var nameSettings = new HashSet<string>(StringComparer.Ordinal) { "linetype", "plotStyle", "font", "bigFont", "textStyle", "arrowBlock", "layer", "modifier" };

void Components<T>(SortedDictionary<string, string> values, string view, Func<T, Autodesk.Civil.DatabaseServices.Styles.DisplayStyle> get) where T : struct, Enum
{
    foreach (var type in Enum.GetValues<T>()) One(values, view + "." + type, () => get(type));
}
void One(SortedDictionary<string, string> values, string name, Func<Autodesk.Civil.DatabaseServices.Styles.DisplayStyle> get)
{
    nameSettings.Add(name);
    // A component that a style does not have throws in both files, so it is not a difference.
    try { var display = get(); if (display != null) values[name] = DisplayText(display); }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { }
}
void Setting(SortedDictionary<string, string> values, string name, Func<object> get)
{
    try
    {
        var value = get();
        values[name] = value is double number ? Number(number) : Convert.ToString(value, culture);
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { }
}

void StyleSettings(Autodesk.Civil.DatabaseServices.Styles.StyleBase style, SortedDictionary<string, string> v)
{
    switch (style)
    {
        case Autodesk.Civil.DatabaseServices.Styles.SurfaceStyle s:
            Components<Autodesk.Civil.DatabaseServices.Styles.SurfaceDisplayStyleType>(v, "plan", s.GetDisplayStylePlan);
            Components<Autodesk.Civil.DatabaseServices.Styles.SurfaceDisplayStyleType>(v, "model", s.GetDisplayStyleModel);
            One(v, "section", s.GetDisplayStyleSection);
            Setting(v, "contour.minorInterval", () => s.ContourStyle.MinorContourInterval);
            Setting(v, "contour.majorInterval", () => s.ContourStyle.MajorContourInterval);
            Setting(v, "contour.smooth", () => s.ContourStyle.SmoothContours);
            break;
        case Autodesk.Civil.DatabaseServices.Styles.AlignmentStyle s:
            Components<Autodesk.Civil.DatabaseServices.Styles.AlignmentDisplayStyleType>(v, "plan", s.GetDisplayStylePlan);
            Components<Autodesk.Civil.DatabaseServices.Styles.AlignmentDisplayStyleType>(v, "model", s.GetDisplayStyleModel);
            One(v, "section", s.GetDisplayStyleSection);
            break;
        case Autodesk.Civil.DatabaseServices.Styles.ProfileStyle s:
            Components<Autodesk.Civil.DatabaseServices.Styles.ProfileDisplayStyleProfileType>(v, "profile", s.GetDisplayStyleProfile);
            break;
        case Autodesk.Civil.DatabaseServices.Styles.ProfileViewStyle s:
            // A style older than this component comes without it, and reading it then ends Civil 3D; no error can be caught.
            foreach (var type in Enum.GetValues<Autodesk.Civil.DatabaseServices.Styles.ProfileViewDisplayStyleType>())
                if (type != Autodesk.Civil.DatabaseServices.Styles.ProfileViewDisplayStyleType.GridAtHGP) One(v, "plan." + type, () => s.GetDisplayStylePlan(type));
            Setting(v, "graph.verticalExaggeration", () => s.GraphStyle.VerticalExaggeration);
            Setting(v, "graph.verticalScale", () => s.GraphStyle.VerticalScale);
            Setting(v, "graph.direction", () => s.GraphStyle.Direction);
            break;
        case Autodesk.Civil.DatabaseServices.Styles.SectionViewStyle s:
            Components<Autodesk.Civil.DatabaseServices.Styles.SectionViewDisplayStyleType>(v, "plan", s.GetDisplayStylePlan);
            Setting(v, "graph.verticalExaggeration", () => s.GraphStyle.VerticalExaggeration);
            Setting(v, "graph.verticalScale", () => s.GraphStyle.VerticalScale);
            Setting(v, "graph.direction", () => s.GraphStyle.Direction);
            break;
        case Autodesk.Civil.DatabaseServices.Styles.SectionStyle s:
            Components<Autodesk.Civil.DatabaseServices.Styles.SectionDisplayStyleSectionType>(v, "section", s.GetDisplayStyleSection);
            break;
        case Autodesk.Civil.DatabaseServices.Styles.SampleLineStyle s:
            Components<Autodesk.Civil.DatabaseServices.Styles.SampleLineDisplayStyleType>(v, "plan", s.GetDisplayStylePlan);
            break;
        case Autodesk.Civil.DatabaseServices.Styles.CorridorStyle s:
            Components<Autodesk.Civil.DatabaseServices.Styles.CorridorDisplayStyleType>(v, "plan", s.GetDisplayStylePlan);
            Components<Autodesk.Civil.DatabaseServices.Styles.CorridorDisplayStyleType>(v, "model", s.GetDisplayStyleModel);
            break;
        case Autodesk.Civil.DatabaseServices.Styles.AssemblyStyle s:
            Components<Autodesk.Civil.AssemblyDisplayStyleType>(v, "plan", s.GetDisplayStylePlan);
            break;
        case Autodesk.Civil.DatabaseServices.Styles.FeatureLineStyle s:
            One(v, "plan", s.GetFeatureLineDisplayStylePlan);
            One(v, "model", s.GetFeatureLineDisplayStyleModel);
            Components<Autodesk.Civil.DatabaseServices.Styles.FeatureLineDisplayStyleProfileType>(v, "profile", s.GetDisplayStyleProfile);
            break;
        case Autodesk.Civil.DatabaseServices.Styles.LinkStyle s:
            One(v, "plan", s.GetDisplayStylePlan);
            One(v, "model", s.GetDisplayStyleModel);
            One(v, "section", s.GetDisplayStyleSection);
            break;
        case Autodesk.Civil.DatabaseServices.Styles.ShapeStyle s:
            Components<Autodesk.Civil.DatabaseServices.Styles.ShapeDisplayStyleType>(v, "plan", s.GetDisplayStylePlan);
            Components<Autodesk.Civil.DatabaseServices.Styles.ShapeDisplayStyleType>(v, "section", s.GetDisplayStyleSection);
            break;
        case Autodesk.Civil.DatabaseServices.Styles.PointStyle s:
            Components<Autodesk.Civil.DatabaseServices.Styles.PointDisplayStyleType>(v, "plan", s.GetDisplayStylePlan);
            Components<Autodesk.Civil.DatabaseServices.Styles.PointDisplayStyleType>(v, "model", s.GetDisplayStyleModel);
            break;
        case Autodesk.Civil.DatabaseServices.Styles.MarkerStyle s:
            One(v, "plan", s.GetMarkerDisplayStylePlan);
            One(v, "profile", s.GetMarkerDisplayStyleProfile);
            One(v, "section", s.GetMarkerDisplayStyleSection);
            break;
        case Autodesk.Civil.DatabaseServices.Styles.PipeStyle s:
            Components<Autodesk.Civil.DatabaseServices.Styles.PipeDisplayStylePlanType>(v, "plan", s.GetDisplayStylePlan);
            Components<Autodesk.Civil.DatabaseServices.Styles.PipeDisplayStyleProfileType>(v, "profile", s.GetDisplayStyleProfile);
            Components<Autodesk.Civil.DatabaseServices.Styles.PipeDisplayStyleSectionType>(v, "section", s.GetDisplayStyleSection);
            break;
        case Autodesk.Civil.DatabaseServices.Styles.StructureStyle s:
            Components<Autodesk.Civil.DatabaseServices.Styles.StructureDisplayStylePlanType>(v, "plan", s.GetDisplayStylePlan);
            Components<Autodesk.Civil.DatabaseServices.Styles.StructureDisplayStyleProfileType>(v, "profile", s.GetDisplayStyleProfile);
            Components<Autodesk.Civil.DatabaseServices.Styles.StructureDisplayStyleSectionType>(v, "section", s.GetDisplayStyleSection);
            break;
        case Autodesk.Civil.DatabaseServices.Styles.GroupPlotStyle s:
            Setting(v, "plotRule", () => s.PlotRule);
            Setting(v, "maximumInRow", () => s.MaximumInRow);
            Setting(v, "spaceColumn", () => s.SpaceColumn);
            Setting(v, "spaceRow", () => s.SpaceRow);
            Setting(v, "gapBetweenPages", () => s.GapBetweenPages);
            break;
    }
}

void LabelSettings(Autodesk.Civil.DatabaseServices.Styles.LabelStyle style, SortedDictionary<string, string> v, Transaction tr)
{
    Setting(v, "textStyle", () => style.Properties.Label.TextStyle.Value);
    Setting(v, "layer", () => style.Properties.Label.Layer.Value);
    Setting(v, "visible", () => style.Properties.Label.Visibility.Value);
    foreach (var type in Enum.GetValues<Autodesk.Civil.DatabaseServices.Styles.LabelStyleComponentType>())
    {
        ObjectIdCollection ids;
        try { if (!style.IsSupportedComponent(type)) continue; ids = style.GetComponents(type); }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { continue; }
        foreach (ObjectId id in ids)
        {
            var component = tr.GetObject(id, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Styles.LabelStyleComponent;
            if (component == null) continue;
            var key = type.ToString().ToLowerInvariant() + "." + component.Name;
            v[key] = "present";
            switch (component)
            {
                case Autodesk.Civil.DatabaseServices.Styles.LabelStyleTextComponent text:
                    Setting(v, key + ".contents", () => text.Text.Contents.Value);
                    Setting(v, key + ".height", () => text.Text.Height.Value);
                    Setting(v, key + ".color", () => ColorText(text.Text.Color.Value));
                    Setting(v, key + ".angle", () => text.Text.Angle.Value);
                    Setting(v, key + ".offset", () => Number(text.Text.XOffset.Value) + ", " + Number(text.Text.YOffset.Value));
                    Setting(v, key + ".visible", () => text.General.Visible.Value);
                    break;
                case Autodesk.Civil.DatabaseServices.Styles.LabelStyleLineComponent line:
                    Setting(v, key + ".color", () => ColorText(line.Line.Color.Value));
                    Setting(v, key + ".visible", () => line.General.Visible.Value);
                    break;
                case Autodesk.Civil.DatabaseServices.Styles.LabelStyleBlockComponent block:
                    // Not BlockName: where a component has no block, reading the name can end Civil 3D; no error can be caught.
                    Setting(v, key + ".height", () => block.Block.BlockHeight.Value);
                    Setting(v, key + ".color", () => ColorText(block.Block.Color.Value));
                    Setting(v, key + ".visible", () => block.General.Visible.Value);
                    break;
            }
        }
    }
}

// Civil style collections by family. Getters stay lazy: one unavailable family must not stop the rest.
var styleFamilies = new (string family, Func<Autodesk.Civil.DatabaseServices.Styles.StylesRoot, System.Collections.IEnumerable> get)[]
{
    ("alignment", r => r.AlignmentStyles), ("profile", r => r.ProfileStyles), ("profileView", r => r.ProfileViewStyles),
    ("profileViewBandSet", r => r.ProfileViewBandSetStyles), ("superelevationView", r => r.SuperelevationViewStyles),
    ("sampleLine", r => r.SampleLineStyles), ("section", r => r.SectionStyles), ("sectionView", r => r.SectionViewStyles),
    ("sectionViewBandSet", r => r.SectionViewBandSetStyles), ("groupPlot", r => r.GroupPlotStyles), ("sheet", r => r.SheetStyles),
    ("surface", r => r.SurfaceStyles), ("assembly", r => r.AssemblyStyles), ("corridor", r => r.CorridorStyles),
    ("codeSet", r => r.CodeSetStyles), ("link", r => r.LinkStyles), ("shape", r => r.ShapeStyles), ("featureLine", r => r.FeatureLineStyles),
    ("marker", r => r.MarkerStyles), ("point", r => r.PointStyles), ("slopePattern", r => r.SlopePatternStyles),
    ("grading", r => r.GradingStyles), ("parcel", r => r.ParcelStyles), ("pipe", r => r.PipeStyles), ("structure", r => r.StructureStyles),
    ("partsList", r => r.PartsListSet), ("quantityCriteria", r => r.QuantityTakeoffCriterias), ("massHaulLine", r => r.MassHaulLineStyles),
    ("massHaulView", r => r.MassHaulViewStyles), ("viewFrame", r => r.ViewFrameStyles), ("matchLine", r => r.MatchLineStyles),
    ("projection", r => r.ProjectionStyles), ("intersection", r => r.IntersectionStyles), ("catchment", r => r.CatchmentStyles),
    ("labelSet.alignment", r => r.LabelSetStyles.AlignmentLabelSetStyles), ("labelSet.profile", r => r.LabelSetStyles.ProfileLabelSetStyles),
    ("labelSet.section", r => r.LabelSetStyles.SectionLabelSetStyles),
    ("band.profileData", r => r.BandStyles.ProfileViewProfileDataBandStyles), ("band.verticalGeometry", r => r.BandStyles.ProfileViewVerticalGeometryBandStyles),
    ("band.horizontalGeometry", r => r.BandStyles.ProfileViewHorizontalGeometryBandStyles), ("band.superelevation", r => r.BandStyles.ProfileViewSuperElevationBandStyles),
    ("band.sectionalData", r => r.BandStyles.ProfileViewSectionalDataBandStyles), ("band.pipeNetwork", r => r.BandStyles.ProfileViewPipeNetworkBandStyles),
    ("band.sectionData", r => r.BandStyles.SectionViewSectionDataBandStyles), ("band.sectionSegments", r => r.BandStyles.SectionViewSegmentsBandStyles)
};
var labelFamilies = new (string family, Func<Autodesk.Civil.DatabaseServices.Styles.LabelStylesRoot, System.Collections.IEnumerable> get)[]
{
    ("label.alignment.majorStation", r => r.AlignmentLabelStyles.MajorStationLabelStyles), ("label.alignment.minorStation", r => r.AlignmentLabelStyles.MinorStationLabelStyles),
    ("label.alignment.geometryPoint", r => r.AlignmentLabelStyles.GeometryPointLabelStyles), ("label.alignment.stationOffset", r => r.AlignmentLabelStyles.StationOffsetLabelStyles),
    ("label.alignment.stationEquation", r => r.AlignmentLabelStyles.StationEquationLabelStyles), ("label.alignment.designSpeed", r => r.AlignmentLabelStyles.DesignSpeedLabelStyles),
    ("label.alignment.line", r => r.AlignmentLabelStyles.LineLabelStyles), ("label.alignment.curve", r => r.AlignmentLabelStyles.CurveLabelStyles),
    ("label.alignment.spiral", r => r.AlignmentLabelStyles.SpiralLabelStyles), ("label.alignment.tangentIntersection", r => r.AlignmentLabelStyles.TangentIntersectionLabelStyles),
    ("label.alignment.superelevation", r => r.AlignmentLabelStyles.SuperelevationCriticalPointsLabelStyles),
    ("label.profile.majorStation", r => r.ProfileLabelStyles.MajorStationLabelStyles), ("label.profile.minorStation", r => r.ProfileLabelStyles.MinorStationLabelStyles),
    ("label.profile.line", r => r.ProfileLabelStyles.LineLabelStyles), ("label.profile.curve", r => r.ProfileLabelStyles.CurveLabelStyles),
    ("label.profile.gradeBreak", r => r.ProfileLabelStyles.GradeBreakLabelStyles), ("label.profile.horizontalGeometry", r => r.ProfileLabelStyles.HorizontalGeometryPointLabelStyles),
    ("label.profileView.stationElevation", r => r.ProfileViewLabelStyles.StationElevationLabelStyles), ("label.profileView.depth", r => r.ProfileViewLabelStyles.DepthLabelStyles),
    ("label.section.majorOffset", r => r.SectionLabelStyles.MajorOffsetLabelStyles), ("label.section.minorOffset", r => r.SectionLabelStyles.MinorOffsetLabelStyles),
    ("label.section.gradeBreak", r => r.SectionLabelStyles.GradeBreakLabelStyles), ("label.section.segment", r => r.SectionLabelStyles.SegmentLabelStyles),
    ("label.section.corridorPoint", r => r.SectionLabelStyles.CorridorPointLabelStyles),
    ("label.sectionView.offsetElevation", r => r.SectionViewLabelStyles.OffsetElevationLabelStyles), ("label.sectionView.grade", r => r.SectionViewLabelStyles.GradeLabelStyles),
    ("label.sampleLine", r => r.SampleLineLabelStyles.LabelStyles),
    ("label.surface.contour", r => r.SurfaceLabelStyles.ContourLabelStyles), ("label.surface.slope", r => r.SurfaceLabelStyles.SlopeLabelStyles),
    ("label.surface.spotElevation", r => r.SurfaceLabelStyles.SpotElevationLabelStyles), ("label.surface.watershed", r => r.SurfaceLabelStyles.WatershedLabelStyles),
    ("label.point", r => r.PointLabelStyles.LabelStyles), ("label.pipe.planProfile", r => r.PipeLabelStyles.PlanProfileLabelStyles),
    ("label.pipe.crossSection", r => r.PipeLabelStyles.CrossSectionLabelStyles), ("label.structure", r => r.StructureLabelStyles.LabelStyles),
    ("label.general.note", r => r.GeneralNoteLabelStyles), ("label.general.line", r => r.GeneralLineLabelStyles), ("label.general.curve", r => r.GeneralCurveLabelStyles),
    ("label.general.marker", r => r.GeneralMarkerLabelStyles), ("label.general.link", r => r.GeneralLinkLabelStyles), ("label.general.shape", r => r.GeneralShapeLabelStyles),
    ("label.viewFrame", r => r.ViewFrameLabelStyles.LabelStyles), ("label.matchLine.left", r => r.MatchLineLabelStyles.LeftLabelStyles),
    ("label.matchLine.right", r => r.MatchLineLabelStyles.RightLabelStyles)
};
var knownFamilies = styleFamilies.Select(f => f.family).Concat(labelFamilies.Select(f => f.family)).ToArray();
var unknownFamilies = families.Where(f => !knownFamilies.Contains(f)).ToArray();
if (unknownFamilies.Length > 0) return new { success = false, error = "Unknown style family.", unknown = unknownFamilies, available = knownFamilies };

Dictionary<string, Dictionary<string, SortedDictionary<string, string>>> Read(Database db, CivilDocument doc, Transaction tr, string side)
{
    var result = new Dictionary<string, Dictionary<string, SortedDictionary<string, string>>>(StringComparer.Ordinal);
    Dictionary<string, SortedDictionary<string, string>> Family(string part, string family, bool symbolTable)
    {
        familyParts[family] = part;
        return result[family] = new Dictionary<string, SortedDictionary<string, string>>(symbolTable ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    }
    SortedDictionary<string, string> New() => new SortedDictionary<string, string>(StringComparer.Ordinal);
    string NameOf(ObjectId id) => id.IsNull ? "" : ((SymbolTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name;
    void Table(string part, ObjectId tableId, Action<SymbolTableRecord, SortedDictionary<string, string>> settings)
    {
        var family = Family(part, part, true);
        foreach (ObjectId id in (SymbolTable)tr.GetObject(tableId, OpenMode.ForRead))
        {
            try
            {
                var record = (SymbolTableRecord)tr.GetObject(id, OpenMode.ForRead);
                // Xref records belong to the other file. Text shapes have no name.
                if (record.IsDependent || record.Name.Length == 0 || !wanted(record.Name) || unwanted(record.Name)) continue;
                var values = New();
                if (compareContents) settings(record, values);
                family[record.Name] = values;
            }
            catch (System.Exception ex) when (ex is not OperationCanceledException) { Unread(side + ":" + part); }
        }
    }
    if (parts.Contains("layers"))
        Table("layers", db.LayerTableId, (record, v) =>
        {
            var layer = (LayerTableRecord)record;
            v["color"] = ColorText(layer.Color);
            v["linetype"] = NameOf(layer.LinetypeObjectId);
            v["lineweight"] = layer.LineWeight.ToString();
            v["plot"] = layer.IsPlottable ? "yes" : "no";
            v["transparency"] = layer.Transparency.IsByAlpha ? "alpha " + layer.Transparency.Alpha.ToString(culture) : "none";
            v["description"] = layer.Description ?? "";
            if (!db.PlotStyleMode) v["plotStyle"] = layer.PlotStyleName;
            if (compareLayerState) v["state"] = (layer.IsOff ? "off" : "on") + (layer.IsFrozen ? ", frozen" : "") + (layer.IsLocked ? ", locked" : "");
        });
    if (parts.Contains("textStyles"))
        Table("textStyles", db.TextStyleTableId, (record, v) =>
        {
            var style = (TextStyleTableRecord)record;
            v["font"] = string.IsNullOrEmpty(style.Font.TypeFace) ? style.FileName : style.Font.TypeFace + (style.Font.Bold ? " bold" : "") + (style.Font.Italic ? " italic" : "");
            v["bigFont"] = style.BigFontFileName ?? "";
            v["height"] = Number(style.TextSize);
            v["widthFactor"] = Number(style.XScale);
            v["oblique"] = Number(style.ObliquingAngle);
            v["annotative"] = style.Annotative.ToString();
        });
    if (parts.Contains("dimensionStyles"))
        Table("dimensionStyles", db.DimStyleTableId, (record, v) =>
        {
            var d = (DimStyleTableRecord)record;
            v["scale"] = Number(d.Dimscale); v["textHeight"] = Number(d.Dimtxt); v["arrowSize"] = Number(d.Dimasz);
            v["textStyle"] = NameOf(d.Dimtxsty); v["arrowBlock"] = NameOf(d.Dimblk); v["gap"] = Number(d.Dimgap);
            v["extension"] = Number(d.Dimexe); v["extensionOffset"] = Number(d.Dimexo); v["lengthFactor"] = Number(d.Dimlfac);
            v["decimals"] = d.Dimdec.ToString(culture); v["units"] = d.Dimlunit.ToString(culture); v["rounding"] = Number(d.Dimrnd);
            v["decimalSign"] = d.Dimdsep.ToString(); v["textPosition"] = d.Dimtad.ToString(culture); v["suffix"] = d.Dimpost ?? "";
            v["lineColor"] = ColorText(d.Dimclrd); v["extensionColor"] = ColorText(d.Dimclre); v["textColor"] = ColorText(d.Dimclrt);
            v["annotative"] = d.Annotative.ToString();
        });
    if (parts.Contains("linetypes"))
        Table("linetypes", db.LinetypeTableId, (record, v) =>
        {
            var linetype = (LinetypeTableRecord)record;
            v["dashes"] = linetype.NumDashes.ToString(culture);
            v["patternLength"] = Number(linetype.PatternLength);
            v["scaledToFit"] = linetype.IsScaledToFit.ToString();
            // Same count and length can still be another pattern. A dash with a text or a shape has a text style.
            v["pattern"] = string.Join(", ", Enumerable.Range(0, linetype.NumDashes).Select(i =>
            {
                var dash = Number(linetype.DashLengthAt(i));
                var styleId = linetype.ShapeStyleAt(i);
                if (styleId.IsNull) return dash;
                var style = (TextStyleTableRecord)tr.GetObject(styleId, OpenMode.ForRead);
                var number = linetype.ShapeNumberAt(i);
                var offset = linetype.ShapeOffsetAt(i);
                return dash + " [" + (number == 0 ? "text " + linetype.TextAt(i) : "shape " + number.ToString(culture))
                    + ", " + (style.IsShapeFile ? style.FileName.Split('\\', '/').Last().ToLowerInvariant() : style.Name.ToUpperInvariant())
                    + ", scale " + Number(linetype.ShapeScaleAt(i)) + ", rotation " + Number(linetype.ShapeRotationAt(i))
                    + (linetype.ShapeIsUcsOrientedAt(i) ? " absolute" : "") + (linetype.ShapeIsUprightAt(i) ? " upright" : "")
                    + ", offset " + Number(offset.X) + " " + Number(offset.Y) + "]";
            }));
        });

    void Styles(string part, string family, Func<System.Collections.IEnumerable> get)
    {
        if (families.Length > 0 && !families.Contains(family)) return;
        var items = Family(part, family, false);
        void Add(ObjectId id, string parent)
        {
            try
            {
                var style = tr.GetObject(id, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Styles.StyleBase;
                if (style == null || string.IsNullOrWhiteSpace(style.Name)) { Unread(side + ":" + family); return; }
                var name = parent + style.Name;
                var label = style as Autodesk.Civil.DatabaseServices.Styles.LabelStyle;
                if (wanted(name) && !unwanted(name))
                {
                    var values = New();
                    if (compareContents)
                    {
                        if (label != null) LabelSettings(label, values, tr); else StyleSettings(style, values);
                    }
                    items[name] = values;
                }
                for (var i = 0; label != null && i < label.ChildrenCount; i++) Add(label[i], name + " > ");
            }
            catch (System.Exception ex) when (ex is not OperationCanceledException) { Unread(side + ":" + family); }
        }
        try { foreach (ObjectId id in get()) Add(id, ""); }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { Unread(side + ":" + family); }
    }
    if (parts.Contains("civilStyles")) foreach (var item in styleFamilies) Styles("civilStyles", item.family, () => item.get(doc.Styles));
    if (parts.Contains("labelStyles")) foreach (var item in labelFamilies) Styles("labelStyles", item.family, () => item.get(doc.Styles.LabelStyles));

    if (parts.Contains("objectLayers"))
    {
        var family = Family("objectLayers", "objectLayers", false);
        foreach (var type in Enum.GetValues<SettingsObjectLayerType>())
        {
            if (!wanted(type.ToString()) || unwanted(type.ToString())) continue;
            try
            {
                var setting = doc.Settings.DrawingSettings.ObjectLayerSettings.GetObjectLayerSetting(type);
                var values = New();
                values["layer"] = setting.LayerName;
                values["modifier"] = setting.Modifier + (string.IsNullOrEmpty(setting.ModifierValue) ? "" : " " + setting.ModifierValue);
                family[type.ToString()] = values;
            }
            catch (System.Exception ex) when (ex is not OperationCanceledException) { Unread(side + ":objectLayers." + type); }
        }
    }
    if (parts.Contains("units"))
    {
        var values = New();
        var zone = doc.Settings.DrawingSettings.UnitZoneSettings;
        Setting(values, "drawingUnits", () => zone.DrawingUnits);
        // Which foot it is matters only in feet; a metric drawing keeps the setting without using it.
        if (zone.DrawingUnits == Autodesk.Civil.Settings.DrawingUnitType.Feet) Setting(values, "foot", () => zone.ImperialToMetricConversion);
        Setting(values, "drawingScale", () => zone.DrawingScale);
        Setting(values, "angularUnits", () => zone.AngularUnits);
        Setting(values, "coordinateSystem", () => zone.CoordinateSystemCode);
        Setting(values, "insertionUnits", () => db.Insunits);
        Setting(values, "linetypeScale", () => db.Ltscale);
        Setting(values, "plotStyles", () => db.PlotStyleMode ? "color-dependent" : "named");
        Family("units", "units", false)["drawing"] = values;
    }
    return result;
}

Dictionary<string, Dictionary<string, SortedDictionary<string, string>>> template;
string templateFingerprint;
var needsCivil = parts.Any(p => p == "civilStyles" || p == "labelStyles" || p == "objectLayers" || p == "units");
using (var side = new Database(false, true))
{
    side.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, null);
    side.CloseInput(true);
    templateFingerprint = side.FingerprintGuid.ToString();
    CivilDocument sideDocument = null;
    if (needsCivil)
    {
        try { sideDocument = CivilDocument.GetCivilDocument(side); }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { }
        if (sideDocument == null)
            return new { success = false, error = "The template holds no Civil 3D data. Compare only layers, textStyles, dimensionStyles and linetypes with it.", templatePath = path };
    }
    using (var tr = side.TransactionManager.StartOpenCloseTransaction())
    {
        template = Read(side, sideDocument, tr, "template");
        tr.Commit();
    }
}
var drawing = Read(Database, CivilDoc, Transaction, "drawing");

var found = new List<(string family, string kind, string name, List<object> differences)>();
var summary = new List<object>();
var notCompared = new List<string>();
if (compareContents && drawing.TryGetValue("profileView", out var views) && views.Count > 0) notCompared.Add("profileView plan.GridAtHGP");
if (compareContents && drawing.Any(f => f.Key.StartsWith("label.", StringComparison.Ordinal) && f.Value.Count > 0)) notCompared.Add("name of the block in label styles");
foreach (var family in drawing.Keys)
{
    var mine = drawing[family];
    var theirs = template[family];
    int same = 0, different = 0;
    foreach (var item in mine)
    {
        if (!theirs.TryGetValue(item.Key, out var expected)) { found.Add((family, "extra", item.Key, null)); continue; }
        var changes = new List<object>();
        foreach (var key in item.Value.Keys.Union(expected.Keys).OrderBy(k => k, StringComparer.Ordinal))
        {
            var a = item.Value.TryGetValue(key, out var inDrawing) ? inDrawing : null;
            var b = expected.TryGetValue(key, out var inTemplate) ? inTemplate : null;
            if (!string.Equals(a, b, nameSettings.Contains(key) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) changes.Add(new { setting = key, drawing = a, template = b });
        }
        if (changes.Count == 0) { same++; continue; }
        different++;
        found.Add((family, "different", item.Key, changes));
    }
    var absent = theirs.Keys.Where(name => !mine.ContainsKey(name)).ToList();
    found.AddRange(absent.Select(name => (family, "missing", name, (List<object>)null)));
    if (mine.Count + theirs.Count > 0)
        summary.Add(new { part = familyParts[family], family, inDrawing = mine.Count, inTemplate = theirs.Count, same, different,
            extra = mine.Count - same - different, missing = absent.Count });
}

// Objects on layers that the template does not have.
Dictionary<string, int> used = null;
var objectsRead = 0;
var countComplete = true;
if (countObjects && drawing.TryGetValue("layers", out var ownLayers) && found.Any(f => f.family == "layers" && f.kind == "extra"))
{
    used = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    foreach (ObjectId blockId in (SymbolTable)Transaction.GetObject(Database.BlockTableId, OpenMode.ForRead))
    {
        var block = (BlockTableRecord)Transaction.GetObject(blockId, OpenMode.ForRead);
        if (!block.IsLayout) continue;
        foreach (ObjectId id in block)
        {
            if (objectsRead >= scanLimit) { countComplete = false; break; }
            objectsRead++;
            if (Transaction.GetObject(id, OpenMode.ForRead) is Autodesk.AutoCAD.DatabaseServices.Entity entity)
                used[entity.Layer] = used.TryGetValue(entity.Layer, out var n) ? n + 1 : 1;
        }
        if (!countComplete) break;
    }
}

var totals = allKinds.ToDictionary(k => k, k => found.Count(f => f.kind == k));
var selected = found.Where(f => kinds.Contains(f.kind)).OrderBy(f => Array.IndexOf(allParts, familyParts[f.family]))
    .ThenBy(f => Array.IndexOf(knownFamilies, f.family)).ThenBy(f => Array.IndexOf(allKinds, f.kind)).ThenBy(f => f.name, StringComparer.Ordinal).ToList();
var rows = selected.Skip(rowOffset).Take(limit).Select(f => new
{
    f.family, f.kind, f.name, differenceCount = f.differences?.Count, differences = f.differences?.Take(12).ToList(),
    objects = f.kind == "extra" && f.family == "layers" && used != null ? (used.TryGetValue(f.name, out var n) ? n : countComplete ? 0 : (int?)null) : null
}).ToList();
return new
{
    success = true, status = unreadable.Count > 0 ? "partial" : found.Count > 0 ? "differences" : "matches",
    drawing = new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid, storage = DrawingFile == null ? "active" : "saved" },
    template = new { path = file.FullName, lastWriteUtc = file.LastWriteTimeUtc.ToString("o"), fingerprintGuid = templateFingerprint },
    parts, contentsCompared = compareContents, notCompared = notCompared.Count > 0 ? notCompared : null, totals, summary, unreadable = unreadable.Count > 0 ? unreadable : null,
    layerUse = used == null ? null : new { objectsRead, complete = countComplete },
    findingTotal = selected.Count, rowOffset, rowsDelivered = rows.Count,
    nextRowOffset = rowOffset < selected.Count - rows.Count ? rowOffset + rows.Count : (int?)null, rows
};
```

## Usage Notes

- Start with `parts: ["layers"]` or one or two `families`; the whole comparison of a large template reads thousands of settings. `summary` gives the counts for every family, `rows` the findings in pages. `kinds: ["different"]` leaves out names that exist on one side only.
- `extra` is only in the drawing, `missing` is only in the template. Neither is an error by itself: a drawing may have its own layers, and unused styles may have been purged. For an extra layer `objects` counts what lies on it in model space and on the sheets (not inside block definitions). Layers and styles that come from xrefs are left out.
- `different` lists the settings with both values, at most 12 per item (`differenceCount` has them all). For a Civil 3D style each display component is one setting, such as `plan.MajorContour`, with its visibility, layer, color, linetype and lineweight. For a label style each component is listed with its contents, text height, color and visibility.
- Not every setting is covered. Of a dimension style the main sizes, units, text position and colors are compared. Styles outside the families with display components (band sets, code sets, parts lists, quantity criteria and the like) are compared by name only, so an equal name there does not prove equal contents. Use `code_set_style_inventory` for the entries of a code set style.
- Label and band style names follow the language of the template. Civil 3D style names are compared exactly, layers and other AutoCAD names without regard to case, also where a setting names one. A child label style is listed as `Parent > Child`.
- `notCompared` names two settings that are never read, because reading them ended Civil 3D 2025 on Autodesk's own old tutorial drawings: the grid at horizontal geometry points of a profile view style, and the name of the block in a label style (its height, color and visibility are compared). A very old template could hold another gap of this kind, so save open work before the first comparison with one.
- `partial` means that some items could not be read; `unreadable` counts them by side and family. A missing name of such a family is then not proven.
- Nothing is changed: the template is read into a separate database with shared access. To bring a style over, a write of its own is needed.
