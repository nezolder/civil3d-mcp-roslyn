---
name: create_sample_lines
category: sections
description: Create perpendicular sample lines on an alignment at explicit stations, a regular interval and optionally geometry points, with set left and right widths, sampled sources and station-based names
requires_write: true
aliases: ["mintavonalak létrehozása szelvényenként", "create sample lines at stations with left and right swath widths", "mintavonal csoport keresztszelvényekhez", "sample lines from a station list or interval"]
workflow_tags: ["modeling", "drawing_view"]
tested_civil_version: "2025"
validation_summary: "Live 2025 on a copy covered 37 lines, saved and reopened with vertices, widths and ground sections. Source-specific styles and station labels tested offline only. Equations and skew lines unverified."
verify_after: "Use `section_inventory` to match the group and raw stations. Check widths, vertex coordinates and sampled source identities separately."
parameters:
  - name: alignmentHandle
    type: string
    required: true
    description: Hex handle of the alignment (without station equations)
  - name: groupName
    type: string
    required: true
    description: Sample line group name; an existing group of this name on the alignment is extended, otherwise a new one is created
  - name: leftWidth
    type: double
    required: true
    description: Width left of the alignment in drawing units, greater than 0 (sample line from offset -leftWidth)
  - name: rightWidth
    type: double
    required: true
    description: Width right of the alignment in drawing units, greater than 0 (sample line to offset +rightWidth)
  - name: stations
    type: array
    required: false
    description: Explicit (station, name) rows; an empty name uses the station-based name (default none)
  - name: interval
    type: double
    required: false
    description: Regular station interval; 0 adds none, otherwise stations at multiples of the interval plus the range ends (default 0)
  - name: rangeStart
    type: double
    required: false
    description: First station for interval and geometry points; NaN uses the alignment start (default NaN)
  - name: rangeEnd
    type: double
    required: false
    description: Last station for interval and geometry points; NaN uses the alignment end (default NaN)
  - name: includeGeometryPoints
    type: bool
    required: false
    description: Also add the alignment's geometry points (tangent, curve and spiral points) inside the range (default false)
  - name: sampledSources
    type: array
    required: false
    description: (handle, sectionStyleName) rows. Use a code set style for a corridor, a section style for surfaces, or an empty name to retain the style (default none)
  - name: namePrefix
    type: string
    required: false
    description: Prefix of generated names (default "SL_")
  - name: useCivilStationText
    type: bool
    required: false
    description: Use the alignment's Civil display string for generated station text, preserving local formatting. Default false uses a padded number.
  - name: nameDecimals
    type: int
    required: false
    description: Station decimals in generated names, 0 to 4 (default 2)
  - name: nameIntegerDigits
    type: int
    required: false
    description: Minimum integer digits of the station in generated names, zero padded, 0 to 6 (default 3, so 14.01 becomes 014.01)
---

## Code Template

