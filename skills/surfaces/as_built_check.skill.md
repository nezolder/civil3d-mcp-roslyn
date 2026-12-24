---
name: as_built_check
category: surfaces
description: Compare as-built survey points (AutoCAD points, survey blocks, also inside xrefs or in a separate DWG, and COGO points) with a design surface, list the height deviations against tolerances with statistics by code, layer or station range, and optionally check the offset of an edge from its alignment
requires_write: false
aliases: ["megvalósult és tervezett állapot összevetése", "megvalósulási felmérés eltérése a tervezett felülettől", "bemért pontok magassági eltérése a tervtől tűréssel", "réteg magassági ellenőrzése felmért pontokból", "as-built survey points against the design surface", "height deviation report with tolerances", "surveyed kerb edge offset from the design alignment"]
workflow_tags: ["audit", "quality_control", "source_state"]
tested_civil_version: "2025"
validation_summary: "Live in Civil 3D 2025: planted deviations found within 0.2 mm for points, blocks, COGO points, a closed survey DWG and a moved xref; tolerances, offsets and groups as expected. Real surveys and curved surfaces unverified live."
parameters:
  - name: designSurfaceHandle
    type: string
    required: true
    description: Hex handle of the TIN or grid surface with the design heights
  - name: designShift
    type: double
    required: false
    description: Added to the design height, for example -0.04 when a layer 4 cm below the surface was measured (default 0)
  - name: surveyDrawingPath
    type: string
    required: false
    description: Full path of a DWG that holds the survey, read from disk; empty reads the current drawing (default "")
  - name: includePoints
    type: bool
    required: false
    description: Read AutoCAD point objects (POINT) of model space (default true)
  - name: includeBlocks
    type: bool
    required: false
    description: Read block references of model space at their insertion points (default true)
  - name: includeXrefs
    type: bool
    required: false
    description: Also read points and blocks inside attached, loaded xrefs of the current drawing (default true)
  - name: includeCogoPoints
    type: bool
    required: false
    description: Also read COGO points, with the raw description as their code (default true)
  - name: pointGroupNames
    type: array
    required: false
    description: Keep only the COGO points of these point groups (default all)
  - name: layerFilter
    type: string
    required: false
    description: Layer patterns separated by "|", with * and ? wildcards; xref layers also match without their prefix; empty keeps every layer (default "")
  - name: blockNames
    type: string
    required: false
    description: Block name patterns separated by "|"; empty keeps every block (default "")
  - name: codeAttributeTag
    type: string
    required: false
    description: Tag of the block attribute with the survey code (default "")
  - name: codes
    type: array
    required: false
    description: Exact codes to keep, for example only the points measured on the layer to check (default all)
  - name: nameAttributeTag
    type: string
    required: false
    description: Tag of the block attribute with the point number, shown in the rows (default "")
  - name: elevationAttributeTag
    type: string
    required: false
    description: Tag of the block attribute with the height, for surveys drawn flat; empty uses the geometry's Z (default "")
  - name: lowerTolerance
    type: double
    required: false
    description: Lowest allowed measured minus design height, for example -0.01 (default none)
  - name: upperTolerance
    type: double
    required: false
    description: Highest allowed measured minus design height (default none)
  - name: outlierLimit
    type: double
    required: false
    description: Points that differ by more than this are listed as outliers and left out of the statistics, because they were probably not measured on this surface (default none)
  - name: alignmentHandle
    type: string
    required: false
    description: Hex handle of an alignment for the station and offset of the points and for the limits below (default none)
  - name: startStation
    type: double
    required: false
    description: First raw station to keep (default the start of the alignment)
  - name: endStation
    type: double
    required: false
    description: Last raw station to keep (default the end of the alignment)
  - name: minOffset
    type: double
    required: false
    description: Lowest offset to keep, left is negative (default none)
  - name: maxOffset
    type: double
    required: false
    description: Highest offset to keep (default none)
  - name: expectedOffset
    type: double
    required: false
    description: Offset the points should have, for the plan position of an edge; 0 with the alignment of that edge (default no check)
  - name: offsetTolerance
    type: double
    required: false
    description: Allowed difference from expectedOffset to either side (default none)
  - name: groupBy
    type: string
    required: false
    description: Statistics by none, code, layer or station (default "none")
  - name: stationInterval
    type: double
    required: false
    description: Length of a station group (default 50)
  - name: view
    type: string
    required: false
    description: problems lists points out of tolerance and outliers (all points without tolerances), all lists every compared point, noDesign the points without a design height (default "problems")
  - name: sortBy
    type: string
    required: false
    description: deviation (largest first) or station (needs an alignment) (default "deviation")
  - name: saveRows
    type: bool
    required: false
    description: Also save every compared point to a result file, for a report (default false)
  - name: scanLimit
    type: int
    required: false
    description: Maximum objects read, 1 to 500000 (default 200000)
  - name: rowOffset
    type: int
    required: false
    description: Skip rows on unchanged inputs (default 0)
  - name: limit
    type: int
    required: false
    description: Rows to return, 1 to 500 (default 50)
