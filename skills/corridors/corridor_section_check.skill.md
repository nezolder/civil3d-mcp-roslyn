---
name: corridor_section_check
category: corridors
description: Check the built corridor sections of one corridor at its own or at sample line stations for repeated link codes on one side, overlapping links, missing shape codes and too short links, reported by station, side, offset and code
requires_write: false
aliases: ["korridor keresztszelvények ellenőrzése dupla szegély átfedő link hiányzó réteg", "corridor section check duplicate codes overlapping links missing shapes", "nyomterv szelvényellenőrző rövid linkek", "corridor cross section quality check by station"]
workflow_tags: ["audit"]
tested_civil_version: "2025"
validation_summary: "Live 2025.2.6: all sections of a designed model with ten corridors; subassemblies emptied by a missing file found, none in the model; overlap and shape rules at one station. Ties, DREF and error isolation tested offline."
parameters:
  - name: corridorHandle
    type: string
    required: true
    description: Hex handle of one corridor
  - name: baselineNameFilter
    type: string
    required: false
    description: Exact baseline name; empty checks every baseline (default "")
  - name: sampleLineGroupHandle
    type: string
    required: false
    description: Hex handle of a sample line group; when given, only its stations are checked, on baselines that follow its alignment (default "")
  - name: stationPlan
    type: array
    required: false
    description: Optional pairs of baselineGuid and stationKey (raw invariant text) from add_sample_line_stations_to_corridor, including side roads. Use instead of a sample group, name or range.
  - name: startStation
    type: double
    required: false
    accepts_station_key: true
    description: First station to check; NaN means the baseline start (default NaN)
  - name: endStation
    type: double
    required: false
    accepts_station_key: true
    description: Last station to check; NaN means the baseline end (default NaN)
  - name: uniqueLinkCodes
    type: array
    required: false
    description: Link codes that must form one connected run of links on each side of a section, for example a curb's code (default none)
  - name: overlapLinkCodes
    type: array
    required: false
    description: Link codes whose links must not overlap across the offset, within one subassembly or between subassemblies (default none, select project link codes explicitly)
  - name: requiredShapeCodes
    type: array
    required: false
    description: Shape codes that every checked section must contain, for example the pavement layers (default none)
  - name: shortLinkCodes
    type: array
    required: false
    description: Link codes checked for a minimum length, 0.30 drawing units unless minLinkLength says otherwise (default none)
  - name: exactCodes
    type: bool
    required: false
    description: Match project codes verbatim, including case and spaces. Use true with corridor_code_inventory (default false for existing clients).
  - name: minLinkLength
    type: double
    required: false
    description: Links shorter than this, in drawing units, are reported; without shortLinkCodes every coded link is checked. 0 switches the check off, NaN takes 0.30 with shortLinkCodes and no check without them (default double.NaN)
  - name: overlapTolerance
    type: double
    required: false
    description: Offset overlap smaller than this is ignored, in drawing units (default 0.01)
  - name: stationSnapTolerance
    type: double
    required: false
    description: A sample line station this close to a corridor station is checked at that corridor station, in drawing units (default 0.02; the two often differ by a fraction of a millimetre)
  - name: maxStations
    type: int
    required: false
    description: Maximum requests attempted across all baselines, 1 to 2000 (default 500)
  - name: stationOffset
    type: int
    required: false
    description: Skip this many eligible requests in unchanged inputs to resume a scan (default 0)
  - name: findingOffset
    type: int
    required: false
    description: Skip this many findings from the same station page before listing details (default 0)
  - name: limit
    type: int
    required: false
    description: Maximum findings listed, 1 to 500 (default 200)
---

## Code Template

