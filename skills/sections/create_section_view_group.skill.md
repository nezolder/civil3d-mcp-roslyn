---
name: create_section_view_group
category: sections
description: Create one native section view group for a sample line group, in draft grid or template-based production placement, with view style, band set, band data sources and station-based view names
requires_write: true
aliases: ["keresztszelvény nézetcsoport létrehozása mintavonalakból", "create native section view group with production sheet template", "keresztszelvények lapra rendezése sablonból", "section view group with band sources"]
workflow_tags: ["drawing_view"]
tested_civil_version: "2025"
validation_summary: "Earlier live 2025 checks covered draft and A3 1:100 placement on copies. Updated unit conversion, viewport checks, top/bottom band fit and native station names await live checks."
verify_after: "Check group membership and view extents at the first and last stations. Confirm sheet fit if using a template."
parameters:
  - name: sampleLineGroupHandle
    type: string
    required: true
    description: Hex handle of the existing sample line group
  - name: insertionX
    type: double
    required: true
    description: Model-space X of the group insertion point
  - name: insertionY
    type: double
    required: true
    description: Model-space Y of the group insertion point
  - name: startStation
    type: double
    required: false
    description: First station; NaN uses the first sample line (default NaN)
  - name: endStation
    type: double
    required: false
    description: Last station; NaN uses the last sample line (default NaN)
  - name: leftWidth
    type: double
    required: false
    description: View width left of the alignment, greater than 0; NaN keeps Civil 3D's automatic offset range (default NaN)
  - name: rightWidth
    type: double
    required: false
    description: View width right of the alignment, greater than 0; NaN keeps the automatic range (default NaN)
  - name: elevationHeight
    type: double
    required: false
    description: User-specified view height in elevation units, greater than 0, for example the planned height that fits the sheet; NaN keeps Civil 3D's automatic elevation range (default NaN)
  - name: sectionViewStyleName
    type: string
    required: false
    description: Existing section view style; empty keeps the default (default "")
  - name: bandSetStyleName
    type: string
    required: false
    description: Existing section view band set style to import into every view; empty keeps the default (default "")
  - name: bandSources
    type: array
    required: false
    description: (bandIndex, section1SourceHandle, section2SourceHandle, showLabels) rows for bottom bands after the band set import; an empty handle leaves that source unchanged (default none)
  - name: paperMmPerUnit
    type: double
    required: false
    description: Verified physical mm per layout unit for one named sheet. Omit for 1 to 1 millimetre or inch plots.
  - name: bandMmPerUnit
    type: double
    required: false
    description: Verified paper mm per raw band height or gap unit. Defaults to 1000 in metre drawings. For feet, supply when using bands.
  - name: checkViewportHandle
    type: string
    required: false
    description: Optional hex handle of one model viewport in the named template layout for size checks only. Civil places the views by layout.
  - name: templatePath
    type: string
    required: false
    description: Drawing template for production placement; empty uses draft placement in a model-space grid (default "")
  - name: layoutName
    type: string
    required: false
    description: Layout in the template used for production placement (default "")
  - name: groupPlotStyleName
    type: string
    required: false
    description: Existing group plot style applied to the new group; empty keeps the default (default "")
  - name: viewNamePrefix
    type: string
    required: false
    description: Rename views to prefix plus sample line station; empty keeps Civil 3D's names (default "")
  - name: useCivilStationText
    type: bool
    required: false
    description: Use the alignment's Civil display string for generated station text, preserving local formatting. Default false uses a padded number.
  - name: nameDecimals
    type: int
    required: false
    description: Station decimals in view names, 0 to 4 (default 2)
  - name: nameIntegerDigits
    type: int
    required: false
    description: Minimum zero-padded integer digits of the station in view names, 0 to 6 (default 3)
---

## Code Template