---

## Code Template

```csharp
var designSurfaceHandle = "DESIGN_SURFACE_HANDLE";
var designShift = 0.0;
var surveyDrawingPath = "";
var includePoints = true;
var includeBlocks = true;
var includeXrefs = true;
var includeCogoPoints = true;
var pointGroupNames = new string[] { };
var layerFilter = "";
var blockNames = "";
var codeAttributeTag = "";
var codes = new string[] { };
var nameAttributeTag = "";
var elevationAttributeTag = "";
var lowerTolerance = double.NaN;
var upperTolerance = double.NaN;
var outlierLimit = double.NaN;
var alignmentHandle = "";
var startStation = double.NaN;
var endStation = double.NaN;
var minOffset = double.NaN;
var maxOffset = double.NaN;
var expectedOffset = double.NaN;
var offsetTolerance = double.NaN;
var groupBy = "none";
var stationInterval = 50.0;
var view = "problems";
var sortBy = "deviation";
var saveRows = false;
var scanLimit = 200000;
var rowOffset = 0;
var limit = 50;

var invariant = System.Globalization.CultureInfo.InvariantCulture;
bool Given(double value) => !double.IsNaN(value);
var numbers = new[] { lowerTolerance, upperTolerance, outlierLimit, startStation, endStation, minOffset, maxOffset, expectedOffset, offsetTolerance };
if (numbers.Any(double.IsInfinity) || !double.IsFinite(designShift) || !double.IsFinite(stationInterval) || stationInterval <= 0)
    return new { success = false, error = "Use finite numbers and a stationInterval greater than 0." };
if (Given(lowerTolerance) && Given(upperTolerance) && lowerTolerance > upperTolerance)
    return new { success = false, error = "lowerTolerance must not be greater than upperTolerance; a lower limit is normally negative." };
if ((Given(outlierLimit) && outlierLimit <= 0) || (Given(offsetTolerance) && offsetTolerance < 0))
    return new { success = false, error = "outlierLimit must be greater than 0 and offsetTolerance not negative." };
if (Given(offsetTolerance) && !Given(expectedOffset))
    return new { success = false, error = "offsetTolerance needs expectedOffset." };
var useAlignment = !string.IsNullOrWhiteSpace(alignmentHandle);
if (!useAlignment && (new[] { startStation, endStation, minOffset, maxOffset, expectedOffset }.Any(Given) || groupBy == "station" || sortBy == "station"))
    return new { success = false, error = "Stations and offsets need alignmentHandle." };
if (!new[] { "none", "code", "layer", "station" }.Contains(groupBy) || !new[] { "problems", "all", "noDesign" }.Contains(view)
    || !new[] { "deviation", "station" }.Contains(sortBy))
    return new { success = false, error = "groupBy is none, code, layer or station; view is problems, all or noDesign; sortBy is deviation or station." };
if (scanLimit < 1 || scanLimit > 500000 || rowOffset < 0 || limit < 1 || limit > 500)
    return new { success = false, error = "scanLimit must be 1-500000, rowOffset nonnegative and limit 1-500." };
if (!includePoints && !includeBlocks && !includeCogoPoints)
    return new { success = false, error = "Switch on at least one of points, blocks and COGO points." };
var codeTag = (codeAttributeTag ?? "").Trim();
var nameTag = (nameAttributeTag ?? "").Trim();
var heightTag = (elevationAttributeTag ?? "").Trim();
var keptCodes = new HashSet<string>(codes ?? new string[] { }, StringComparer.Ordinal);
var groupNames = (pointGroupNames ?? new string[] { }).ToHashSet(StringComparer.OrdinalIgnoreCase);
var surveyPath = (surveyDrawingPath ?? "").Trim();
if (surveyPath.Length > 0 && (!System.IO.Path.IsPathRooted(surveyPath)
    || !string.Equals(System.IO.Path.GetExtension(surveyPath), ".dwg", StringComparison.OrdinalIgnoreCase)))
    return new { success = false, error = "surveyDrawingPath must be the full path of a .dwg file." };

Func<string, bool> Patterns(string text)
{
    var list = (text ?? "").Split('|').Select(p => p.Trim()).Where(p => p.Length > 0)
        .Select(p => new System.Text.RegularExpressions.Regex("^" + System.Text.RegularExpressions.Regex.Escape(p).Replace("\\*", ".*").Replace("\\?", ".") + "$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)).ToArray();
    return name =>
    {
        var full = name ?? "";
        return list.Length == 0 || list.Any(p => p.IsMatch(full) || p.IsMatch(full.Substring(full.LastIndexOf('|') + 1)));
    };
}
var layerMatches = Patterns(layerFilter);
var blockMatches = Patterns(blockNames);

// Host access starts here.
ObjectId Resolve(string text) =>
    long.TryParse((text ?? "").Trim(), System.Globalization.NumberStyles.HexNumber, invariant, out var value) && value > 0
        && Database.TryGetObjectId(new Handle(value), out var id) && !id.IsErased ? id : ObjectId.Null;
var designId = Resolve(designSurfaceHandle);
var design = designId.IsNull ? null : Transaction.GetObject(designId, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Surface;
if (design == null || !(design is TinSurface || design is GridSurface))
    return new { success = false, error = "designSurfaceHandle must identify a TIN or grid surface (not a volume surface)." };
var alignmentId = useAlignment ? Resolve(alignmentHandle) : ObjectId.Null;
var alignment = alignmentId.IsNull ? null : Transaction.GetObject(alignmentId, OpenMode.ForRead) as Alignment;
if (useAlignment && alignment == null) return new { success = false, error = "alignmentHandle must identify an alignment." };
if (surveyPath.Length > 0 && !System.IO.File.Exists(surveyPath))
    return new { success = false, error = "The survey drawing was not found.", surveyDrawingPath = surveyPath };

var warnings = new List<string>();
try
{
    if (design is TinSurface tin && tin.IsOutOfDate) warnings.Add("The design surface is out of date; rebuild it before relying on the heights.");
    if (design.IsReferenceObject && (!design.IsReferenceValid || design.IsReferenceStale || !design.IsReferencedSourceExisting))
        warnings.Add("The data reference of the design surface is stale or broken.");
}
catch (System.Exception ex) when (ex is not OperationCanceledException) { warnings.Add("The state of the design surface could not be read."); }

// Measured points. A block and a point on the same spot are one measured point.
var points = new List<(double x, double y, double? z, string name, string code, string layer, string source)>();
var spots = new Dictionary<(long, long), int>();
var layerCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
var xrefsRead = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
var xrefsMissing = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
var xrefsScaled = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
int scanned = 0, filtered = 0, duplicates = 0, heightConflicts = 0, unreadable = 0;
var complete = true;
bool Next()
{
    if (scanned >= scanLimit) { complete = false; return false; }
    scanned++;
    return true;
}
// A height of exactly zero in its own drawing is a flat drawing, not a measurement, wherever an xref then puts it.
double? Height(double own, double here) => own == 0 ? (double?)null : here;
void Collect(Point3d at, double? z, string name, string code, string layer, string source)
{
    layerCounts[layer] = layerCounts.TryGetValue(layer, out var seen) ? seen + 1 : 1;
    if (z.HasValue && !double.IsFinite(z.Value)) z = null;
    var spot = ((long)Math.Round(at.X * 1000), (long)Math.Round(at.Y * 1000));
    if (!spots.TryGetValue(spot, out var first))
    {
        spots[spot] = points.Count;
        points.Add((at.X, at.Y, z, name, code, layer, source));
        return;
    }
    duplicates++;
    var kept = points[first];
    if (kept.z.HasValue && z.HasValue && Math.Abs(kept.z.Value - z.Value) > 1e-3) { heightConflicts++; return; }
    // The object with the height comes first; the other one can still give the name and the code.
    if (!kept.z.HasValue && z.HasValue) points[first] = (kept.x, kept.y, z, name.Length > 0 ? name : kept.name, code.Length > 0 ? code : kept.code, layer, source);
    else points[first] = (kept.x, kept.y, kept.z, kept.name.Length > 0 ? kept.name : name, kept.code.Length > 0 ? kept.code : code, kept.layer, kept.source);
}
void Walk(Transaction tr, ObjectId ownerId, Matrix3d transform, int depth, string prefix)
{
    foreach (ObjectId id in (BlockTableRecord)tr.GetObject(ownerId, OpenMode.ForRead))
    {
        if (!Next()) return;
        var entity = tr.GetObject(id, OpenMode.ForRead) as Autodesk.AutoCAD.DatabaseServices.Entity;
        if (entity is DBPoint point)
        {
            if (!includePoints) continue;
            // A bare point has no code and, when the height is an attribute, no height.
            if (!layerMatches(point.Layer) || keptCodes.Count > 0) { filtered++; continue; }
            var at = point.Position.TransformBy(transform);
            Collect(at, heightTag.Length == 0 ? Height(point.Position.Z, at.Z) : (double?)null, "", "", point.Layer, prefix + point.Handle.ToString());
        }
        else if (entity is BlockReference block)
        {
            var record = (BlockTableRecord)tr.GetObject(block.BlockTableRecord, OpenMode.ForRead);
            if (record.IsFromExternalReference || record.IsFromOverlayReference)
            {
                if (!includeXrefs) continue;
                if (surveyPath.Length > 0 || depth >= 4 || !record.IsResolved || record.XrefStatus == XrefStatus.Unloaded
                    || record.XrefStatus == XrefStatus.FileNotFound || record.XrefStatus == XrefStatus.Unresolved)
                { xrefsMissing.Add(record.Name); continue; }
                xrefsRead.Add(record.Name);
                var inner = transform * block.BlockTransform;
                var rise = new Point3d(0, 0, 1).TransformBy(inner).Z - new Point3d(0, 0, 0).TransformBy(inner).Z;
                if (heightTag.Length > 0 && Math.Abs(rise - 1) > 1e-9) xrefsScaled.Add(record.Name);
                Walk(tr, record.ObjectId, inner, depth + 1, record.Name + ":");
                continue;
            }
            if (!includeBlocks) continue;
            var blockName = block.IsDynamicBlock && !block.DynamicBlockTableRecord.IsNull
                ? ((BlockTableRecord)tr.GetObject(block.DynamicBlockTableRecord, OpenMode.ForRead)).Name : record.Name;
            if (!blockMatches(blockName) || !layerMatches(block.Layer)) { filtered++; continue; }
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (ObjectId attributeId in block.AttributeCollection)
                if (tr.GetObject(attributeId, OpenMode.ForRead) is AttributeReference attribute) values[(attribute.Tag ?? "").Trim()] = attribute.TextString ?? "";
            string Value(string tag) => tag.Length > 0 && values.TryGetValue(tag, out var text) ? text : "";
            var code = Value(codeTag);
            if (keptCodes.Count > 0 && !keptCodes.Contains(code)) { filtered++; continue; }
            // A written height belongs to the drawing of the block, so it moves with the xref like a Z does.
            double? own = heightTag.Length == 0 ? block.Position.Z : double.TryParse(Value(heightTag).Trim().Replace(',', '.'),
                System.Globalization.NumberStyles.Float, invariant, out var written) ? written : (double?)null;
            var at = new Point3d(block.Position.X, block.Position.Y, own ?? block.Position.Z).TransformBy(transform);
            Collect(at, own.HasValue ? Height(own.Value, at.Z) : null, Value(nameTag), code, block.Layer, prefix + block.Handle.ToString());
        }
    }
}
object ReadSurvey(Database db, Transaction tr, CivilDocument doc)
{
    if (includePoints || includeBlocks) Walk(tr, SymbolUtilityServices.GetBlockModelSpaceId(db), Matrix3d.Identity, 0, "");
    if (!includeCogoPoints || !complete || (doc == null && groupNames.Count == 0)) return null;
    if (doc == null) return new { success = false, error = "The survey drawing holds no Civil 3D data, so it has no point groups." };
    HashSet<uint> allowed = null;
    if (groupNames.Count > 0)
    {
        allowed = new HashSet<uint>();
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var available = new List<string>();
        foreach (ObjectId id in doc.PointGroups)
        {
            var group = (PointGroup)tr.GetObject(id, OpenMode.ForRead);
            available.Add(group.Name);
            if (!groupNames.Contains(group.Name)) continue;
            found.Add(group.Name);
            allowed.UnionWith(group.GetPointNumbers());
            if (group.IsOutOfDate) warnings.Add("Point group '" + group.Name + "' is out of date; its last stored list was used.");
        }
        if (found.Count < groupNames.Count) return new { success = false, error = "Unknown point group.", unknown = groupNames.Except(found, StringComparer.OrdinalIgnoreCase), available };
    }
    foreach (ObjectId id in doc.CogoPoints)
    {
        if (!Next()) break;
        try
        {
            var cogo = (CogoPoint)tr.GetObject(id, OpenMode.ForRead);
            var code = cogo.RawDescription ?? "";
            if ((allowed != null && !allowed.Contains(cogo.PointNumber)) || (keptCodes.Count > 0 && !keptCodes.Contains(code)) || !layerMatches(cogo.Layer)) { filtered++; continue; }
            Collect(new Point3d(cogo.Easting, cogo.Northing, cogo.Elevation), Height(cogo.Elevation, cogo.Elevation), cogo.PointNumber.ToString(invariant), code, cogo.Layer, "#" + cogo.PointNumber.ToString(invariant));
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { unreadable++; }
    }
    return null;
}
object failure;
if (surveyPath.Length == 0) failure = ReadSurvey(Database, Transaction, CivilDoc);
else
{
    using (var side = new Database(false, true))
    {
        side.ReadDwgFile(surveyPath, FileOpenMode.OpenForReadAndAllShare, true, null);
        side.CloseInput(true);
        // A plain AutoCAD drawing has points and blocks, but no COGO points.
        CivilDocument sideDocument = null;
        try { if (includeCogoPoints) sideDocument = CivilDocument.GetCivilDocument(side); }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { }
        using (var tr = side.TransactionManager.StartOpenCloseTransaction())
        {
            failure = ReadSurvey(side, tr, sideDocument);
            tr.Commit();
        }
    }
}
if (failure != null) return failure;
if (!complete) warnings.Add("Only the first " + scanLimit.ToString(invariant) + " objects were read; the result is not complete.");
if (xrefsMissing.Count > 0) warnings.Add("Xrefs that were not read: " + string.Join(", ", xrefsMissing.Take(10)) + (surveyPath.Length > 0 ? ". Attached drawings of a separate survey file are not read; give that file itself." : "."));
if (xrefsScaled.Count > 0) warnings.Add("Xrefs with a vertical scale: " + string.Join(", ", xrefsScaled.Take(10)) + ". The heights written in their blocks were scaled too; check that they are in the unit of that drawing.");
if (heightConflicts > 0) warnings.Add(heightConflicts.ToString(invariant) + " spots carry two different heights; the first was used.");

// Position along the alignment, then the design height.
string StationText(double raw)
{
    try { return alignment.GetStationStringWithEquations(raw); }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { return raw.ToString("0.000", invariant); }
}
int withoutHeight = 0, outsideRange = 0, designErrors = 0;
var noDesign = new List<(double x, double y, double z, string name, string code, string layer, string source, double? station, double? offset)>();
var measured = new List<(int point, double design, double delta, double? station, double? offset, bool outlier, bool heightBad, bool offsetBad)>();
for (var i = 0; i < points.Count; i++)
{
    var p = points[i];
    if (!p.z.HasValue) { withoutHeight++; continue; }
    double? station = null, offset = null;
    if (alignment != null)
    {
        double s = 0, o = 0;
        try { alignment.StationOffset(p.x, p.y, ref s, ref o); }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { outsideRange++; continue; }
        if ((Given(startStation) && s < startStation) || (Given(endStation) && s > endStation) || (Given(minOffset) && o < minOffset) || (Given(maxOffset) && o > maxOffset))
        { outsideRange++; continue; }
        station = s;
        offset = o;
    }
    double level;
    try
    {
        level = design.FindElevationAtXY(p.x, p.y) + designShift;
        if (!double.IsFinite(level)) throw new InvalidOperationException();
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    {
        if (ex is not Autodesk.Civil.PointNotOnEntityException) designErrors++;
        noDesign.Add((p.x, p.y, p.z.Value, p.name, p.code, p.layer, p.source, station, offset));
        continue;
    }
    var delta = p.z.Value - level;
    var outlier = Given(outlierLimit) && Math.Abs(delta) > outlierLimit;
    // One tenth of a millimetre covers rounding at the limit.
    var heightBad = !outlier && ((Given(lowerTolerance) && delta < lowerTolerance - 1e-4) || (Given(upperTolerance) && delta > upperTolerance + 1e-4));
    var offsetBad = !outlier && Given(offsetTolerance) && Math.Abs(offset.Value - expectedOffset) > offsetTolerance + 1e-4;
    measured.Add((i, level, delta, station, offset, outlier, heightBad, offsetBad));
}

double Round(double value) => Math.Round(value, 4);
object Statistics(List<double> values)
{
    if (values.Count == 0) return null;
    var mean = values.Average();
    var absolute = values.Select(Math.Abs).OrderBy(v => v).ToList();
    return new { mean = Round(mean), min = Round(values.Min()), max = Round(values.Max()),
        standardDeviation = values.Count < 2 ? (double?)null : Round(Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / (values.Count - 1))),
        rootMeanSquare = Round(Math.Sqrt(values.Average(v => v * v))), absolute95 = Round(absolute[(int)Math.Ceiling(absolute.Count * 0.95) - 1]) };
}
var valid = measured.Where(m => !m.outlier).ToList();
var checkHeight = Given(lowerTolerance) || Given(upperTolerance);
var checkOffset = Given(offsetTolerance);
bool TooHigh(double delta) => Given(upperTolerance) && delta > upperTolerance;
object groups = null;
var groupCount = 0;
if (groupBy != "none")
{
    var firstStation = alignment == null ? 0 : alignment.StartingStation;
    var grouped = valid.GroupBy(m => groupBy == "code" ? points[m.point].code : groupBy == "layer" ? points[m.point].layer
        : (Math.Floor((m.station.Value - firstStation) / stationInterval + 1e-9)).ToString("0000000000", invariant), StringComparer.Ordinal)
        .OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
    groupCount = grouped.Count;
    groups = grouped.Take(200).Select(g => new
    {
        group = groupBy != "station" ? (g.Key.Length > 0 ? g.Key : "(none)")
            : StationText(firstStation + double.Parse(g.Key, invariant) * stationInterval) + " - "
              + StationText(Math.Min(alignment.EndingStation, firstStation + (double.Parse(g.Key, invariant) + 1) * stationInterval)),
        points = g.Count(), outOfTolerance = checkHeight ? g.Count(m => m.heightBad) : (int?)null,
        offsetOutOfTolerance = checkOffset ? g.Count(m => m.offsetBad) : (int?)null, height = Statistics(g.Select(m => m.delta).ToList())
    }).ToList();
}
object Row((int point, double design, double delta, double? station, double? offset, bool outlier, bool heightBad, bool offsetBad) m)
{
    var p = points[m.point];
    var states = new List<string>();
    if (m.outlier) states.Add("outlier");
    if (m.heightBad) states.Add(TooHigh(m.delta) ? "above" : "below");
    if (m.offsetBad) states.Add("offset");
    return new
    {
        source = p.source, name = p.name.Length > 0 ? p.name : null, code = p.code.Length > 0 ? p.code : null, p.layer, x = Round(p.x), y = Round(p.y),
        station = m.station.HasValue ? StationText(m.station.Value) : null, rawStation = m.station.HasValue ? Round(m.station.Value) : (double?)null,
        offset = m.offset.HasValue ? Round(m.offset.Value) : (double?)null, measured = Round(p.z.Value), design = Round(m.design), deviation = Round(m.delta),
        offsetDeviation = m.offset.HasValue && Given(expectedOffset) ? Round(m.offset.Value - expectedOffset) : (double?)null,
        state = states.Count > 0 ? string.Join("+", states) : checkHeight || checkOffset ? "within" : null
    };
}
var ordered = (sortBy == "station" ? measured.OrderBy(m => m.station.Value).ThenBy(m => m.offset.Value)
    : measured.OrderByDescending(m => m.outlier).ThenByDescending(m => Math.Abs(m.delta))).ToList();
var showAll = view == "all" || (view == "problems" && !checkHeight && !checkOffset);
var chosen = showAll ? ordered : ordered.Where(m => m.outlier || m.heightBad || m.offsetBad).ToList();
var rowTotal = view == "noDesign" ? noDesign.Count : chosen.Count;
var rows = view == "noDesign"
    ? noDesign.Skip(rowOffset).Take(limit).Select(p => (object)new { p.source, p.name, p.code, p.layer, x = Round(p.x), y = Round(p.y), measured = Round(p.z),
        station = p.station.HasValue ? StationText(p.station.Value) : null, offset = p.offset.HasValue ? Round(p.offset.Value) : (double?)null }).ToList()
    : chosen.Skip(rowOffset).Take(limit).Select(Row).ToList();
object saved = null;
if (saveRows)
{
    if (ResultFilesEnabled) saved = SaveTable("as-built-check", ordered.Select(Row), compact: true);
    else warnings.Add("Result files are switched off, so the rows were not saved.");
}
var heightBadCount = valid.Count(m => m.heightBad);
var above = valid.Count(m => m.heightBad && TooHigh(m.delta));
var offsetBadCount = valid.Count(m => m.offsetBad);
var gaps = !complete || xrefsMissing.Count > 0 || unreadable > 0 || designErrors > 0;
return new
{
    success = true,
    status = measured.Count == 0 ? "nothingCompared" : gaps ? "partial" : !checkHeight && !checkOffset ? "inspection"
        : heightBadCount + offsetBadCount + (measured.Count - valid.Count) > 0 ? "findings" : "withinTolerance",
    drawing = new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid, storage = DrawingFile == null ? "active" : "saved" },
    designSurface = new { handle = design.Handle.ToString(), name = design.Name, shift = designShift },
    survey = new { drawing = surveyPath.Length > 0 ? surveyPath : "this drawing", objectsRead = scanned, complete, unreadable, points = points.Count, filteredOut = filtered, duplicates,
        xrefsRead = xrefsRead.ToList(), layers = layerCounts.OrderByDescending(l => l.Value).Take(20).Select(l => new { layer = l.Key, points = l.Value }) },
    alignment = alignment == null ? null : new { handle = alignment.Handle.ToString(), name = alignment.Name },
    deviation = "measured minus design; positive is higher than the design",
    counts = new { compared = valid.Count, outliers = measured.Count - valid.Count, withoutHeight, outsideDesignSurface = noDesign.Count - designErrors, designErrors, outsideRange,
        withinTolerance = checkHeight ? valid.Count - heightBadCount : (int?)null, above = checkHeight ? above : (int?)null, below = checkHeight ? heightBadCount - above : (int?)null,
        withinPercent = checkHeight && valid.Count > 0 ? Math.Round(100.0 * (valid.Count - heightBadCount) / valid.Count, 1) : (double?)null,
        offsetOutOfTolerance = checkOffset ? offsetBadCount : (int?)null },
    height = Statistics(valid.Select(m => m.delta).ToList()),
    offset = Given(expectedOffset) ? Statistics(valid.Select(m => m.offset.Value - expectedOffset).ToList()) : null,
    groupCount, groups, warnings, saved, rowTotal, rowOffset, rowsDelivered = rows.Count,
    nextRowOffset = rowOffset < rowTotal - rows.Count ? rowOffset + rows.Count : (int?)null, rows
};
```