```csharp
var corridorHandle = "CORRIDOR_HANDLE";
var baselineNameFilter = "";
var sampleLineGroupHandle = "";
var stationPlan = new (string baselineGuid, string stationKey)[] { };
var startStation = double.NaN;
var endStation = double.NaN;
var uniqueLinkCodes = new string[] { };
var overlapLinkCodes = new string[] { };
var requiredShapeCodes = new string[] { };
var shortLinkCodes = new string[] { };
var exactCodes = false;
var minLinkLength = double.NaN;
var overlapTolerance = 0.01;
var stationSnapTolerance = 0.02;
var maxStations = 500;
var stationOffset = 0;
var findingOffset = 0;
var limit = 200;

var codeComparer = exactCodes ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
string[] Unique(string[] codes) => (codes ?? Array.Empty<string>()).Where(c => !string.IsNullOrWhiteSpace(c))
    .Select(c => exactCodes ? c : c.Trim()).Distinct(codeComparer).ToArray();
uniqueLinkCodes = Unique(uniqueLinkCodes);
overlapLinkCodes = Unique(overlapLinkCodes);
requiredShapeCodes = Unique(requiredShapeCodes);
shortLinkCodes = Unique(shortLinkCodes);
if (double.IsNaN(minLinkLength)) minLinkLength = shortLinkCodes.Length > 0 ? 0.30 : 0;
stationPlan ??= Array.Empty<(string baselineGuid, string stationKey)>();
if (stationOffset < 0 || findingOffset < 0)
    return new { success = false, error = "stationOffset and findingOffset cannot be negative." };
if (double.IsInfinity(startStation) || double.IsInfinity(endStation))
    return new { success = false, error = "Station bounds must be finite when set." };
var plan = new Dictionary<Guid, List<double>>();
if (stationPlan.Length > 0)
{
    if (!string.IsNullOrWhiteSpace(sampleLineGroupHandle) || !string.IsNullOrWhiteSpace(baselineNameFilter)
        || double.IsFinite(startStation) || double.IsFinite(endStation))
        return new { success = false, error = "Use stationPlan without a sample group, name or station bounds." };
    foreach (var row in stationPlan)
    {
        if (!Guid.TryParse(row.baselineGuid, out var guid) || guid == Guid.Empty
            || !double.TryParse(row.stationKey, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var raw)
            || !double.IsFinite(raw))
            return new { success = false, error = "Each stationPlan row needs a baseline GUID and a finite raw station key using a decimal point." };
        if (!plan.TryGetValue(guid, out var values)) plan[guid] = values = new List<double>();
        values.Add(raw);
    }
}
if (maxStations < 1 || maxStations > 2000) return new { success = false, error = "maxStations must be between 1 and 2000." };
if (limit < 1 || limit > 500) return new { success = false, error = "limit must be between 1 and 500." };
if (!double.IsFinite(stationSnapTolerance) || stationSnapTolerance < 0 || stationSnapTolerance > 1)
    return new { success = false, error = "stationSnapTolerance must be between 0 and 1." };
if (!double.IsFinite(minLinkLength) || minLinkLength < 0 || !double.IsFinite(overlapTolerance) || overlapTolerance < 0)
    return new { success = false, error = "minLinkLength and overlapTolerance must be finite and not negative." };
if (!double.IsNaN(startStation) && !double.IsNaN(endStation) && endStation < startStation)
    return new { success = false, error = "endStation must not be before startStation." };

ObjectId Resolve(string text)
{
    if (string.IsNullOrWhiteSpace(text)) return ObjectId.Null;
    if (!long.TryParse(text.Trim(), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var value) || value <= 0)
        return ObjectId.Null;
    return Database.TryGetObjectId(new Handle(value), out var id) && !id.IsErased ? id : ObjectId.Null;
}

var corridorId = Resolve(corridorHandle);
var corridor = corridorId.IsNull ? null : Transaction.GetObject(corridorId, OpenMode.ForRead) as Corridor;
if (corridor == null) return new { success = false, error = "corridorHandle does not resolve to a corridor in this drawing." };

List<double> sampleStations = null;
var sampleReadErrors = 0;
ObjectId sampleAlignmentId = ObjectId.Null;
if (!string.IsNullOrWhiteSpace(sampleLineGroupHandle))
{
    var groupId = Resolve(sampleLineGroupHandle);
    var group = groupId.IsNull ? null : Transaction.GetObject(groupId, OpenMode.ForRead) as SampleLineGroup;
    if (group == null) return new { success = false, error = "sampleLineGroupHandle does not resolve to a sample line group." };
    sampleAlignmentId = group.ParentAlignmentId;
    sampleStations = new List<double>();
    foreach (ObjectId id in group.GetSampleLineIds())
    {
        try
        {
            var line = Transaction.GetObject(id, OpenMode.ForRead) as SampleLine;
            if (line == null || !double.IsFinite(line.Station)) sampleReadErrors++;
            else sampleStations.Add(line.Station);
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { sampleReadErrors++; }
    }
    sampleStations.Sort();
}

List<string> CodesOf(CorridorCodeCollection actual)
{
    var list = new List<string>();
    for (var i = 0; i < actual.Count; i++)
        if (!string.IsNullOrWhiteSpace(actual[i])) list.Add(actual[i]);
    return list;
}

var findings = new List<Dictionary<string, object>>();
var findingCounts = new Dictionary<string, int>();
var findingCount = 0;
void Report(string kind, string baseline, Guid baselineGuid, double station, string side, double offset, string code, string subassembly, object detail)
{
    findingCounts[kind] = findingCounts.TryGetValue(kind, out var n) ? n + 1 : 1;
    findingCount++;
    if (findingCount <= findingOffset || findings.Count >= limit) return;
    findings.Add(new Dictionary<string, object>
    {
        ["finding"] = kind, ["baseline"] = baseline, ["baselineGuid"] = baselineGuid,
        ["station"] = Math.Round(station, 4), ["stationKey"] = Road.StationKey(station), ["side"] = side,
        ["offset"] = Math.Round(offset, 4), ["code"] = code, ["subassembly"] = subassembly, ["detail"] = detail
    });
}

var subassemblyNames = new Dictionary<ObjectId, string>();
string SubassemblyName(ObjectId id)
{
    if (id.IsNull) return null;
    if (subassemblyNames.TryGetValue(id, out var name)) return name;
    try { name = (Transaction.GetObject(id, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Subassembly)?.Name; } catch (System.Exception ex) when (ex is not OperationCanceledException) { name = null; }
    subassemblyNames[id] = name;
    return name;
}

var codesSeen = new Dictionary<string, int>(codeComparer);
var shapesSeen = new Dictionary<string, int>(codeComparer);
var labels = new HashSet<string>(StringComparer.Ordinal);
var rules = new List<(string rule, string code)>();
foreach (var code in uniqueLinkCodes) rules.Add(("unique", code));
foreach (var code in overlapLinkCodes) rules.Add(("overlap", code));
foreach (var code in requiredShapeCodes) rules.Add(("shape", code));
if (minLinkLength > 0)
{
    if (shortLinkCodes.Length == 0) rules.Add(("length", null));
    foreach (var code in shortLinkCodes) rules.Add(("length", code));
}
var evaluated = new int[rules.Count];
var builtBySubassembly = new Dictionary<ObjectId, (int built, int empty)>();

void Inspect(AppliedAssembly applied, string name, Guid guid, double station)
{
    // Stage every Civil read before contributing any counts for this station.
    var shapeCodes = new HashSet<string>(codeComparer);
    var linkCodes = new HashSet<string>(codeComparer);
    var links = new List<(string sub, ObjectId subId, List<string> codes, double minOffset, double maxOffset, double length, double midOffset, Point2d first, Point2d last)>();
    var parts = new List<(ObjectId id, bool empty)>();
    foreach (AppliedSubassembly sub in applied.GetAppliedSubassemblies())
    {
        parts.Add((sub.SubassemblyId, sub.Links.Count == 0 && sub.Points.Count == 0 && sub.Shapes.Count == 0));
        foreach (CalculatedLink link in sub.Links)
        {
            var pts = new List<Point3d>();
            foreach (CalculatedPoint p in link.CalculatedPoints) pts.Add(p.StationOffsetElevationToBaseline);
            if (pts.Count < 2 || pts.Any(p => !double.IsFinite(p.Y) || !double.IsFinite(p.Z)))
                throw new InvalidOperationException("Incomplete link geometry.");
            double length = 0;
            for (var i = 1; i < pts.Count; i++)
                length += Math.Sqrt(Math.Pow(pts[i].Y - pts[i - 1].Y, 2) + Math.Pow(pts[i].Z - pts[i - 1].Z, 2));
            var offsets = pts.Select(p => p.Y).ToList();
            var codes = CodesOf(link.CorridorCodes);
            linkCodes.UnionWith(codes);
            links.Add((SubassemblyName(sub.SubassemblyId), sub.SubassemblyId, codes, offsets.Min(), offsets.Max(), length, (offsets.Min() + offsets.Max()) / 2,
                new Point2d(pts[0].Y, pts[0].Z), new Point2d(pts[pts.Count - 1].Y, pts[pts.Count - 1].Z)));
        }
    }
    if (requiredShapeCodes.Length > 0)
        foreach (CalculatedShape shape in applied.Shapes)
        {
            var codes = CodesOf(shape.CorridorCodes);
            shapeCodes.UnionWith(codes);
            labels.UnionWith(codes);
        }

    foreach (var (id, empty) in parts)
    {
        builtBySubassembly.TryGetValue(id, out var n);
        builtBySubassembly[id] = empty ? (n.built, n.empty + 1) : (n.built + 1, n.empty);
    }
    foreach (var c in shapeCodes) shapesSeen[c] = shapesSeen.TryGetValue(c, out var count) ? count + 1 : 1;
    foreach (var l in links)
    {
        labels.UnionWith(l.codes);
        foreach (var c in l.codes.Distinct(codeComparer)) codesSeen[c] = codesSeen.TryGetValue(c, out var seen) ? seen + 1 : 1;
    }
    for (var i = 0; i < rules.Count; i++)
        if (rules[i].rule == "shape" || (rules[i].code == null ? linkCodes.Count > 0 : linkCodes.Contains(rules[i].code)))
            evaluated[i]++;
    string Side(double offset) => offset < 0 ? "left" : "right";

    // A code given as unique must form one connected run of links per side; two separate runs
    // (for example a second curb) are reported, whether they come from one subassembly or several.
    foreach (var code in uniqueLinkCodes)
    {
        var coded = links.Where(l => l.codes.Any(c => codeComparer.Equals(c, code))).ToList();
        var parent = Enumerable.Range(0, coded.Count).ToArray();
        int Find(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
        bool Touch(Point2d a, Point2d b) => a.GetDistanceTo(b) <= Math.Max(overlapTolerance, 1e-4);
        for (var i = 0; i < coded.Count; i++)
            for (var j = i + 1; j < coded.Count; j++)
                if (Touch(coded[i].first, coded[j].first) || Touch(coded[i].first, coded[j].last) || Touch(coded[i].last, coded[j].first) || Touch(coded[i].last, coded[j].last))
                    parent[Find(i)] = Find(j);
        var runs = Enumerable.Range(0, coded.Count).GroupBy(Find).Select(g => g.Select(i => coded[i]).ToList()).ToList();
        foreach (var side in runs.GroupBy(r => Side((r.Min(l => l.minOffset) + r.Max(l => l.maxOffset)) / 2)).Where(g => g.Count() > 1))
        {
            var ordered = side.OrderBy(r => r.Min(l => Math.Abs(l.midOffset))).ToList();
            Report("REPEATED_CODE_ON_ONE_SIDE", name, guid, station, side.Key, ordered[1].Min(l => l.minOffset), code,
                string.Join(", ", side.SelectMany(r => r.Select(l => l.sub)).Distinct()),
                new { runs = side.Count(), offsets = ordered.Select(r => new[] { Math.Round(r.Min(l => l.minOffset), 3), Math.Round(r.Max(l => l.maxOffset), 3) }).ToList() });
        }
    }

    // Links with the same code whose offset ranges overlap by more than the tolerance, within one subassembly or across.
    foreach (var code in overlapLinkCodes)
    {
        var coded = links.Where(l => l.codes.Any(c => codeComparer.Equals(c, code))).OrderBy(l => l.minOffset).ToList();
        for (var i = 0; i < coded.Count; i++)
            for (var j = i + 1; j < coded.Count; j++)
            {
                if (coded[j].minOffset >= coded[i].maxOffset) break;
                var overlap = Math.Min(coded[i].maxOffset, coded[j].maxOffset) - Math.Max(coded[i].minOffset, coded[j].minOffset);
                if (overlap > overlapTolerance)
                    Report("OVERLAPPING_LINKS", name, guid, station, Side(coded[j].minOffset + overlap / 2), coded[j].minOffset, code,
                        coded[i].subId == coded[j].subId ? coded[i].sub : coded[i].sub + " / " + coded[j].sub,
                        new { overlap = Math.Round(overlap, 4), sameSubassembly = coded[i].subId == coded[j].subId });
            }
    }

    foreach (var code in requiredShapeCodes)
        if (!shapeCodes.Contains(code)) Report("MISSING_SHAPE_CODE", name, guid, station, null, 0, code, null, null);

    if (minLinkLength > 0)
    {
        foreach (var l in links.Where(l => l.codes.Count > 0 && l.length < minLinkLength
            && (shortLinkCodes.Length == 0 || l.codes.Any(c => shortLinkCodes.Any(s => codeComparer.Equals(s, c))))))
            Report("SHORT_LINK", name, guid, station, Side(l.midOffset), l.midOffset, string.Join(",", l.codes), l.sub, new { codes = l.codes, length = Math.Round(l.length, 4) });
    }
}

var checkedStations = 0;
var attempted = 0;
var eligible = 0;
var duplicateRequests = 0;
var ambiguousStations = 0;
var notCorridorStations = new List<object>();
var notCorridorStationCount = 0;
var stationReadErrors = 0;
var baselineReadErrors = 0;
var snapped = 0;
var snaps = new List<object>();
var stationsWithoutAssembly = 0;
var baselineRows = new List<object>();
var issues = new List<object>();
var issueCount = 0;
var matchedPlan = new HashSet<Guid>();

void Issue(string status, string baseline, Guid guid, double requested, double? station = null, string reason = null,
    double? before = null, double? after = null)
{
    issueCount++;
    if (issues.Count < limit) issues.Add(new { status, baseline, baselineGuid = guid, requested = Road.StationKey(requested),
        stationKey = station.HasValue ? Road.StationKey(station.Value) : null, reason,
        before = before.HasValue ? Road.StationKey(before.Value) : null, after = after.HasValue ? Road.StationKey(after.Value) : null });
}

foreach (Baseline baseline in corridor.Baselines)
{
    var name = baseline.Name;
    if (!string.IsNullOrWhiteSpace(baselineNameFilter) && !string.Equals(name, baselineNameFilter.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
    var guid = baseline.BaselineGuid;
    if (plan.Count > 0 && !plan.ContainsKey(guid)) continue;
    if (plan.Count > 0 && !matchedPlan.Add(guid)) return new { success = false, error = "Duplicate baseline GUID in this corridor.", guid };
    Civil3DMcpPlugin.BuiltStationIndex built;
    double from, to;
    try
    {
        if (sampleStations != null && (baseline.IsFeatureLineBased() || baseline.AlignmentId != sampleAlignmentId))
        {
            baselineRows.Add(new { baseline = name, baselineGuid = guid, skipped = "does not follow the sample line group's alignment" });
            continue;
        }
        from = double.IsNaN(startStation) ? baseline.StartStation : Math.Max(startStation, baseline.StartStation);
        to = double.IsNaN(endStation) ? baseline.EndStation : Math.Min(endStation, baseline.EndStation);
        if (!double.IsFinite(from) || !double.IsFinite(to)) throw new InvalidOperationException("Invalid baseline bounds.");
        built = Road.Stations(corridor.IsReferenceObject
            ? baseline.BaselineRegions.Cast<BaselineRegion>().SelectMany(r => r.AppliedAssemblies.Stations())
            : baseline.SortedStations());
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    {
        baselineReadErrors++;
        baselineRows.Add(new { baseline = name, baselineGuid = guid, readError = ex.Message });
        continue;
    }
    var stations = plan.Count > 0 ? plan[guid].OrderBy(s => s).ToList()
        : sampleStations != null ? sampleStations.Where(s => s >= from && s <= to).ToList()
        : from <= to ? built.Between(from, to).ToList() : new List<double>();
    var checkedBefore = checkedStations;
    var attemptedBefore = attempted;
    var visited = new HashSet<double>();
    var skip = Math.Clamp(stationOffset - eligible, 0, stations.Count);
    var take = Math.Min(maxStations - attempted, stations.Count - skip);
    eligible += stations.Count;
    // Keep an earlier page's requested stations in the deduplication set.
    for (var i = 0; take > 0 && i < skip + take; i++)
    {
        var requested = stations[i];
        var match = built.Locate(requested, stationSnapTolerance);
        var inRange = requested >= from && requested <= to && match.Built >= from && match.Built <= to;
        var first = inRange && visited.Add(match.Built.Value);
        if (i < skip) continue;
        attempted++;
        if (match.Status == "ambiguous")
        {
            ambiguousStations++;
            Issue(match.Status, name, guid, requested, before: match.Before, after: match.After);
            continue;
        }
        if (!inRange)
        {
            notCorridorStationCount++;
            if (notCorridorStations.Count < limit) notCorridorStations.Add(new { baseline = name, baselineGuid = guid,
                station = Math.Round(requested, 4), stationKey = Road.StationKey(requested), reason = match.Built.HasValue ? "outsideRange" : match.Status,
                before = match.Before.HasValue ? Road.StationKey(match.Before.Value) : null,
                after = match.After.HasValue ? Road.StationKey(match.After.Value) : null });
            continue;
        }
        var station = match.Built.Value;
        if (match.Status == "snapped")
        {
            snapped++;
            if (snaps.Count < limit) snaps.Add(new { baselineGuid = guid, requested = Road.StationKey(requested),
                stationKey = Road.StationKey(station), delta = station - requested, duplicate = !first });
        }
        if (!first) { duplicateRequests++; continue; }

        try
        {
            AppliedAssembly applied;
            try { applied = baseline.GetAppliedAssemblyAtStation(station); }
            catch (System.ArgumentException ex) when (ex is not ArgumentOutOfRangeException) { applied = null; }
            if (applied == null)
            {
                stationsWithoutAssembly++;
                Issue("noAssembly", name, guid, requested, station);
                continue;
            }
            Inspect(applied, name, guid, station);
            checkedStations++;
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException)
        {
            stationReadErrors++;
            Issue("readError", name, guid, requested, station, ex.Message);
        }
    }
    baselineRows.Add(new { baseline = name, baselineGuid = guid, from = Math.Round(from, 4), to = Math.Round(to, 4),
        stationsEligible = stations.Count, stationsAttempted = attempted - attemptedBefore, stationsChecked = checkedStations - checkedBefore });
}
bool? FileFound(ObjectId id)
{
    try { return id.IsNull ? null : ((Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(id, OpenMode.ForRead)).Status != SubassemblyStatus.FileNotFound; }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { return null; }
}
var withoutGeometry = builtBySubassembly.Where(p => p.Value.empty > 0).OrderByDescending(p => p.Value.empty)
    .Select(p => new { subassembly = SubassemblyName(p.Key), handle = p.Key.IsNull ? null : p.Key.Handle.ToString(), timesEmpty = p.Value.empty, timesBuilt = p.Value.built, fileFound = FileFound(p.Key) }).ToList();
var unmatchedPlan = plan.Keys.Where(guid => !matchedPlan.Contains(guid)).ToList();
var skippedBefore = Math.Min(stationOffset, eligible);
var skippedByLimit = eligible - skippedBefore - attempted;
var coverage = checkedStations == 0 ? "unknown"
    : sampleReadErrors + baselineReadErrors + stationReadErrors + stationsWithoutAssembly + ambiguousStations
        + notCorridorStationCount + skippedBefore + skippedByLimit + unmatchedPlan.Count > 0 || evaluated.Any(n => n < checkedStations)
    ? "partial" : "complete";
return new
{
    success = true,
    corridor = corridor.Name,
    corridorOutOfDate = corridor.IsOutOfDate,
    stationSource = plan.Count > 0 ? "stationPlan" : sampleStations != null ? "sampleLineGroup" : "corridorStations",
    coverage,
    coverageNote = rules.Count > 0 ? null : "No code or length check was asked for. Only subassemblies without geometry were looked for.",
    stationsEligible = eligible,
    stationsAttempted = attempted,
    stationsChecked = checkedStations,
    duplicateRequests,
    stationsWithoutAssembly,
    sampleStationsSnapped = snapped,
    snapsComplete = snaps.Count == snapped,
    notCorridorStationCount,
    ambiguousStations,
    stationReadErrors,
    sampleReadErrors,
    baselineReadErrors,
    unmatchedPlan,
    skippedBefore, skippedByLimit,
    stationLimitReached = skippedByLimit > 0,
    nextStationOffset = skippedByLimit > 0 ? skippedBefore + attempted : (int?)null,
    subassembliesWithoutGeometryCount = withoutGeometry.Count,
    subassembliesWithoutGeometry = withoutGeometry.Take(40).ToList(),
    findingCount, findingCounts,
    findingsListed = findings.Count,
    findingsComplete = findings.Count == findingCount,
    nextFindingOffset = findingOffset < findingCount - findings.Count ? findingOffset + findings.Count : (int?)null,
    exactCodes, mergedCodes = exactCodes ? null : labels.GroupBy(c => c, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.OrderBy(c => c, StringComparer.Ordinal).ToArray()).ToArray(),
    overlapEnabled = overlapLinkCodes.Length > 0,
    shapeCodesNotSeen = requiredShapeCodes.Length == 0 ? null : requiredShapeCodes.Where(c => !shapesSeen.ContainsKey(c)).ToArray(),
    stationsByShapeCode = requiredShapeCodes.Length == 0 ? null : shapesSeen.OrderByDescending(p => p.Value)
        .ThenBy(p => p.Key, StringComparer.Ordinal).Take(40).ToDictionary(p => p.Key, p => p.Value),
    shapeCodeCount = requiredShapeCodes.Length == 0 ? (int?)null : shapesSeen.Count,
    ruleCoverage = rules.Select((r, i) => new { r.rule, r.code, stationsEvaluated = evaluated[i] }).ToList(),
    codesNotSeen = rules.Where(r => r.rule != "shape" && r.code != null && !codesSeen.ContainsKey(r.code))
        .Select(r => r.code).Distinct(codeComparer).ToList(),
    linkCodesSeen = codesSeen.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).Take(40).ToDictionary(p => p.Key, p => p.Value),
    linkCodeCount = codesSeen.Count,
    issuesComplete = issues.Count == issueCount,
    notBuiltComplete = notCorridorStations.Count == notCorridorStationCount,
    baselines = baselineRows,
    notCorridorStations,
    issues,
    snaps,
    findings
};
```

