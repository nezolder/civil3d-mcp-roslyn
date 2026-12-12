---
name: plan_section_sheet_fit
category: sections
description: Read-only sheet fit plan for cross sections; for each template layout, the view width and elevation height that fit its viewport, and which sample lines fit
requires_write: false
aliases: ["keresztszelvény nézetek laphoz illesztése", "melyik lapra férnek el a keresztszelvények", "section view sheet fit for A4 or A3 layouts", "keresztszelvény nézetmagasság és szélesség a lapmérethez"]
workflow_tags: ["drawing_view", "source_state"]
tested_civil_version: "2025"
validation_summary: "Earlier live 2025 checks covered metric templates. Millimetre and inch layouts, viewport selection, model units and explicit band calibration tested offline. Verify custom setups in a plot."
parameters:
  - name: sampleLineGroupHandle
    type: string
    required: true
    description: Hex handle of the sample line group whose sample lines are planned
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
    required: true
    description: Drawing template (DWT/DWG) whose paper space layouts are the candidate sheets; it is read, never changed
  - name: layoutNames
    type: string
    required: false
    description: Candidate layout names separated by "|"; empty plans every paper space layout of the template (default "")
  - name: sectionViewStyleName
    type: string
    required: true
    description: Section view style to plan with; its vertical exaggeration turns sheet height into elevation height
  - name: bandSetStyleName
    type: string
    required: false
    description: Section view band set style whose band heights are taken off the sheet height; empty plans without bands (default "")
  - name: referenceSourceHandle
    type: string
    required: true
    description: Handle of the sampled section source whose lowest and highest points must fit, such as the existing ground surface
  - name: clearance
    type: double
    required: false
    description: Distance kept below the lowest point, for example for utilities projected later, 0 or more (default 2)
  - name: topClearance
    type: double
    required: false
    description: Distance kept above the highest point, 0 or more (default 0.5)
  - name: heightStep
    type: double
    required: false
    description: The planned elevation height is rounded down to a multiple of this, greater than 0 (default 0.5)
  - name: reservedHeightMm
    type: double
    required: false
    description: Paper height in millimetres kept free in the viewport besides the graph and bands, for what Civil 3D places above the graph (view title, annotation), 0 or more (default 0)
  - name: widthStep
    type: double
    required: false
    description: The planned left and right view widths are rounded up to a multiple of this, greater than 0 (default 1)
  - name: startStation
    type: double
    required: false
    accepts_station_key: true
    description: First station of the sample lines to plan; NaN means no lower bound (default NaN)
  - name: endStation
    type: double
    required: false
    accepts_station_key: true
    description: Last station of the sample lines to plan; NaN means no upper bound (default NaN)
---

## Code Template