## Usage Notes

- `deviation` is measured minus design, so a positive value means that it was built higher. Without tolerances the recipe only reports statistics and the largest deviations. The tolerances come from the specification of the job; none is built in.
- Choose the points of the surface to be checked first, by `layerFilter`, `codes` or `pointGroupNames`. Tops of kerbs, manholes and terrain points beside the road would otherwise count as deviations. `outlierLimit` separates what is clearly on something else; the outliers are counted and listed, never dropped silently.
- For a layer below the finished surface give the surface of that layer, or the top surface with a negative `designShift`. The shift is vertical and does not follow a widening of the lower layers.
- `surveyDrawingPath` reads a DWG from disk without opening it; a plain AutoCAD drawing is fine. Both drawings must use the same coordinate and height system; nothing is transformed. If every point falls outside the design surface, check this first.
- Points without a height and points drawn at exactly 0.000 are counted in `withoutHeight`. A survey drawn flat needs `elevationAttributeTag`. A height written in a block of an xref moves with the xref, like the Z of a point. When a point and a block lie on the same spot (1 mm), they count once, with the name and code that either of them has; with two different heights the first is used alone, and a warning says so.
- To check the plan position of an edge, give the alignment of that edge with `expectedOffset: 0` and `offsetTolerance`, and only the points of that edge. The offset is measured square to the alignment, left negative. Points before the start or after the end are counted in `outsideRange`.
- `partial` means that something was not read (`scanLimit`, xrefs that are unloaded or attached more than four levels deep, unreadable points). `nothingCompared` is not a good result: look at `counts`.
- `saveRows: true` saves every compared point for a report. To compare two surfaces without survey points use `road_samples` with several sources, or `create_tin_volume_surface` for quantities.
- The interpolated design height is the height of the triangle, so across a sharp edge between two breaklines the comparison is only as good as the triangulation.