```csharp
var sampleLineGroupHandle = "SAMPLE_LINE_GROUP_HANDLE";
var insertionX = double.NaN;
var insertionY = double.NaN;
var startStation = double.NaN;
var endStation = double.NaN;
var leftWidth = double.NaN;
var rightWidth = double.NaN;
var elevationHeight = double.NaN;
var sectionViewStyleName = "";
var bandSetStyleName = "";
var bandSources = new (int bandIndex, string section1SourceHandle, string section2SourceHandle, bool showLabels)[] { };
var paperMmPerUnit = double.NaN;
var bandMmPerUnit = double.NaN;
var checkViewportHandle = "";
var templatePath = "";
var layoutName = "";
var groupPlotStyleName = "";
var viewNamePrefix = "";
var useCivilStationText = false;
var nameDecimals = 2;
var nameIntegerDigits = 3;

var isHandle = new Func<string, bool>(value =>
    !string.IsNullOrWhiteSpace(value)
    && System.Text.RegularExpressions.Regex.IsMatch(value, "^[0-9A-Fa-f]{1,16}$"));
var isOptionalName = new Func<string, bool>(value =>
    value != null && (value == "" || (value == value.Trim() && value.Length <= 255 && !value.Any(char.IsControl))));
if (!isHandle(sampleLineGroupHandle))
    return RejectWrite("sampleLineGroupHandle must be a hexadecimal handle.");
if (!double.IsFinite(insertionX) || !double.IsFinite(insertionY))
    return RejectWrite("insertionX and insertionY are required.");
if (double.IsInfinity(startStation) || double.IsInfinity(endStation))
    return RejectWrite("startStation and endStation must be finite or NaN.");
if (double.IsNaN(leftWidth) != double.IsNaN(rightWidth)
    || (!double.IsNaN(leftWidth) && (!double.IsFinite(leftWidth) || !double.IsFinite(rightWidth)
        || leftWidth <= 0 || rightWidth <= 0 || leftWidth > 1000 || rightWidth > 1000)))
    return RejectWrite("Give both leftWidth and rightWidth (greater than 0, at most 1000) or neither.");
if (!double.IsNaN(elevationHeight) && (!double.IsFinite(elevationHeight) || elevationHeight <= 0 || elevationHeight > 1000))
    return RejectWrite("elevationHeight must be NaN or greater than 0, at most 1000.");
if (!isOptionalName(sectionViewStyleName) || !isOptionalName(bandSetStyleName) || !isOptionalName(groupPlotStyleName)
    || !isOptionalName(layoutName) || templatePath == null || templatePath.Length > 1024 || templatePath.Any(char.IsControl))
    return RejectWrite("Style, layout and template names must be empty or trimmed names.");
if ((templatePath == "") != (layoutName == ""))
    return RejectWrite("Give templatePath and layoutName together for production placement, or neither for draft placement.");
if (viewNamePrefix == null || viewNamePrefix.Length > 100 || viewNamePrefix.Any(char.IsControl)
    || nameDecimals < 0 || nameDecimals > 4 || nameIntegerDigits < 0 || nameIntegerDigits > 6)
    return RejectWrite("viewNamePrefix must be at most 100 characters, nameDecimals 0..4 and nameIntegerDigits 0..6.");
if (bandSources == null || bandSources.Length > 20
    || bandSources.Any(b => b.bandIndex < 0 || b.bandIndex > 19
        || b.section1SourceHandle == null || b.section2SourceHandle == null
        || (b.section1SourceHandle != "" && !isHandle(b.section1SourceHandle))
        || (b.section2SourceHandle != "" && !isHandle(b.section2SourceHandle)))
    || bandSources.Select(b => b.bandIndex).Distinct().Count() != bandSources.Length)
    return RejectWrite("bandSources needs distinct band indexes 0..19 with empty or hexadecimal source handles.");

if (new[] { paperMmPerUnit, bandMmPerUnit }.Any(v => !double.IsNaN(v) && (!double.IsFinite(v) || v <= 0)))
    return RejectWrite("Use finite positive paperMmPerUnit and bandMmPerUnit or omit them.");
if (templatePath == "" && (!double.IsNaN(paperMmPerUnit) || !double.IsNaN(bandMmPerUnit)))
    return RejectWrite("Sheet calibration applies only to template placement.");

if (checkViewportHandle != "" && (templatePath == "" || !isHandle(checkViewportHandle)))
    return RejectWrite("checkViewportHandle needs a template layout and a hexadecimal viewport handle.");

// Paper space, model space and the raw Civil band properties have separate units.
// Per-sheet calibration can cover custom setups whose physical size is otherwise unknown.
double? PaperMm(double? nativeMm, bool fit, double numerator, double denominator)
{
    if (!double.IsNaN(paperMmPerUnit)) return paperMmPerUnit;
    if (fit || !(numerator > 0) || !double.IsFinite(numerator) || numerator != denominator) return null;
    return nativeMm;
}
string ScaleText(double modelMm, double? viewportMmPerUnit)
{
    if (!viewportMmPerUnit.HasValue || !(viewportMmPerUnit.Value > 0)) return null;
    return "1:" + Math.Round(modelMm / viewportMmPerUnit.Value, 3).ToString(System.Globalization.CultureInfo.InvariantCulture);
}

// Host access starts here.
// Layout.GetViewports puts the paper viewport first. Entity enumeration has no such guarantee.
// A fit check against one viewport cannot tell Civil which viewport to place a view in.
(Viewport model, int count, string reason, object choices) CheckViewport(Layout layout, Func<ObjectId, Viewport> read)
{
    var windows = layout.GetViewports().Cast<ObjectId>().Skip(1).Select(read).ToList();
    var n = windows.Count;
    if (n == 0)
        return (null, 0, "No model viewport listed. Check that the layout has been activated and saved.", null);
    var first = windows[0];
    var same = windows.All(v => v.Width == first.Width && v.Height == first.Height &&
        v.CustomScale == first.CustomScale && v.NonRectClipOn == first.NonRectClipOn);
    var chosen = checkViewportHandle != ""
        ? windows.SingleOrDefault(v => v.Handle.Value == Convert.ToInt64(checkViewportHandle, 16))
        : same ? first : null;
    if (chosen == null)
        return (null, n, checkViewportHandle == "" ? "Different viewport sizes or scales. Select one checkViewportHandle."
            : "No matching model viewport in this layout.",
            windows.Select(v => new {
                handle = v.Handle.ToString(), layer = v.Layer, width = v.Width, height = v.Height,
                customScale = v.CustomScale, clipped = v.NonRectClipOn
            }).ToArray());
    if (new[] { chosen.Width, chosen.Height, chosen.CustomScale }.Any(x => !double.IsFinite(x) || x <= 0))
        return (null, n, "The model viewport has no usable size or scale.", null);
    return (chosen, n, null, null);
}

var unitZone = CivilDoc.Settings.DrawingSettings.UnitZoneSettings;
var drawingUnits = unitZone.DrawingUnits;
var modelMm = drawingUnits switch {
    Autodesk.Civil.Settings.DrawingUnitType.Meters => 1000.0,
    Autodesk.Civil.Settings.DrawingUnitType.Feet => unitZone.ImperialToMetricConversion switch {
        Autodesk.Civil.Settings.ImperialToMetricConversionType.InternationalFoot => 304.8,
        Autodesk.Civil.Settings.ImperialToMetricConversionType.UsSurveyFoot => 1200000.0 / 3937.0,
        _ => double.NaN
    },
    _ => double.NaN
};
double? bandMm = !double.IsNaN(bandMmPerUnit) ? bandMmPerUnit :
    drawingUnits == Autodesk.Civil.Settings.DrawingUnitType.Meters ? 1000.0 : null;
double? LayoutMm(Layout layout)
{
    var scale = layout.CustomPrintScale;
    double? nativeMm = layout.PlotPaperUnits switch {
        PlotPaperUnit.Millimeters => 1.0,
        PlotPaperUnit.Inches => 25.4,
        _ => null
    };
    return PaperMm(nativeMm, layout.UseStandardScale && layout.StdScaleType == StdScaleType.ScaleToFit,
        scale.Numerator, scale.Denominator);
}
if (!double.IsFinite(modelMm)) return RejectWrite("Cannot determine the model length unit.");

ObjectId? ResolveId(string handle)
{
    try { return Database.GetObjectId(false, new Handle(System.Convert.ToInt64(handle, 16)), 0); }
    catch { return null; }
}

var groupId = ResolveId(sampleLineGroupHandle);
var group = groupId.HasValue ? Transaction.GetObject(groupId.Value, OpenMode.ForRead) as SampleLineGroup : null;
if (group == null || group.IsErased || group.IsReferenceObject)
    return RejectWrite("sampleLineGroupHandle must identify an existing local sample line group.");

var lines = new List<SampleLine>();
foreach (ObjectId id in group.GetSampleLineIds())
    if (Transaction.GetObject(id, OpenMode.ForRead) is SampleLine line && !line.IsErased) lines.Add(line);
if (lines.Count == 0)
    return RejectWrite("The sample line group has no sample lines.");
var firstStation = double.IsNaN(startStation) ? lines.Min(l => l.Station) : startStation;
var lastStation = double.IsNaN(endStation) ? lines.Max(l => l.Station) : endStation;
var selected = lines.Where(l => l.Station >= firstStation - 1e-6 && l.Station <= lastStation + 1e-6)
    .OrderBy(l => l.Station).ToList();
if (lastStation < firstStation || selected.Count == 0 || selected.Count > 1000)
    return RejectWrite("The station range must select 1 to 1000 sample lines.", new { selected = selected.Count });

// SectionViewGroups.Add can leave out a sample line that sits exactly on the start or end station it is given.
// Pass Civil 3D a range slightly wider than the selected lines: 0.01 units, at most a third of the gap to an
// unselected neighbour, and not beyond the alignment.
const double rangePad = 0.01;
var selectedFirst = selected[0].Station;
var selectedLast = selected[selected.Count - 1].Station;
var below = lines.Where(l => l.Station < selectedFirst - 1e-6).Select(l => l.Station).DefaultIfEmpty(double.NegativeInfinity).Max();
var above = lines.Where(l => l.Station > selectedLast + 1e-6).Select(l => l.Station).DefaultIfEmpty(double.PositiveInfinity).Min();
var addStart = selectedFirst - Math.Min(rangePad, (selectedFirst - below) / 3);
var addEnd = selectedLast + Math.Min(rangePad, (above - selectedLast) / 3);
var parentAlignment = group.ParentAlignmentId.IsNull ? null : Transaction.GetObject(group.ParentAlignmentId, OpenMode.ForRead) as Alignment;
if (parentAlignment != null)
{
    addStart = Math.Max(addStart, Math.Min(selectedFirst, parentAlignment.StartingStation));
    addEnd = Math.Min(addEnd, Math.Max(selectedLast, parentAlignment.EndingStation));
}

ObjectId LookupStyle(Func<ObjectId> lookup)
{
    try { return lookup(); }
    catch { return ObjectId.Null; }
}
var viewStyleId = sectionViewStyleName == "" ? ObjectId.Null : LookupStyle(() => CivilDoc.Styles.SectionViewStyles[sectionViewStyleName]);
var bandSetId = bandSetStyleName == "" ? ObjectId.Null : LookupStyle(() => CivilDoc.Styles.SectionViewBandSetStyles[bandSetStyleName]);
var plotStyleId = groupPlotStyleName == "" ? ObjectId.Null : LookupStyle(() => CivilDoc.Styles.GroupPlotStyles[groupPlotStyleName]);
if ((sectionViewStyleName != "" && viewStyleId.IsNull) || (bandSetStyleName != "" && bandSetId.IsNull)
    || (groupPlotStyleName != "" && plotStyleId.IsNull))
    return RejectWrite("A named section view, band set or group plot style does not exist.", new { sectionViewStyleName, bandSetStyleName, groupPlotStyleName });

// GetSectionSources needs the group open for write; on a read-open group
// Civil 3D 2025 ends with a fatal eNotOpenForWrite. Nothing is changed yet.
group.UpgradeOpen();
// Band sources must be sampled sources of this group.
var sampledSourceIds = new HashSet<ObjectId>();
foreach (SectionSource source in group.GetSectionSources())
    if (source.IsSampled) sampledSourceIds.Add(source.SourceId);
// Null means unchanged; an unknown or unsampled source is rejected.
(bool ok, ObjectId id) BandSource(string handle)
{
    if (handle == "") return (true, ObjectId.Null);
    var id = ResolveId(handle);
    return id.HasValue && sampledSourceIds.Contains(id.Value) ? (true, id.Value) : (false, ObjectId.Null);
}
var bandPlan = new List<(int bandIndex, ObjectId source1, ObjectId source2, bool showLabels)>();
foreach (var band in bandSources)
{
    var source1 = BandSource(band.section1SourceHandle);
    var source2 = BandSource(band.section2SourceHandle);
    if (!source1.ok || !source2.ok)
        return RejectWrite("Every band source handle must be a sampled section source of this sample line group.", new { band.bandIndex });
    bandPlan.Add((band.bandIndex, source1.id, source2.id, band.showLabels));
}

var placement = new SectionViewGroupCreationPlacementOptions();
(double width, double height, double customScale)? sheetViewport = null;
double? layoutMm = null;
string paperUnits = null;
string checkedViewport = null;
var modelViewports = 0;
var clippedViewport = false;
if (templatePath != "")
{
    string[] layouts;
    try { layouts = placement.GetAvailableLayoutNames(templatePath); }
    catch (System.Exception ex) { return RejectWrite("The template could not be read.", new { templatePath, detail = ex.Message }); }
    if (layouts == null || !layouts.Contains(layoutName))
        return RejectWrite("The layout does not exist in the template.", new { layoutName, available = layouts });
    // The views fill the layout's model viewport; a cover sheet without one cannot hold them.
    try
    {
        using (var side = new Database(false, true))
        {
            side.ReadDwgFile(templatePath, Autodesk.AutoCAD.DatabaseServices.FileOpenMode.OpenForReadAndAllShare, true, null);
            using (var tr = side.TransactionManager.StartTransaction())
            {
                var layoutDict = (DBDictionary)tr.GetObject(side.LayoutDictionaryId, OpenMode.ForRead);
                foreach (DBDictionaryEntry entry in layoutDict)
                {
                    var layout = (Layout)tr.GetObject(entry.Value, OpenMode.ForRead);
                    if (layout.ModelType || layout.LayoutName != layoutName) continue;
                    layoutMm = LayoutMm(layout);
                    paperUnits = layout.PlotPaperUnits.ToString();
                    var selection = CheckViewport(layout, id => (Viewport)tr.GetObject(id, OpenMode.ForRead));
                    var model = selection.model;
                    if (model == null)
                        return RejectWrite(selection.reason, new { layoutName, selection.choices });
                    checkedViewport = model.Handle.ToString();
                    modelViewports = selection.count;
                    clippedViewport = model.NonRectClipOn;
                    sheetViewport = (model.Width, model.Height, model.CustomScale);
                }
                tr.Commit();
            }
        }
    }
    catch (System.Exception ex) { return RejectWrite("The template could not be read.", new { templatePath, detail = ex.Message }); }
    if (sheetViewport == null)
        return RejectWrite("The layout has no scaled model viewport, for example a cover sheet; choose a section sheet layout.", new { layoutName });
    // Civil 3D sizes the model-space sheets from the paper size and the current annotation scale,
    // not from the viewport scale; a mismatch gives sheets that do not match the layout.
    var annotationScale = Database.Cannoscale;
    var annotationPaperPerUnit = annotationScale.DrawingUnits > 0 ? annotationScale.PaperUnits / annotationScale.DrawingUnits : double.NaN;
    if (!(Math.Abs(annotationPaperPerUnit - sheetViewport.Value.customScale) <= 1e-6 * sheetViewport.Value.customScale))
        return RejectWrite(
            "The drawing's annotation scale differs from the layout's viewport scale; set the annotation scale to the layout scale first.",
            new { annotationScale = annotationScale.Name, layoutScale = ScaleText(modelMm, layoutMm * sheetViewport.Value.customScale) });
    var sheetModelWidth = sheetViewport.Value.width / sheetViewport.Value.customScale;
    if (!double.IsNaN(leftWidth) && leftWidth + rightWidth > sheetModelWidth + 1e-6)
        return RejectWrite("leftWidth plus rightWidth is wider than the layout's model viewport.", new { leftWidth, rightWidth, sheetModelWidth });
    placement.UseProductionPlacement(templatePath, layoutName);
}
else
{
    placement.UseDraftPlacement();
}

string FormatStation(double station)
{
    if (useCivilStationText)
    {
        try
        {
            var label = parentAlignment.GetStationStringWithEquations(station);
            return string.IsNullOrWhiteSpace(label) ? null : label;
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { return null; }
    }
    var text = Math.Abs(station).ToString("F" + nameDecimals, System.Globalization.CultureInfo.InvariantCulture);
    var dot = text.IndexOf('.');
    var integerPart = dot < 0 ? text : text.Substring(0, dot);
    text = integerPart.PadLeft(nameIntegerDigits, '0') + (dot < 0 ? "" : text.Substring(dot));
    return (station < 0 ? "-" : "") + text;
}
var plannedNames = new Dictionary<ObjectId, string>();
if (viewNamePrefix != "")
{
    var otherNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var line in lines)
        foreach (ObjectId viewId in line.GetSectionViewIds())
            if (Transaction.GetObject(viewId, OpenMode.ForRead) is SectionView view) otherNames.Add(view.Name);
    if (useCivilStationText && parentAlignment == null)
        return RejectWrite("Civil station text requires a readable parent alignment.");
    foreach (var line in selected)
    {
        var label = FormatStation(line.Station);
        var name = viewNamePrefix + label;
        if (label == null || !isOptionalName(name))
            return RejectWrite("Cannot generate a valid section view name.", new { station = line.Station });
        plannedNames[line.ObjectId] = name;
    }
    var clashes = plannedNames.Values.GroupBy(n => n, StringComparer.OrdinalIgnoreCase)
        .Where(g => g.Count() > 1 || otherNames.Contains(g.Key)).Select(g => g.Key).ToList();
    if (clashes.Count > 0)
        return RejectWrite("View names would collide; raise nameDecimals or change the prefix.", new { names = clashes });
}

// Model-space sheet frames that exist before; the new group's frames are the others.
var modelSpace = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForRead);
var earlierSheets = new HashSet<ObjectId>();
foreach (ObjectId id in modelSpace)
    if (id.ObjectClass.IsDerivedFrom(RXObject.GetClass(typeof(Autodesk.Civil.DatabaseServices.Sheet)))) earlierSheets.Add(id);

// One native group: group-level editing and sheet placement need it.
// Any failure below throws, so nothing is kept.
SectionViewGroup viewGroup;
using (var range = new SectionViewGroupCreationRangeOptions(group.ObjectId))
{
    if (!double.IsNaN(leftWidth))
    {
        range.SetOffsetRange(-leftWidth, rightWidth);
        range.UseUserSpecifiedOffset = true;
    }
    // The sheet layout is made from the views' size at creation; a later height change does not re-lay it out.
    if (!double.IsNaN(elevationHeight))
    {
        range.UseUserSpecifiedElevation = true;
        range.Elevation = elevationHeight;
        range.ElevationRangeType = SectionViewElevationRangeType.LowestElevation;
    }
    viewGroup = group.SectionViewGroups.Add(new Point3d(insertionX, insertionY, 0), addStart, addEnd, range, placement);
}
if (viewGroup == null || viewGroup.IsIndividual)
    throw new InvalidOperationException("Civil 3D did not create a native section view group.");
if (!plotStyleId.IsNull)
{
    viewGroup.PlotStyleId = plotStyleId;
    viewGroup.UpdateLayout();
}

var lineById = selected.ToDictionary(l => l.ObjectId);
var views = new List<(SectionView view, SampleLine line)>();
foreach (ObjectId viewId in viewGroup.GetSectionViewIds())
{
    var view = (SectionView)Transaction.GetObject(viewId, OpenMode.ForWrite);
    if (!lineById.TryGetValue(view.SampleLineId, out var line))
        throw new InvalidOperationException($"View '{view.Name}' belongs to a sample line outside the selected range.");
    views.Add((view, line));
}
if (views.Count != selected.Count || views.Select(v => v.line.ObjectId).Distinct().Count() != selected.Count)
    throw new InvalidOperationException($"Expected one view per selected sample line ({selected.Count}), got {views.Count}.");

foreach (var (view, line) in views)
{
    if (!viewStyleId.IsNull) view.StyleId = viewStyleId;
    if (!bandSetId.IsNull) view.Bands.ImportBandSetStyle(bandSetId);
    if (bandPlan.Count > 0)
    {
        var items = view.Bands.GetBottomBandItems();
        var itemList = items.Cast<SectionViewBandItem>().ToList();
        foreach (var band in bandPlan)
        {
            if (band.bandIndex >= itemList.Count)
                throw new InvalidOperationException($"View '{view.Name}' has {itemList.Count} bottom bands; band {band.bandIndex} does not exist.");
            var item = itemList[band.bandIndex];
            if (!band.source1.IsNull) item.Section1Id = line.GetSectionId(band.source1);
            if (!band.source2.IsNull) item.Section2Id = line.GetSectionId(band.source2);
            item.ShowLabels = band.showLabels;
        }
        view.Bands.SetBottomBandItems(items);
    }
}

// Rename through unique temporary names so swaps cannot collide.
if (plannedNames.Count > 0)
{
    foreach (var (view, line) in views) view.Name = "__tmp_" + view.Handle.ToString();
    foreach (var (view, line) in views) view.Name = plannedNames[line.ObjectId];
    if (views.Any(pair => pair.view.Name != plannedNames[pair.line.ObjectId]))
        throw new InvalidOperationException("A created section view name differs from the planned name.");
}

string SourceName(ObjectId sectionId) =>
    sectionId.IsNull ? null : (Transaction.GetObject(sectionId, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Section)?.SourceName;
var ordered = views.OrderBy(v => v.line.Station).ToList();
var firstBands = new List<object>();
var bandIndex = 0;
foreach (SectionViewBandItem item in ordered[0].view.Bands.GetBottomBandItems())
{
    firstBands.Add(new {
        index = bandIndex++,
        type = item.BandType.ToString(),
        section1 = SourceName(item.Section1Id),
        section2 = SourceName(item.Section2Id),
        item.ShowLabels
    });
}
var steps = ordered.Zip(ordered.Skip(1), (a, b) => b.view.Location.X - a.view.Location.X).ToList();

// The fit check includes the actual top and bottom bands of each new view.
// The viewport is taken as centred on the frame, as in a template with equal margins.
object sheetFit = null;
if (sheetViewport != null && clippedViewport)
    sheetFit = new { fitsAll = (bool?)null, reason = "The selected viewport has a nonrectangular clip. Check the actual plot." };
else if (sheetViewport != null && !layoutMm.HasValue)
    sheetFit = new { fitsAll = (bool?)null, reason = "Physical layout unit unknown. Verify paperMmPerUnit for this setup." };
else if (sheetViewport != null)
{
    var frames = new List<Extents3d>();
    foreach (ObjectId id in modelSpace)
        if (!earlierSheets.Contains(id) && Transaction.GetObject(id, OpenMode.ForRead) is Autodesk.Civil.DatabaseServices.Sheet sheet && !sheet.IsErased)
            frames.Add(sheet.GeometricExtents);
    double? BandDepth(System.Collections.IEnumerable items)
    {
        var depth = 0.0;
        foreach (SectionViewBandItem item in items)
        {
            if (!bandMm.HasValue || item.BandStyleId.IsNull) return null;
            var style = Transaction.GetObject(item.BandStyleId, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Styles.BandStyle;
            if (style == null || !double.IsFinite(style.BandHeight + item.Gap)) return null;
            depth += (style.BandHeight + item.Gap) * bandMm.Value;
        }
        return Math.Max(0, depth) / (layoutMm.Value * sheetViewport.Value.customScale);
    }
    var bandsModel = 0.0;
    var unresolvedBands = 0;
    var vpWidth = sheetViewport.Value.width / sheetViewport.Value.customScale;
    var vpHeight = sheetViewport.Value.height / sheetViewport.Value.customScale;
    var misses = new List<object>();
    var perFrame = new int[frames.Count];
    foreach (var (view, line) in ordered)
    {
        // The graph box from the view's own origin, offsets and elevations; extents are not current inside the transaction.
        var exaggeration = ((Autodesk.Civil.DatabaseServices.Styles.SectionViewStyle)Transaction.GetObject(view.StyleId, OpenMode.ForRead)).GraphStyle.VerticalExaggeration;
        var box = new Extents3d(
            new Point3d(view.Location.X + view.OffsetLeft, view.Location.Y, 0),
            new Point3d(view.Location.X + view.OffsetRight, view.Location.Y + (view.ElevationMax - view.ElevationMin) * exaggeration, 0));
        double? bottomDepth, topDepth;
        try
        {
            bottomDepth = BandDepth(view.Bands.GetBottomBandItems());
            topDepth = BandDepth(view.Bands.GetTopBandItems());
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException)
        {
            bottomDepth = topDepth = null;
        }
        if (!bottomDepth.HasValue || !topDepth.HasValue) { unresolvedBands++; continue; }
        bandsModel = Math.Max(bandsModel, bottomDepth.Value + topDepth.Value);
        var bottom = box.MinPoint.Y - bottomDepth.Value;
        var topEdge = box.MaxPoint.Y + topDepth.Value;
        var index = frames.FindIndex(fr => box.MinPoint.X >= fr.MinPoint.X - 1e-6 && box.MaxPoint.X <= fr.MaxPoint.X + 1e-6
            && bottom >= fr.MinPoint.Y - 1e-6 && topEdge <= fr.MaxPoint.Y + 1e-6);
        if (index < 0) { misses.Add(new { name = view.Name, reason = "not inside one sheet frame" }); continue; }
        perFrame[index]++;
        var f = frames[index];
        var marginX = (f.MaxPoint.X - f.MinPoint.X - vpWidth) / 2;
        var marginY = (f.MaxPoint.Y - f.MinPoint.Y - vpHeight) / 2;
        var overflow = new {
            left = Math.Max(0, f.MinPoint.X + marginX - box.MinPoint.X),
            right = Math.Max(0, box.MaxPoint.X - (f.MaxPoint.X - marginX)),
            bottom = Math.Max(0, f.MinPoint.Y + marginY - bottom),
            top = Math.Max(0, topEdge - (f.MaxPoint.Y - marginY))
        };
        if (overflow.left > 1e-3 || overflow.right > 1e-3 || overflow.bottom > 1e-3 || overflow.top > 1e-3)
            misses.Add(new { name = view.Name, reason = "outside the sheet viewport", overflow });
    }
    sheetFit = new {
        sheetCount = frames.Count,
        viewsPerSheet = perFrame.Length == 0 || unresolvedBands > 0 ? null : new { min = perFrame.Min(), max = perFrame.Max() },
        bandsModelHeight = unresolvedBands == 0 ? (double?)bandsModel : null,
        unresolvedBands,
        reason = unresolvedBands == 0 ? null : bandMm.HasValue ? "Some band dimensions could not be read." : "Band units need calibration.",
        fitsAll = misses.Count > 0 || frames.Count == 0 ? (bool?)false : unresolvedBands == 0 ? true : null,
        notFittingCount = misses.Count,
        notFitting = misses.Take(10).ToList()
    };
}

return new {
    success = true,
    useCivilStationText,
    sampleLineGroup = new { name = group.Name, handle = group.Handle.ToString() },
    viewGroup = new {
        name = viewGroup.Name,
        isIndividual = viewGroup.IsIndividual,
        templatePath = viewGroup.TemplateFilePath,
        layoutName = viewGroup.LayoutName,
        viewCount = views.Count
    },
    sheetViewport = sheetViewport == null ? null : new {
        checkViewportHandle = checkedViewport, modelViewports, clipped = clippedViewport,
        drawingUnits = drawingUnits.ToString(), modelMm, paperUnits, paperMmPerUnit = layoutMm, bandMmPerUnit = bandMm,
        widthMm = sheetViewport.Value.width * layoutMm,
        heightMm = sheetViewport.Value.height * layoutMm,
        scale = ScaleText(modelMm, layoutMm * sheetViewport.Value.customScale),
        modelWidth = sheetViewport.Value.width / sheetViewport.Value.customScale,
        modelHeight = sheetViewport.Value.height / sheetViewport.Value.customScale
    },
    sheetFit,
    stationRange = new { first = firstStation, last = lastStation, passedToCivil = new { start = addStart, end = addEnd } },
    leftToRightByStation = steps.All(step => step > 0),
    views = ordered.Select(v => new {
        name = v.view.Name,
        handle = v.view.Handle.ToString(),
        sampleLine = v.line.Name,
        station = v.line.Station,
        x = v.view.Location.X,
        y = v.view.Location.Y,
        offsetLeft = v.view.OffsetLeft,
        offsetRight = v.view.OffsetRight,
        elevationMin = v.view.ElevationMin,
        elevationMax = v.view.ElevationMax,
        style = v.view.StyleName
    }).ToList(),
    firstViewBottomBands = firstBands
};
```