```csharp
var sampleLineGroupHandle = "SAMPLE_LINE_GROUP_HANDLE";
var paperMmPerUnit = double.NaN;
var bandMmPerUnit = double.NaN;
var checkViewportHandle = "";
var templatePath = "";
var layoutNames = "";
var sectionViewStyleName = "";
var bandSetStyleName = "";
var referenceSourceHandle = "";
var clearance = 2.0;
var topClearance = 0.5;
var heightStep = 0.5;
var widthStep = 1.0;
var reservedHeightMm = 0.0;
var startStation = double.NaN;
var endStation = double.NaN;

var isHandle = new Func<string, bool>(value =>
    !string.IsNullOrWhiteSpace(value)
    && System.Text.RegularExpressions.Regex.IsMatch(value, "^[0-9A-Fa-f]{1,16}$"));
if (!isHandle(sampleLineGroupHandle) || !isHandle(referenceSourceHandle))
    return new { success = false, error = "sampleLineGroupHandle and referenceSourceHandle must be hexadecimal handles." };
if (string.IsNullOrWhiteSpace(templatePath) || templatePath.Length > 1024 || templatePath.Any(char.IsControl))
    return new { success = false, error = "templatePath is required." };
if (layoutNames == null || layoutNames.Length > 4000 || layoutNames.Any(char.IsControl)
    || string.IsNullOrWhiteSpace(sectionViewStyleName) || bandSetStyleName == null)
    return new { success = false, error = "layoutNames must be \"|\"-separated names, and sectionViewStyleName is required." };
if (!double.IsFinite(clearance) || clearance < 0 || clearance > 1000 || !double.IsFinite(topClearance) || topClearance < 0 || topClearance > 1000
    || !double.IsFinite(heightStep) || heightStep <= 0 || heightStep > 100
    || !double.IsFinite(widthStep) || widthStep <= 0 || widthStep > 100
    || !double.IsFinite(reservedHeightMm) || reservedHeightMm < 0 || reservedHeightMm > 1000)
    return new { success = false, error = "clearance, topClearance and reservedHeightMm must be 0..1000, heightStep and widthStep greater than 0, at most 100." };
if (double.IsInfinity(startStation) || double.IsInfinity(endStation))
    return new { success = false, error = "startStation and endStation must be finite or NaN." };
if (new[] { paperMmPerUnit, bandMmPerUnit }.Any(v => !double.IsNaN(v) && (!double.IsFinite(v) || v <= 0)))
    return new { success = false, error = "Use finite positive paperMmPerUnit and bandMmPerUnit or omit them." };
if (!double.IsNaN(paperMmPerUnit) && layoutNames.Split('|').Count(n => !string.IsNullOrWhiteSpace(n)) != 1)
    return new { success = false, error = "Select one layout for a paperMmPerUnit override." };

if (checkViewportHandle != "" && (!isHandle(checkViewportHandle) || layoutNames.Split('|').Count(n => !string.IsNullOrWhiteSpace(n)) != 1))
    return new { success = false, error = "Use one layout name and a hexadecimal checkViewportHandle." };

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
if (!double.IsFinite(modelMm)) return new { success = false, error = "Cannot determine the model length unit." };

if (!System.IO.File.Exists(templatePath))
    return new { success = false, error = "The template file does not exist.", templatePath };

ObjectId? ResolveId(string handle)
{
    try { return Database.GetObjectId(false, new Handle(System.Convert.ToInt64(handle, 16)), 0); }
    catch { return null; }
}

var groupId = ResolveId(sampleLineGroupHandle);
var group = groupId.HasValue ? Transaction.GetObject(groupId.Value, OpenMode.ForRead) as SampleLineGroup : null;
if (group == null || group.IsErased)
    return new { success = false, error = "sampleLineGroupHandle must identify an existing sample line group." };
var sourceId = ResolveId(referenceSourceHandle);
if (!sourceId.HasValue)
    return new { success = false, error = "referenceSourceHandle does not resolve." };

ObjectId LookupStyle(Func<ObjectId> lookup)
{
    try { return lookup(); }
    catch { return ObjectId.Null; }
}
var viewStyleId = LookupStyle(() => CivilDoc.Styles.SectionViewStyles[sectionViewStyleName]);
var bandSetId = bandSetStyleName == "" ? ObjectId.Null : LookupStyle(() => CivilDoc.Styles.SectionViewBandSetStyles[bandSetStyleName]);
if (viewStyleId.IsNull || (bandSetStyleName != "" && bandSetId.IsNull))
    return new { success = false, error = "The section view style or band set style does not exist.", sectionViewStyleName, bandSetStyleName };
var viewStyle = (Autodesk.Civil.DatabaseServices.Styles.SectionViewStyle)Transaction.GetObject(viewStyleId, OpenMode.ForRead);
var verticalExaggeration = viewStyle.GraphStyle.VerticalExaggeration;
if (!double.IsFinite(verticalExaggeration) || verticalExaggeration <= 0)
    return new { success = false, error = "The section view style has no usable vertical exaggeration." };

// Return raw evidence when band dimensions need calibration.
var bandsPaperMm = 0.0;
var bands = new List<object>();
if (!bandSetId.IsNull)
{
    var bandSet = (Autodesk.Civil.DatabaseServices.Styles.SectionViewBandSetStyle)Transaction.GetObject(bandSetId, OpenMode.ForRead);
    foreach (var (location, items) in new[] { ("bottom", bandSet.GetBottomBandSetItems()), ("top", bandSet.GetTopBandSetItems()) })
        foreach (Autodesk.Civil.DatabaseServices.Styles.BandSetItem item in items)
        {
            var bandStyle = (Autodesk.Civil.DatabaseServices.Styles.BandStyle)Transaction.GetObject(item.BandStyleId, OpenMode.ForRead);
            if (bandMm.HasValue) bandsPaperMm += (bandStyle.BandHeight + item.Gap) * bandMm.Value;
            bands.Add(new { location, name = bandStyle.Name, rawHeight = bandStyle.BandHeight, rawGap = item.Gap,
                heightMm = bandStyle.BandHeight * bandMm, gapMm = item.Gap * bandMm });
        }
    if (bands.Count > 0 && !bandMm.HasValue)
        return new { success = false, error = "Supply bandMmPerUnit from a known plotted band height and its raw value.",
            drawingUnits = drawingUnits.ToString(), modelMm, bands };
    bandsPaperMm = Math.Max(0, bandsPaperMm);
}

// Sample lines: total width along the line and the reference section's range.
var lines = new List<(string name, double station, double width, double low, double high, double left, double right)>();
var missingSections = new List<object>();
foreach (ObjectId id in group.GetSampleLineIds())
{
    if (!(Transaction.GetObject(id, OpenMode.ForRead) is SampleLine line) || line.IsErased) continue;
    if ((!double.IsNaN(startStation) && line.Station < startStation - 1e-6)
        || (!double.IsNaN(endStation) && line.Station > endStation + 1e-6)) continue;
    var width = 0.0;
    for (var k = 1; k < line.Vertices.Count; k++)
        width += line.Vertices[k - 1].Location.DistanceTo(line.Vertices[k].Location);
    var sectionId = line.GetSectionId(sourceId.Value);
    var section = sectionId.IsNull ? null : Transaction.GetObject(sectionId, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Section;
    if (section == null || !double.IsFinite(section.MinmumElevation) || !double.IsFinite(section.MaximumElevation)
        || Math.Abs(section.MinmumElevation) > 1e6 || Math.Abs(section.MaximumElevation) > 1e6)
    {
        missingSections.Add(new { line.Name, line.Station });
        continue;
    }
    // Offsets of the sampled reference section: left is negative, right positive.
    var left = double.IsFinite(section.LeftOffset) ? Math.Max(0, -section.LeftOffset) : 0;
    var right = double.IsFinite(section.RightOffset) ? Math.Max(0, section.RightOffset) : 0;
    lines.Add((line.Name, line.Station, width, section.MinmumElevation, section.MaximumElevation, left, right));
}
if (lines.Count == 0)
    return new { success = false, error = "No sample line in the range has a section of the reference source.", missingSections };

// Use the model viewport geometry from the selected template layout.
var wanted = new HashSet<string>(layoutNames.Split('|').Select(n => n.Trim()).Where(n => n != ""), StringComparer.OrdinalIgnoreCase);
var sheets = new List<(string layout, double vpWidthMm, double vpHeightMm, double mmPerModelUnit, double layoutMm, string handle, int count, bool clipped)>();
var skipped = new List<object>();
var paperLayouts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
try
{
    using (var side = new Database(false, true))
    {
        side.ReadDwgFile(templatePath, Autodesk.AutoCAD.DatabaseServices.FileOpenMode.OpenForReadAndAllShare, true, null);
        using (var tr = side.TransactionManager.StartTransaction())
        {
            var layouts = (DBDictionary)tr.GetObject(side.LayoutDictionaryId, OpenMode.ForRead);
            foreach (DBDictionaryEntry entry in layouts)
            {
                var layout = (Layout)tr.GetObject(entry.Value, OpenMode.ForRead);
                if (layout.ModelType) continue;
                paperLayouts.Add(layout.LayoutName);
                if (wanted.Count > 0 && !wanted.Contains(layout.LayoutName)) continue;
                var selection = CheckViewport(layout, id => (Viewport)tr.GetObject(id, OpenMode.ForRead));
                var modelViewport = selection.model;
                if (modelViewport == null)
                {
                    skipped.Add(new { layout = layout.LayoutName, selection.reason, selection.choices });
                    continue;
                }
                var mm = LayoutMm(layout);
                if (!mm.HasValue)
                {
                    skipped.Add(new { layout = layout.LayoutName, reason = "Check the plot scale and supply paperMmPerUnit for this layout.",
                        paperUnits = layout.PlotPaperUnits.ToString() });
                    continue;
                }
                sheets.Add((layout.LayoutName, modelViewport.Width * mm.Value, modelViewport.Height * mm.Value,
                    modelViewport.CustomScale * mm.Value, mm.Value,
                    modelViewport.Handle.ToString(), selection.count, modelViewport.NonRectClipOn));
            }
            tr.Commit();
        }
    }
}
catch (System.Exception ex)
{
    return new { success = false, error = "The template could not be read.", templatePath, detail = ex.Message };
}
var unknownLayouts = wanted.Where(n => !paperLayouts.Contains(n)).ToList();
if (sheets.Count == 0)
    return new { success = false, error = "No usable layout yet. Check skipped for viewport choices, scales and paper units.", skipped, unknownLayouts, available = paperLayouts.ToList() };

var maxRelief = lines.Max(l => l.high - l.low);
var maxWidth = lines.Max(l => l.width);
// One offset range for the whole group: every view is as wide as the widest left plus the widest right side.
var leftWidth = Math.Ceiling(lines.Max(l => l.left) / widthStep - 1e-9) * widthStep;
var rightWidth = Math.Ceiling(lines.Max(l => l.right) / widthStep - 1e-9) * widthStep;
var groupWidth = leftWidth + rightWidth;
var plans = new List<(double customScale, double area, object plan, bool fitsAll)>();
foreach (var sheet in sheets)
{
    // Compare physical paper sizes and rates across mixed-unit layouts.
    var modelWidth = sheet.vpWidthMm / sheet.mmPerModelUnit;
    var modelHeight = sheet.vpHeightMm / sheet.mmPerModelUnit;
    var bandsModel = bandsPaperMm / sheet.mmPerModelUnit;
    var graphHeight = modelHeight - bandsModel - reservedHeightMm / sheet.mmPerModelUnit;
    var height = graphHeight > 0 ? Math.Floor(graphHeight / verticalExaggeration / heightStep + 1e-9) * heightStep : 0;
    var checks = lines
        .Select(l => new { l.name, l.station, l.width, needed = (l.high - l.low) + clearance + topClearance })
        .Select(l => new { l.name, l.station, l.width, l.needed, wide = l.width > modelWidth + 1e-6, tall = l.needed > height + 1e-6 })
        .ToList();
    var notFitting = checks.Where(l => l.wide || l.tall).OrderBy(l => l.station)
        .Select(l => new { l.name, l.station, l.width, l.needed, reason = l.wide && l.tall ? "width and height" : l.wide ? "width" : "height" })
        .ToList();
    var widthKnown = groupWidth > 0;
    var tooWide = groupWidth > modelWidth + 1e-6;
    bool? fitsAll = height <= 0 || notFitting.Count != 0 || tooWide ? false
        : sheet.clipped || missingSections.Count > 0 || !widthKnown ? (bool?)null : true;
    var creation = new Dictionary<string, object> { ["layoutName"] = sheet.layout, ["elevationHeight"] = height,
        ["sectionViewStyleName"] = sectionViewStyleName, ["bandSetStyleName"] = bandSetStyleName };
    if (checkViewportHandle != "") creation["checkViewportHandle"] = sheet.handle;
    if (!double.IsNaN(paperMmPerUnit)) creation["paperMmPerUnit"] = paperMmPerUnit;
    if (!double.IsNaN(bandMmPerUnit)) creation["bandMmPerUnit"] = bandMmPerUnit;
    plans.Add((sheet.mmPerModelUnit, sheet.vpWidthMm * sheet.vpHeightMm, new {
        layout = sheet.layout,
        checkViewportHandle = sheet.handle, modelViewports = sheet.count, clipped = sheet.clipped,
        viewportMm = new { width = sheet.vpWidthMm, height = sheet.vpHeightMm },
        scale = ScaleText(modelMm, sheet.mmPerModelUnit), paperMmPerUnit = sheet.layoutMm,
        modelViewport = new { width = modelWidth, height = modelHeight },
        bandsModelHeight = bandsModel,
        viewWidth = modelWidth,
        elevationHeight = height,
        fitsAll,
        fittingCount = lines.Count - notFitting.Count,
        notFittingCount = notFitting.Count,
        tooWideCount = checks.Count(l => l.wide),
        tooTallCount = checks.Count(l => l.tall),
        notFitting = notFitting.Take(10).ToList(),
        groupWidthFits = groupWidth > 0 && groupWidth <= modelWidth + 1e-6,
        widthParams = groupWidth > 0 && groupWidth <= modelWidth + 1e-6 ? new { leftWidth, rightWidth } : null,
        createParams = height > 0 ? creation : null,
        shiftParams = height > 0 ? new { mode = "belowLowest", clearance, height, referenceSourceHandle } : null
    }, fitsAll == true));
}
// The most detailed scale first, then the smallest sheet.
var ordered = plans.OrderByDescending(p => p.customScale).ThenBy(p => p.area).ToList();
var recommended = ordered.Where(p => p.fitsAll).Select(p => p.plan).FirstOrDefault();

return new {
    success = true,
    drawingUnits = drawingUnits.ToString(), modelMm, bandMmPerUnit = bandMm,
    sampleLineGroup = new { name = group.Name, handle = group.Handle.ToString() },
    sectionViewStyle = new { name = viewStyle.Name, verticalExaggeration },
    bandSet = bandSetId.IsNull ? null : new { name = bandSetStyleName, totalHeightMm = bandsPaperMm, bands },
    clearance,
    topClearance,
    reservedHeightMm,
    sampleLines = new { count = lines.Count, maxWidth, maxRelief, maxNeeded = maxRelief + clearance + topClearance },
    groupOffsets = new { leftWidth, rightWidth, width = groupWidth, widthStep },
    missingSections,
    recommended,
    sheets = ordered.Select(p => p.plan).ToList(),
    skipped,
    unknownLayouts
};
```