## Usage Notes

- Read-only: it reads the corridor as it was last built and changes nothing. With `corridorOutOfDate` true the result is not a fresh build (after a profile change the points can already sit at the new profile's elevation); ask the user to rebuild first.
- Use raw stations. Select all built stations, a same-drawing sample group on its own alignment, or the `stationPlan` rows returned by the addition recipe. A plan uses baseline GUIDs and round-trip station strings, so it also selects crossings on side roads. Check the target drawing identity first. Unmatched GUIDs remain visible. Offset baselines are outside the scan.
- `stationsEligible` counts requests in the selected ranges on readable baselines. `stationsAttempted` counts this page, including duplicates and failures. `stationsChecked` counts distinct sections fully read. Only a section with a complete read contributes any findings. Resume with `nextStationOffset` on unchanged inputs. A duplicate on a later page is not checked twice.
- `coverage` describes the selected checks. A partial page, inaccessible input or link code missing from any checked section prevents complete coverage. Shape absence is a finding. With no evaluated sections coverage is unknown. When no code or length check is asked for, it stands for the reading of the sections and the look for subassemblies without geometry only, and `coverageNote` says so. A complete scan can contain findings or reflect an out-of-date corridor. `ruleCoverage` counts evaluated sections per rule. Use `nextFindingOffset` with the same station page to see more findings.
- Checks, each switched on by its input: `uniqueLinkCodes` (links with a code, such as a curb's, that form two or more separate runs on the same side; links sharing an end point are one run: `REPEATED_CODE_ON_ONE_SIDE`), `overlapLinkCodes` (links with the code covering the same offsets, also inside one subassembly; `sameSubassembly` in the detail tells which: `OVERLAPPING_LINKS`), `requiredShapeCodes` (`MISSING_SHAPE_CODE` at a station without such a shape), `shortLinkCodes`, `minLinkLength` or both (`SHORT_LINK`; a short link often gives an unreadable label).
- `subassembliesWithoutGeometry` is always there and counts no finding: subassemblies that gave neither a point nor a link nor a shape in some of the checked sections (`timesEmpty`, against `timesBuilt`). A conditional subassembly can do so by design. With `timesBuilt: 0`, above all with `fileFound: false`, the corridor was probably built while Civil 3D could not find the subassembly's file (a package on a network drive, a country kit). Civil 3D shows no error for it and marks the corridor up to date. Make the file reachable and open the drawing again. When `fileFound` is true a plain rebuild does not fill the sections: use `rebuild_corridors` with `onlyOutOfDate: false` and `buildAnew: true`, then compare with an earlier copy.
- `GetAppliedAssemblyAtStation` receives the exact built station. Listed requests within `stationSnapTolerance` can snap to a unique nearest match inside the range. Equal candidates are ambiguous. Missing stations include neighbouring keys. A listed built station can still lack an applied assembly. Data references use the regions' applied station lists.
- Side is by offset sign: negative is left. A link is placed by the middle of its offset range; length is measured along its points in the section plane (offset and elevation).
- Parts of an offset assembly whose offset baseline follows its own alignment or feature line count their offsets from that baseline (seen live). Such links can seem to overlap or repeat those of the main assembly; check them in the drawing before calling it a fault. `corridor_applied_section` names these parts.
- Choose `overlapLinkCodes` explicitly. The previous implicit English overlap rule is now off. `overlapEnabled` and `ruleCoverage` identify the checks actually run. Short links are checked only when `shortLinkCodes` or `minLinkLength` is given: on a real street model every coded link under 0.30 gave more than 100 000 findings, because kerbs and pavement edges are made of short links. To reproduce an older overlap check, pass its actual link code.
- Use `corridor_code_inventory` first. Pass `exactCodes: true` for verbatim labels. `linkCodesSeen` counts links, `stationsByShapeCode` counts checked stations with each shape when the shape rule is active. Each lists at most 40 entries. `codesNotSeen` concerns links only. `shapeCodesNotSeen` concerns required shapes only. For short links use `detail.codes`, since a single label can itself contain a comma.
- `mergedCodes` lists labels that differ only in upper and lower case and were treated as one code because `exactCodes` is false. If they are different edges or layers, repeat with `exactCodes: true`.
- One assembly built from a single Subassembly Composer subassembly with all links (seen live: 8 to 42 links per station) is checked the same way as one built from several stock subassemblies.
- Found in field use (Civil 3D 2025): duplicated curbs, overlapping links, missing layers and short labelled links had to be found by ad hoc scripts on every review round.