## Usage Notes

- `useCivilStationText: true` uses `GetStationStringWithEquations` for the station text in generated names. Preview for duplicate or invalid names, especially when Civil rounds different stations to the same label. The numeric station remains the input to geometry. `nameDecimals` and `nameIntegerDigits` apply to numeric formatting only.

- This is a write-capable template: confirm the full drawing identity first and run it with `civil3d_execute`; use `saveDrawing: true` only for an approved save.
- It creates one native section view group, never individual views. Group-level property and band editing in Civil 3D expects such a group; batch-editing individually created views has crashed Civil 3D 2025 in practice.
- With different model viewport sizes, scales or clipping, pass `checkViewportHandle` from `plan_section_sheet_fit`. It identifies the window in the external template for the checks only. Civil chooses actual placement from the layout. Always review the plot. A clipped viewport leaves the fit unknown.
- With `templatePath` and `layoutName` the views use production placement from that template layout (for example an A4 landscape sheet layout); without them they go into a draft grid. The layout must exist in the template and have a scaled model viewport; a layout without one, such as a cover sheet, is rejected before anything is created, and so are `leftWidth` plus `rightWidth` wider than that viewport in model units. `sheetViewport` reports the viewport used. No paper space layouts are created. Sheet fit depends on the layout's viewport, scale, view style and bands together, so check the result visually or in a plot preview.
- Template placement draws one model-space sheet frame per sheet. Civil 3D sizes these frames from the layout's paper size and the drawing's current annotation scale, not from the viewport scale: with a 1:500 annotation scale an A3 1:100 layout gave 210 x 148.5 m frames. The recipe therefore refuses a layout whose viewport scale differs from the annotation scale; set the annotation scale first.
- Give `elevationHeight` (the planned height from `plan_section_sheet_fit`) for sheets. Civil 3D distributes the views over the sheets once, from their size at creation; changing the height afterwards (with `shift_section_view_elevations` or `UpdateLayout`) does not move views to other sheets, so tall views end up overlapping. After creation, `shift_section_view_elevations` in `belowLowest` mode with the same height sets each view's datum without changing its size.
- For a template layout, Civil metres and both foot definitions are separate from physical paper units. The automatic conversion uses 1 to 1 millimetre or inch plots. Use the same verified `paperMmPerUnit` and `bandMmPerUnit` overrides as in `plan_section_sheet_fit`. A missing calibration or unreadable bands can leave `sheetFit.fitsAll` null even after successful creation. Inspect the views without replaying the write. `bandsModelHeight` is the maximum total band depth of a view.
- `sheetFit` checks each view's graph and its top and bottom bands against the model viewport inside the new sheet frames, taking the viewport as centred on the frame (equal margins). It reports the sheet count, views per sheet and up to 10 views that leave the viewport with their overflow per side. The view title and annotation outside the graph are not in this box; in a live A3 1:100 test Civil 3D kept the graph top 12 mm below the viewport top, so plan with `reservedHeightMm` and still check a plot preview.
- `groupPlotStyleName` applies an existing group plot style and re-lays out the new group, for example one with one view per sheet and plotting by columns so stations run left to right. `leftToRightByStation` reports whether view X positions increase with station.
- `leftWidth`/`rightWidth` set the view offset range (left becomes offset `-leftWidth`); this is the view range only, not the sample line width.
- `bandSources` rewires bottom bands after the band set import: give each band's section sources by section source handle (for example the existing ground surface) and whether its labels show. Hide design bands with `showLabels: false` until a design section exists, then point them to the design source and show them. `firstViewBottomBands` shows the result for the first view.
- With `viewNamePrefix` views are renamed to the prefix plus their sample line's actual station, for example `KSZ_GK_014.01`, after checking that no name collides.
- Code set labels: views created here do not show the labels that the corridor section's code set style draws (for example point labels set to land in the bottom bands); views placed with the Civil 3D dialog do. Proven live in Civil 3D 2025: same objects and the same readable properties, and re-applying the code set style, REGENALL or updating the layout does not add them; the .NET API has no setting for it. When the user's sheets rely on such labels, say so before creating views and leave those views to the dialog.
- Station range: `SectionViewGroups.Add` can leave out the sample line exactly at the start station it is given (live, Civil 3D 2025: 100 to 200 gave 120 to 200; the line at the end station was kept). The recipe therefore selects the sample lines itself and passes Civil 3D a range 0.01 units wider on each side, never reaching an unselected neighbour (at most a third of the gap) or beyond the alignment, because Add refuses a start before the alignment start; `stationRange.passedToCivil` shows it. A range starting exactly at the alignment start kept its first line in the live test. The recipe still checks that every selected sample line got exactly one view and keeps nothing otherwise.
- Objects cannot be projected into the views through the .NET API; the user runs the Civil 3D command for projecting objects to multiple section views.
- To replace an older group, check the new one first, then remove the old group as a whole with `SectionViewGroups.Remove`; erasing its views one by one has crashed Civil 3D. Shift view elevations with `shift_section_view_elevations`.