```csharp
var alignmentHandle = "ALIGNMENT_HANDLE";
var groupName = "SAMPLE_LINE_GROUP_NAME";
var leftWidth = 0.0;
var rightWidth = 0.0;
var stations = new (double station, string name)[] { };
var interval = 0.0;
var rangeStart = double.NaN;
var rangeEnd = double.NaN;
var includeGeometryPoints = false;
var sampledSources = new (string handle, string sectionStyleName)[] { };
var namePrefix = "SL_";
var useCivilStationText = false;
var nameDecimals = 2;
var nameIntegerDigits = 3;
var tolerance = 1e-3;

var isHandle = new Func<string, bool>(value =>
    !string.IsNullOrWhiteSpace(value)
    && System.Text.RegularExpressions.Regex.IsMatch(value, "^[0-9A-Fa-f]{1,16}$"));
var isName = new Func<string, bool>(value =>
    !string.IsNullOrWhiteSpace(value) && value == value.Trim() && value.Length <= 255
    && !value.Any(char.IsControl));
if (!isHandle(alignmentHandle))
    return RejectWrite("alignmentHandle must be a hexadecimal handle.");
if (!isName(groupName) || groupName == "SAMPLE_LINE_GROUP_NAME")
    return RejectWrite("Configure a trimmed sample line group name.");
if (!double.IsFinite(leftWidth) || !double.IsFinite(rightWidth) || leftWidth <= 0 || rightWidth <= 0
    || leftWidth > 1000 || rightWidth > 1000)
    return RejectWrite("leftWidth and rightWidth must be greater than 0 and at most 1000.");
if (!double.IsFinite(interval) || interval < 0 || (interval > 0 && interval < 0.1))
    return RejectWrite("interval must be 0 or at least 0.1.");
if (double.IsInfinity(rangeStart) || double.IsInfinity(rangeEnd))
    return RejectWrite("rangeStart and rangeEnd must be finite or NaN.");
if (nameDecimals < 0 || nameDecimals > 4 || nameIntegerDigits < 0 || nameIntegerDigits > 6
    || namePrefix == null || namePrefix.Length > 100 || namePrefix.Any(char.IsControl))
    return RejectWrite("nameDecimals must be 0..4, nameIntegerDigits 0..6 and namePrefix at most 100 characters.");
if (stations == null || stations.Length > 1000
    || stations.Any(s => !double.IsFinite(s.station) || s.name == null || (s.name != "" && !isName(s.name))))
    return RejectWrite("stations must hold at most 1000 finite stations with empty or trimmed names.");
if (sampledSources == null || sampledSources.Length > 20
    || sampledSources.Any(s => !isHandle(s.handle) || s.sectionStyleName == null
        || (s.sectionStyleName != "" && !isName(s.sectionStyleName)))
    || sampledSources.Select(s => s.handle.ToUpperInvariant()).Distinct().Count() != sampledSources.Length)
    return RejectWrite("sampledSources must hold at most 20 distinct hexadecimal handles with empty or existing source style names.");

ObjectId? ResolveId(string handle)
{
    try { return Database.GetObjectId(false, new Handle(System.Convert.ToInt64(handle, 16)), 0); }
    catch { return null; }
}

var alignmentId = ResolveId(alignmentHandle);
var alignment = alignmentId.HasValue ? Transaction.GetObject(alignmentId.Value, OpenMode.ForRead) as Alignment : null;
if (alignment == null || alignment.IsErased)
    return RejectWrite("alignmentHandle must identify an existing alignment.");
if (alignment.StationEquations.Count != 0)
    return RejectWrite("Alignments with station equations are not supported; names and stations would be ambiguous.");

var firstStation = double.IsNaN(rangeStart) ? alignment.StartingStation : rangeStart;
var lastStation = double.IsNaN(rangeEnd) ? alignment.EndingStation : rangeEnd;
var inAlignment = new Func<double, bool>(s =>
    s >= alignment.StartingStation - 1e-6 && s <= alignment.EndingStation + 1e-6);
if (!inAlignment(firstStation) || !inAlignment(lastStation) || lastStation < firstStation)
    return RejectWrite("The station range must lie inside the alignment.", new { alignmentStart = alignment.StartingStation, alignmentEnd = alignment.EndingStation });

string FormatStation(double station)
{
    if (useCivilStationText)
    {
        try
        {
            var label = alignment.GetStationStringWithEquations(station);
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

// Requested stations keyed to 0.001 drawing unit; explicit rows win over generated ones.
var planned = new SortedDictionary<long, (double station, string name, string origin)>();
void Plan(double station, string name, string origin)
{
    var key = (long)Math.Round(station / tolerance);
    if (!planned.ContainsKey(key)) planned[key] = (station, name, origin);
}
foreach (var row in stations)
{
    if (!inAlignment(row.station))
        return RejectWrite($"Station {row.station} is outside the alignment.");
    Plan(row.station, row.name, "explicit");
}
if (interval > 0)
{
    Plan(firstStation, "", "range");
    for (var k = Math.Ceiling(firstStation / interval - 1e-9); k * interval <= lastStation + 1e-6; k++)
        Plan(Math.Min(k * interval, lastStation), "", "interval");
    Plan(lastStation, "", "range");
}
if (includeGeometryPoints)
{
    foreach (var point in alignment.GetStationSet(StationTypes.GeometryPoint))
        if (point.RawStation >= firstStation - 1e-6 && point.RawStation <= lastStation + 1e-6)
            Plan(point.RawStation, "", "geometry point");
}
if (planned.Count == 0)
    return RejectWrite("No stations: give stations, an interval or includeGeometryPoints.");
if (planned.Count > 1000)
    return RejectWrite("At most 1000 sample lines can be created in one run.", new { requested = planned.Count });

// Existing group of this name, its lines and names.
SampleLineGroup group = null;
foreach (ObjectId id in alignment.GetSampleLineGroupIds())
{
    var candidate = Transaction.GetObject(id, OpenMode.ForRead) as SampleLineGroup;
    if (candidate != null && !candidate.IsErased && candidate.Name.Equals(groupName, StringComparison.OrdinalIgnoreCase))
    {
        if (group != null) return RejectWrite("Several sample line groups match groupName. Verify the group before extending it.");
        group = candidate;
    }
}
var existingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
var existingStations = new List<double>();
if (group != null)
{
    foreach (ObjectId id in group.GetSampleLineIds())
    {
        if (Transaction.GetObject(id, OpenMode.ForRead) is SampleLine existing && !existing.IsErased)
        {
            existingNames.Add(existing.Name);
            existingStations.Add(existing.Station);
        }
    }
}

var skippedExisting = new List<object>();
var toCreate = new List<(double station, string name, string origin)>();
foreach (var item in planned.Values)
{
    if (existingStations.Any(s => Math.Abs(s - item.station) <= tolerance))
    {
        skippedExisting.Add(new { item.station, reason = "A sample line already exists at this station in the group." });
        continue;
    }
    var label = item.name == "" ? FormatStation(item.station) : item.name;
    var name = item.name == "" ? namePrefix + label : item.name;
    if (label == null || !isName(name))
        return RejectWrite("Cannot generate a valid sample line name. Use an explicit name.", new { item.station });
    toCreate.Add((item.station, name, item.origin));
}
var collisions = toCreate.GroupBy(c => c.name, StringComparer.OrdinalIgnoreCase)
    .Where(g => g.Count() > 1 || existingNames.Contains(g.Key)).Select(g => g.Key).ToList();
if (collisions.Count > 0)
    return RejectWrite("Sample line names would collide; use more nameDecimals or explicit names.", new { names = collisions });

// Resolve distinct objects before opening the group for write.
var wanted = new Dictionary<ObjectId, string>();
foreach (var source in sampledSources)
{
    var sourceId = ResolveId(source.handle);
    if (!sourceId.HasValue || sourceId.Value.IsNull || sourceId.Value.IsErased)
        return RejectWrite("A sampled source handle does not resolve.", new { source.handle });
    if (!wanted.TryAdd(sourceId.Value, source.sectionStyleName))
        return RejectWrite("A source is listed twice.", new { source.handle });
}

var groupCreated = group == null;
if (groupCreated)
{
    var newGroupId = SampleLineGroup.Create(groupName, alignment.ObjectId);
    group = (SampleLineGroup)Transaction.GetObject(newGroupId, OpenMode.ForWrite);
}
else
{
    group.UpgradeOpen();
}

// GetSectionSources requires write access. RejectWrite also rolls back a new group.
// Validate the actual source types and all style families before changing sampling.
var all = new List<SectionSource>();
foreach (SectionSource source in group.GetSectionSources()) all.Add(source);
var plan = new List<(SectionSource source, ObjectId styleId)>();
foreach (var pair in wanted)
{
    var candidates = all.Where(s => s.SourceId == pair.Key).ToList();
    if (candidates.Count > 1)
        return RejectWrite("Ambiguous section source handle.", new { handle = pair.Key.Handle.ToString(),
            types = candidates.Select(s => s.SourceType.ToString()).ToArray() });
    if (candidates.Count == 0)
        return RejectWrite(
            "An object is not among the section sources of this sample line group.",
            new { handle = pair.Key.Handle.ToString(), available = all.Select(s => new { name = s.SourceName, type = s.SourceType.ToString(), handle = s.SourceId.IsNull ? null : s.SourceId.Handle.ToString() }).ToList() });
    var source = candidates[0];
    var styleId = ObjectId.Null;
    if (pair.Value != "")
    {
        // Civil 3D does not let the style of a pipe network or grading source be set.
        if (source.SourceType == SectionSourceType.PipeNetwork || source.SourceType == SectionSourceType.Grading)
            return RejectWrite(
                "The style of a pipe network or grading source cannot be set; leave its styleName empty.",
                new { source = source.SourceName, type = source.SourceType.ToString() });
        // A corridor and its surface belong to different style families.
        var isCorridor = source.SourceType == SectionSourceType.Corridor;
        try { styleId = isCorridor ? CivilDoc.Styles.CodeSetStyles[pair.Value] : CivilDoc.Styles.SectionStyles[pair.Value]; }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { styleId = ObjectId.Null; }
        if (styleId.IsNull)
            return RejectWrite(
                isCorridor ? "The named code set style does not exist." : "The named section style does not exist.",
                new { styleName = pair.Value, family = isCorridor ? "codeSet" : "section", source = source.SourceName });
    }
    plan.Add((source, styleId));
}

foreach (var item in plan)
{
    if (!item.source.IsSampled) item.source.IsSampled = true;
    if (!item.styleId.IsNull && item.source.StyleId != item.styleId) item.source.StyleId = item.styleId;
    if (!item.source.IsSampled || (!item.styleId.IsNull && item.source.StyleId != item.styleId))
        throw new InvalidOperationException("The section source did not retain the requested sampling state or style.");
}

var created = new List<object>();
foreach (var item in toCreate)
{
    double leftX = 0, leftY = 0, centerX = 0, centerY = 0, rightX = 0, rightY = 0;
    try
    {
        alignment.PointLocation(item.station, -leftWidth, ref leftX, ref leftY);
        alignment.PointLocation(item.station, 0, ref centerX, ref centerY);
        alignment.PointLocation(item.station, rightWidth, ref rightX, ref rightY);
    }
    catch (System.Exception ex)
    {
        throw new InvalidOperationException($"Station {item.station}: the sample line end points could not be located: {ex.Message}", ex);
    }
    var lineId = SampleLine.Create(item.name, group.ObjectId,
        new Point2dCollection { new Point2d(leftX, leftY), new Point2d(rightX, rightY) });
    var line = (SampleLine)Transaction.GetObject(lineId, OpenMode.ForRead);

    if (line.Name != item.name) throw new InvalidOperationException("The created sample line name differs from the planned name.");
    // Verify the actual vertices against the requested points; projecting
    // the end points back to a station is not reliable near curves.
    var vertices = line.Vertices.Cast<SampleLineVertex>().ToList();
    var targets = new[] { (label: "left", x: leftX, y: leftY), (label: "center", x: centerX, y: centerY), (label: "right", x: rightX, y: rightY) };
    var sides = new Dictionary<string, string>();
    foreach (var target in targets)
    {
        var matches = vertices.Where(v => Math.Abs(v.Location.X - target.x) <= tolerance && Math.Abs(v.Location.Y - target.y) <= tolerance).ToList();
        if (matches.Count != 1)
            throw new InvalidOperationException($"Sample line '{item.name}': the {target.label} point was found {matches.Count} times among its vertices.");
        sides[target.label] = matches[0].Side.ToString();
    }
    if (vertices.Count > 3 || Math.Abs(line.Station - item.station) > tolerance)
        throw new InvalidOperationException($"Sample line '{item.name}' has {vertices.Count} vertices at station {line.Station}, expected 3 at {item.station}.");

    created.Add(new {
        name = line.Name,
        handle = line.Handle.ToString(),
        station = line.Station,
        item.origin,
        vertexCount = vertices.Count,
        leftSide = sides["left"],
        rightSide = sides["right"]
    });
}

var sources = new List<object>();
foreach (SectionSource source in group.GetSectionSources())
{
    sources.Add(new {
        name = source.SourceName,
        type = source.SourceType.ToString(),
        handle = source.SourceId.IsNull ? null : source.SourceId.Handle.ToString(),
        sampled = source.IsSampled,
        style = source.StyleId.IsNull ? null : (Transaction.GetObject(source.StyleId, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Styles.StyleBase)?.Name
    });
}

return new {
    success = true,
    useCivilStationText,
    alignment = new { name = alignment.Name, handle = alignment.Handle.ToString() },
    group = new { name = group.Name, handle = group.Handle.ToString(), created = groupCreated, sampleLineCount = group.GetSampleLineIds().Count },
    leftWidth,
    rightWidth,
    createdCount = created.Count,
    created,
    skippedExisting,
    sources
};
```