## Usage Notes

- This is a read-only template: run it with `civil3d_query` after confirming the drawing identity. The template file is opened as a separate read-only database and is never changed.
- For each candidate layout it reads the model viewport and its scale, then works out the view width and the elevation height that fit: the viewport height in model units minus the band set's heights and `reservedHeightMm`, divided by the view style's vertical exaggeration, rounded down to `heightStep`.
- `reservedHeightMm` is paper height that Civil 3D keeps besides the graph and bands. In a live A3 1:100 test with a bottom-titled view style it placed the graph top 12 mm below the viewport top; without that reserve the lowest band left the viewport by 10 mm. The amount depends on the view style, so confirm it with the `sheetFit` result of `create_section_view_group`.
- `recommended` is the plan at the most detailed scale on which every line and the group width fit, and of those the smallest sheet; `createParams` give its `layoutName` and `elevationHeight` for `create_section_view_group`.
- A sample line fits a sheet when its width (along its vertices) fits the view width and its reference section's relief plus `clearance` below and `topClearance` above fits the elevation height. `tooWideCount` and `tooTallCount` count the misses, and `notFitting` lists the first 10 with the reason.
- Choosing between, say, A4 portrait, A4 landscape and A3 landscape is still an engineering decision: a wider sheet allows wider sample lines, a taller one more relief or utilities.
- `groupOffsets` is one offset range for the whole group: the widest left and the widest right side of the reference sections, each rounded up to `widthStep`. With these widths every view is equally wide, so a sheet takes the group only when `groupWidthFits`; then `widthParams` are the `leftWidth`/`rightWidth` for `create_section_view_group`. A sheet can fit every line by its own width and still miss `groupWidthFits` when the widest sides belong to different lines.
- Layouts without a scaled model viewport, such as cover sheets, are listed in `skipped` and never planned.
- `shiftParams` are the values for `shift_section_view_elevations` (`mode: "belowLowest"` with `clearance` and `height`) after the views exist. Create the views first with `create_section_view_group` using `createParams` and `widthParams`: the sheet layout is made from the views' size at creation, so the height must be set there and only the datum moved afterwards.
- The drawing's annotation scale must equal the layout's scale before the views are created; Civil 3D sizes the sheet frames from it.
- Sheets come from the template's viewport geometry and scale, not from layout or file names, so a renamed template or added sheet sizes need no change here; only `templatePath` and `layoutNames` follow them.
- Limits:
  - The check assumes a single model viewport or equivalent rectangular windows. When their dimensions, scales or clipping differ, inspect `skipped[].choices` and repeat with one `layoutNames` value and its `checkViewportHandle`. Dimensions in choices are layout units. Civil places by layout. The selected handle controls checks only.
  - A clipped viewport gives an outer bound. Missing reference sections, unknown group width or nonrectangular clipping prevent a positive `fitsAll` and a recommendation. A proven overflow still gives false. Review `missingSections` and verify the actual plot.
  - The model uses Civil metres or the selected foot definition. Millimetre and inch paper are converted per layout for 1 to 1 page setups. For other scales verify physical `paperMmPerUnit` and select one layout. A band's raw unit is independent. The metre default comes from measured metric templates. For feet, divide a known plotted band height in mm by its raw height and verify the same factor for gaps before supplying `bandMmPerUnit`. Confirm custom layouts in Civil.
  - The view title, axis labels and grid annotation outside the graph are not counted, so keep some `topClearance` and check the result in a plot preview.
- Office conventions such as the usual template, clearance and preferred styles belong to the caller's own instructions; this recipe only takes them as parameters.