## Usage Notes

- `useCivilStationText: true` uses `GetStationStringWithEquations` for the station text in generated names. Preview for duplicate or invalid names, especially when Civil rounds different stations to the same label. The numeric station remains the input to geometry. `nameDecimals` and `nameIntegerDigits` apply to numeric formatting only.

- This is a write-capable template: confirm the full drawing identity first and run it with `civil3d_execute`; use `saveDrawing: true` only for an approved save.
- Stations come from three places, merged and deduplicated to 0.001 drawing unit: explicit `stations` rows such as `[[14.01, ""], [41.44, "KSZ_A"]]`, multiples of `interval` within `rangeStart..rangeEnd` plus both range ends, and with `includeGeometryPoints` the alignment's geometry points in that range. Stations already present in an existing group are skipped and listed.
- Each sample line is straight and perpendicular, from offset `-leftWidth` (left of the alignment in its stationing direction) to `+rightWidth`. The template checks the created vertices against the computed left, centre and right points and the reported station; it does not rely on projecting end points back to the alignment, which can jump to another station near tight curves.
- Default generated names are `namePrefix` plus the actual station, invariant culture and zero padded, for example `SL_014.01`. Collisions, including with names already in the group, stop the run before writing; raise `nameDecimals` or give explicit names. Names are labels only: after moving a sample line, its `Station` is the truth, not its name.
- `sampledSources` identifies sources by handle. The second value (`sectionStyleName`) names a `codeSet` style for a corridor or a `section` style for surfaces, including corridor surfaces. Use `road_design_readiness` for the appropriate family. Leave the name empty for pipe networks and grading or to retain the existing style. Check the returned `sources` and actual labels separately.
- A sample line group can then get a native section view group with `create_section_view_group`.
