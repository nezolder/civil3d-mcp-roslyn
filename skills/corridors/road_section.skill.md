---
name: road_section
category: corridors
description: Measure outward crossfall and width on a coded point pair or one two-vertex link per side, with optional design context and grouped slope deviations
requires_write: false
aliases: ["út keresztesés oldalesés mérése sávonként", "jobb oldali sáv hibás esése hol változik", "burkolatszél koronapont lejtés és sávszélesség", "road section lane cross slope and width", "crossfall outliers along the corridor", "measure superelevation from built pavement points"]
workflow_tags: ["geometry_query", "audit", "source_state"]
tested_civil_version: "2025"
validation_summary: "Live 2025 on 174834f: two 3.60 m stock lanes at -2% by points and link alone, a v3 comparison retained the right-side deviation; on 1342382 the heights of an offset assembly equal the corridor's feature line. Actual edits tested offline."
parameters:
  - name: corridorHandle
    type: string
    required: true
    description: Corridor handle in this drawing
  - name: innerCode
    type: string
    required: false
    description: Inner point from corridor_code_inventory. Supply both point codes or omit both to measure by linkCode alone.
  - name: outerCode
    type: string
    required: false
    description: Outer point code from that same strip
  - name: baselineGuid
    type: string
    required: false
    description: Main baseline GUID for exact selection (default "")
  - name: baselineName
    type: string
    required: false
    description: Unique baseline name, optional on a single baseline (default "")
  - name: subassemblyHandle
    type: string
    required: false
    description: Restrict the point pair to one subassembly handle (default "")
  - name: linkCode
    type: string
    required: false
    description: Require this direct link code. Without point codes, measure only a unique two-vertex link per side.
  - name: exactCodes
    type: bool
    required: false
    description: Match project codes verbatim, including case and spaces. Use true with corridor_code_inventory (default false for existing clients).
  - name: allowChord
    type: bool
    required: false
    description: Allow an endpoint chord without a direct segment, inside one applied subassembly only. Incompatible with linkCode (default false)
  - name: stations
    type: array
    required: false
    accepts_station_key: true
    description: Raw station list in drawing units instead of a range, sorted for analysis (default empty)
  - name: startStation
    type: double
    required: false
    accepts_station_key: true
    description: Inclusive raw start, omit for all earlier stations (default NaN)
  - name: endStation
    type: double
    required: false
    accepts_station_key: true
    description: Inclusive raw end, omit for all later stations (default NaN)
  - name: stationSnapTolerance
    type: double
    required: false
    description: For listed stations only, maximum distance to a unique nearest built station (default 0.02)
  - name: side
    type: string
    required: false
    description: both (default), left or right by offset sign
  - name: leftTargetPercent
    type: double
    required: false
    description: Optional reference slope in percent, negative falling outwards. Omit for measurement only.
  - name: rightTargetPercent
    type: double
    required: false
    description: Optional reference slope in percent, negative falling outwards. Omit for measurement only.
  - name: slopeSpans
    type: array
    required: false
    description: Optional left or right reference by closed raw interval, outward percent. Curve is Linear, BayTaper, CubicIn, CubicOut, ParabolicIn, ParabolicOut or ReverseParabolic. Outside spans use the side constant if given.
  - name: tolerancePoints
    type: double
    required: false
    description: Required with any reference slope, absolute tolerance in percentage points
  - name: view
    type: string
    required: false
    description: exceptions (default) reports ranges and extrema. table gives measurements. detail adds design context. archive stores one row per requested side for later selection with resultRef.
  - name: stationOffset
    type: int
    required: false
    description: Zero-based position in ordered station requests for this page (default 0)
  - name: maxStations
    type: int
    required: false
    description: Maximum requests to examine on this page, 1 to 2000 (default 200)
  - name: limit
    type: int
    required: false
    description: Maximum detail rows or runs per list, 1 to 500 (default 40)
---

## Code Template

```csharp
var corridorHandle = "CORRIDOR_HANDLE";
var innerCode = "";
var outerCode = "";
var baselineGuid = "";
var baselineName = "";
var subassemblyHandle = "";
var linkCode = "";
var exactCodes = false;
var allowChord = false;
var stations = new double[] { };
var startStation = double.NaN;
var endStation = double.NaN;
var stationSnapTolerance = 0.02;
var side = "both";
var leftTargetPercent = double.NaN;
var rightTargetPercent = double.NaN;
var slopeSpans = new (string side, double start, double end, double fromPercent, double toPercent, string curve)[] { };
var tolerancePoints = double.NaN;
var view = "exceptions";
var stationOffset = 0;
var maxStations = 200;
var limit = 40;

var culture = System.Globalization.CultureInfo.InvariantCulture;
var comparison = exactCodes ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
view = (view ?? "").Trim().ToLowerInvariant();
side = (side ?? "").Trim().ToLowerInvariant();
innerCode = exactCodes ? innerCode ?? "" : (innerCode ?? "").Trim();
outerCode = exactCodes ? outerCode ?? "" : (outerCode ?? "").Trim();
linkCode = exactCodes ? linkCode ?? "" : (linkCode ?? "").Trim();
stations ??= Array.Empty<double>();
var archive = view == "archive";
if (archive && !ResultFilesEnabled) return new { success = false, error = "Result files are disabled. Use exceptions, table or detail." };
if (view != "exceptions" && view != "table" && view != "detail" && !archive)
    return new { success = false, error = "Use exceptions, table, detail or archive." };
if (side != "both" && side != "left" && side != "right") return new { success = false, error = "Use both, left or right." };
var linkOnly = innerCode.Length == 0 && outerCode.Length == 0 && !string.IsNullOrWhiteSpace(linkCode);
if (!linkOnly && (string.IsNullOrWhiteSpace(innerCode) || string.IsNullOrWhiteSpace(outerCode)
    || string.Equals(innerCode, outerCode, comparison)))
    return new { success = false, error = "Supply two distinct project point codes or just linkCode from corridor_code_inventory." };
if (allowChord && linkCode.Length > 0) return new { success = false, error = "A specified link code requires a direct segment." };
Civil3DMcpPlugin.SlopeSchedule schedule;
try { schedule = Road.Slopes(slopeSpans); }
catch (System.ArgumentException ex) { return new { success = false, error = ex.Message }; }
var varying = slopeSpans.Length > 0;
if (double.IsInfinity(leftTargetPercent) || double.IsInfinity(rightTargetPercent) || double.IsInfinity(tolerancePoints)
    || tolerancePoints < 0 || ((varying || double.IsFinite(leftTargetPercent) || double.IsFinite(rightTargetPercent)) && !double.IsFinite(tolerancePoints)))
    return new { success = false, error = "Use finite slopes and specify a nonnegative tolerancePoints for comparison." };
if ((side == "left" && (double.IsFinite(rightTargetPercent) || schedule.Count("right") > 0))
    || (side == "right" && (double.IsFinite(leftTargetPercent) || schedule.Count("left") > 0)))
    return new { success = false, error = "The target must be on the selected side." };
if (!double.IsFinite(stationSnapTolerance) || stationSnapTolerance < 0 || stations.Any(s => !double.IsFinite(s))
    || double.IsInfinity(startStation) || double.IsInfinity(endStation) || startStation > endStation
    || (stations.Length > 0 && (double.IsFinite(startStation) || double.IsFinite(endStation))))
    return new { success = false, error = "Select finite stations or a closed range, with a nonnegative snap tolerance." };
if (stationOffset < 0 || maxStations < 1 || maxStations > 2000 || limit < 1 || limit > 500)
    return new { success = false, error = "Use nonnegative stationOffset, maxStations 1 to 2000 and limit 1 to 500." };
long subKey = 0;
if (!string.IsNullOrWhiteSpace(subassemblyHandle) &&
    (!long.TryParse(subassemblyHandle.Trim(), System.Globalization.NumberStyles.HexNumber, culture, out subKey) || subKey <= 0))
    return new { success = false, error = "Use a hexadecimal subassembly handle." };
if (!long.TryParse((corridorHandle ?? "").Trim(), System.Globalization.NumberStyles.HexNumber, culture, out var value)
    || value <= 0 || !Database.TryGetObjectId(new Handle(value), out var corridorId) || corridorId.IsErased
    || !(Transaction.GetObject(corridorId, OpenMode.ForRead) is Corridor corridor))
    return new { success = false, error = "Use a corridor handle in this drawing." };

var guid = Guid.Empty;
var byGuid = !string.IsNullOrWhiteSpace(baselineGuid);
if (byGuid && (!Guid.TryParse(baselineGuid, out guid) || guid == Guid.Empty))
    return new { success = false, error = "baselineGuid must be a non-empty GUID." };
var choices = corridor.Baselines.Cast<Baseline>().Select(b => new { baseline = b, name = b.Name, id = b.BaselineGuid }).ToList();
var matching = choices.Where(b => (!byGuid || b.id == guid)
    && (string.IsNullOrWhiteSpace(baselineName) || string.Equals(b.name, baselineName.Trim(), StringComparison.OrdinalIgnoreCase))).ToList();
if (matching.Count != 1)
    return new
    {
        success = false, error = matching.Count == 0 ? "No matching baseline." : "Several baselines match. Select one by baselineGuid.",
        baselines = choices.Select(b => b.name).ToList(),
        baselineChoices = choices.Select(b => new { b.name, baselineGuid = b.id }).ToList()
    };
var baseline = matching[0].baseline;
Civil3DMcpPlugin.BuiltStationIndex built;
try
{
    built = Road.Stations(corridor.IsReferenceObject
        ? baseline.BaselineRegions.Cast<BaselineRegion>().SelectMany(r => r.AppliedAssemblies.Stations())
        : baseline.SortedStations());
}
catch (System.Exception ex) when (ex is not OperationCanceledException)
{
    return new { success = false, error = "Cannot read the built stations.", readError = ex.Message, baselineGuid = baseline.BaselineGuid };
}
if (built.Count == 0) return new { success = false, error = "The baseline has no built stations.", corridorOutOfDate = corridor.IsOutOfDate };

var labels = new HashSet<string>(StringComparer.Ordinal);
bool Has(CorridorCodeCollection codes, string code)
{
    var found = false;
    for (var i = 0; i < codes.Count; i++)
        if (string.Equals(codes[i], code, comparison)) { found = true; labels.Add(codes[i]); }
    return found;
}
// Civil 3D gives the XYZ of a point of an offset assembly in that assembly's own system: X is the
// station and Z the height above its baseline. Its station, offset and height count from the main
// baseline, or from the offset baseline when that one follows its own alignment or feature line.
var offsetParts = new SortedDictionary<string, object>(StringComparer.Ordinal);
Func<CalculatedPoint, Point3d> Placer(AppliedAssembly applied, AppliedSubassembly sub, double at)
{
    List<BaseBaseline> sources = null;
    return point =>
    {
        var soe = point.StationOffsetElevationToBaseline;
        var xyz = point.XYZ;
        if (Math.Abs(xyz.X - soe.X) > 1e-6) return xyz;
        if (sources == null)
        {
            string assemblyOffset = null;
            if (!sub.SubassemblyId.IsNull && Transaction.GetObject(sub.SubassemblyId, OpenMode.ForRead) is Autodesk.Civil.DatabaseServices.Subassembly part && part.AttachedToOffsetAssembly)
                assemblyOffset = part.OffsetAssemblyName;
            var own = assemblyOffset == null ? new List<OffsetBaseline>() : baseline.BaselineRegions.Cast<BaselineRegion>()
                .Where(r => r.AssemblyId == applied.AssemblyId && at >= r.StartStation - 1e-6 && at <= r.EndStation + 1e-6)
                .SelectMany(r => r.OffsetBaselines.Cast<OffsetBaseline>())
                .Where(o => o.Name == assemblyOffset && o.BaselineType == CorridorBaselineType.OffsetBaseline).ToList();
            sources = own.Count > 0 ? own.Cast<BaseBaseline>().ToList() : new List<BaseBaseline> { baseline };
            if (assemblyOffset != null)
                offsetParts[sub.SubassemblyId.Handle.ToString()] = new { subassemblyHandle = sub.SubassemblyId.Handle.ToString(), offsetAssembly = assemblyOffset,
                    measuredFrom = own.Count > 0 ? "offsetBaseline" : "mainBaseline" };
        }
        var places = sources.Select(b => b.StationOffsetElevationToXYZ(soe)).ToList();
        // Two regions that meet here can carry different offset baselines; without one answer there is none.
        return places.All(p => p.DistanceTo(places[0]) < 0.001) ? places[0] : new Point3d(double.NaN, double.NaN, double.NaN);
    };
}

Civil3DMcpPlugin.SectionGeometry Observe(AppliedAssembly applied, double at)
{
    var geometry = Road.Section();
    Func<CalculatedPoint, Point3d> place = null;
    Civil3DMcpPlugin.SectionGeometry.Point Position(CalculatedPoint point)
    {
        var xyz = place(point);
        return new Civil3DMcpPlugin.SectionGeometry.Point(point.StationOffsetElevationToBaseline.Y, xyz.Z, xyz.X, xyz.Y);
    }
    foreach (AppliedSubassembly sub in applied.GetAppliedSubassemblies())
    {
        var handle = sub.SubassemblyId.IsNull ? null : sub.SubassemblyId.Handle.ToString();
        if (subKey != 0 && !string.Equals(handle, subKey.ToString("X", culture), StringComparison.OrdinalIgnoreCase)) continue;
        var part = geometry.AddPart(handle);
        place = Placer(applied, sub, at);
        if (!linkOnly)
        foreach (CalculatedPoint point in sub.Points)
        {
            var codes = point.CorridorCodes;
            var inner = Has(codes, innerCode);
            var outer = Has(codes, outerCode);
            if (!inner && !outer) continue;
            var position = Position(point);
            if (inner) part.Inner(position);
            if (outer) part.Outer(position);
        }
        foreach (CalculatedLink link in sub.Links)
        {
            if (linkCode.Length > 0 && !Has(link.CorridorCodes, linkCode)) continue;
            if (linkOnly)
            {
                var vertices = new List<Civil3DMcpPlugin.SectionGeometry.Point>();
                foreach (CalculatedPoint p in link.CalculatedPoints) vertices.Add(Position(p));
                part.CodedLink(vertices);
                continue;
            }
            Civil3DMcpPlugin.SectionGeometry.Point? last = null;
            foreach (CalculatedPoint point in link.CalculatedPoints)
            {
                var position = Position(point);
                if (last.HasValue) part.Link(last.Value, position);
                last = position;
            }
        }
    }
    return geometry;
}

var requests = stations.Length > 0 ? stations.OrderBy(s => s).ToArray()
    : built.Between(double.IsNaN(startStation) ? double.NegativeInfinity : startStation,
        double.IsNaN(endStation) ? double.PositiveInfinity : endStation).ToArray();
var selectedSides = side == "both" ? new[] { "left", "right" } : new[] { side };
// NeedsProcessing selects participation in a rebuild. A selected region on
// a selected baseline can be up to date. IsOutOfDate describes freshness.
var baselineRebuildEnabled = baseline.NeedsProcessing;
var regions = baseline.BaselineRegions.Cast<BaselineRegion>()
    .Select(r => (id: r.RegionGUID, start: r.StartStation, end: r.EndStation, enabled: r.NeedsProcessing)).ToList();
var featureBased = baseline.IsFeatureLineBased();
var detail = view == "detail";
var withRows = detail || view == "table";
var designErrors = new List<string>();
Alignment alignment = null;
Profile profile = null;
var vertical = new List<(double start, double end, object data)>();
if (detail && !featureBased)
{
    try { alignment = Transaction.GetObject(baseline.AlignmentId, OpenMode.ForRead) as Alignment; }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { designErrors.Add("alignment"); }
    try { profile = Transaction.GetObject(baseline.ProfileId, OpenMode.ForRead) as Profile; }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { designErrors.Add("profile"); }
    if (profile != null)
    {
        try
        {
            foreach (ProfileEntity item in profile.Entities)
            {
                var lo = item.StartStation;
                var hi = item.EndStation;
                if (requests.Length == 0 || hi < requests[0] - stationSnapTolerance || lo > requests.Last() + stationSnapTolerance) continue;
                var parabola = item as ProfileParabolaSymmetric;
                vertical.Add((lo, hi, new { type = item.EntityType.ToString(), from = Road.StationKey(lo), to = Road.StationKey(hi),
                    pviStation = parabola == null ? null : Road.StationKey(parabola.PVIStation),
                    pviElevation = parabola?.PVIElevation, k = parabola?.K }));
            }
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { designErrors.Add("profileEntities"); }
    }
}
object Design(double raw)
{
    if (featureBased) return null;
    string display = null;
    object horizontal = null;
    double? elevation = null, grade = null;
    var unavailable = new List<string>();
    if (alignment != null)
    {
        try { display = alignment.GetStationStringWithEquations(raw); }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { unavailable.Add("display"); }
        try
        {
            var entity = alignment.Entities.EntityAtStation(raw);
            horizontal = new { type = entity.EntityType.ToString(), id = entity.EntityId, radius = (entity as AlignmentArc)?.Radius };
        }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { unavailable.Add("horizontal"); }
    }
    if (profile != null)
    {
        try { elevation = profile.ElevationAt(raw); }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { unavailable.Add("profileElevation"); }
        try { grade = profile.GradeAt(raw); }
        catch (System.Exception ex) when (ex is not OperationCanceledException) { unavailable.Add("grade"); }
    }
    return new { display, horizontal, profileElevation = elevation, gradeRaw = grade, unavailable,
        profileEntities = vertical.Where(p => raw >= p.start && raw <= p.end).Select(p => p.data).ToList() };
}

double? Target(string which)
{
    var t = which == "left" ? leftTargetPercent : rightTargetPercent;
    return double.IsFinite(t) ? t : null;
}
var measured = new List<(string side, string key, double width, double slope, bool chord, bool compared, bool outside)>();
var runs = new List<(string side, string first, string last, string sub, Guid? region, int count,
    int index, string worst, double slope, double delta, bool direct)>();
var previous = new Dictionary<string, int>();
var issues = new List<object>();
var counts = new Dictionary<string, int>();
var rows = new List<object>();
var records = new List<object>();
var units = CivilDoc.Settings.DrawingSettings.UnitZoneSettings.DrawingUnits.ToString();
var corridorOutOfDate = corridor.IsOutOfDate;
bool? referenceStale = null;
var referenceUnavailable = false;
if (corridor.IsReferenceObject)
{
    try
    {
        referenceUnavailable = !corridor.IsReferenceValid || !corridor.IsReferencedSourceExisting;
        if (!referenceUnavailable) referenceStale = corridor.IsReferenceStale;
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { referenceUnavailable = true; }
}
var start = Math.Min(stationOffset, requests.Length);
var end = start + Math.Min(requests.Length - start, withRows ? Math.Min(maxStations, limit) : maxStations);
// Keep the measurement definition once, even if the first station is missing.
// The range is part of the definition. Its actual built stations may change.
object ArchiveHeader()
{
    if (records.Count > 0) return null;
    string Scalar(double x) => double.IsFinite(x) ? Road.StationKey(x) : "";
    var handle = corridor.Handle.ToString();
    var definition = new[] { "section-v3", handle, baseline.BaselineGuid.ToString(), units,
        innerCode, outerCode, linkCode, subKey.ToString("X", culture), allowChord.ToString(), side,
        Scalar(stationSnapTolerance), Scalar(leftTargetPercent), Scalar(rightTargetPercent), Scalar(tolerancePoints),
        Scalar(startStation), Scalar(endStation), stationOffset.ToString(culture), maxStations.ToString(culture),
        stations.Length > 0 ? "explicit" : "range" };
    var fields = stations.Length > 0 ? definition.Concat(requests.Select(Scalar)) : definition;
    if (exactCodes) fields = fields.Append("ordinal-codes-v1");
    if (linkOnly) fields = fields.Append("single-link-v1");
    var scopeKey = Road.ComparisonKey(varying ? fields.Append("slope-spans-v1").Concat(schedule.Definition()) : fields);
    return new { format = "road-section-v3", scopeKey, corridorHandle = handle, baselineGuid = baseline.BaselineGuid,
        units, innerCode, outerCode, linkCode, exactCodes, side, corridorOutOfDate, referenceStale, referenceUnavailable, requests = requests.Length,
        startIndex = start, endExclusive = end };
}
void Unavailable(int requestIndex, Civil3DMcpPlugin.StationMatch hit, string status, string reason = null)
{
    if (!archive) return;
    foreach (var which in selectedSides)
        records.Add(new { requestIndex, requestedKey = Road.StationKey(hit.Requested),
            stationKey = hit.Built.HasValue ? Road.StationKey(hit.Built.Value) : null,
            beforeKey = hit.Before.HasValue ? Road.StationKey(hit.Before.Value) : null,
            afterKey = hit.After.HasValue ? Road.StationKey(hit.After.Value) : null,
            side = which, status, reason, sectionScope = ArchiveHeader() });
}
var unique = new HashSet<double>();
var duplicateRequests = 0;
var read = 0;
var missed = 0;
var uncertainRegions = 0;
var rebuildDisabledStations = 0;
var snaps = 0;
void Issue(string status, object data)
{
    counts[status] = counts.TryGetValue(status, out var n) ? n + 1 : 1;
    if (issues.Count < limit) issues.Add(data);
}
void RecordRun(string which, int index, Guid? region, string sub, bool direct, string key, double slope, double delta)
{
    if (region != null && sub != null && previous.TryGetValue(which, out var i))
    {
        var run = runs[i];
        if (run.index + 1 == index && run.sub == sub && run.region == region && run.direct == direct)
        {
            run.last = key;
            run.count++;
            run.index = index;
            if (Math.Abs(delta) > Math.Abs(run.delta)) { run.delta = delta; run.worst = key; run.slope = slope; }
            runs[i] = run;
            return;
        }
    }
    previous[which] = runs.Count;
    runs.Add((which, key, key, sub, region, 1, index, key, slope, delta, direct));
}

for (var pos = stations.Length > 0 ? 0 : start; pos < end; pos++)
{
    var requested = requests[pos];
    var hit = built.Locate(requested, stations.Length > 0 ? stationSnapTolerance : 0);
    var first = hit.Built.HasValue && unique.Add(hit.Built.Value);
    if (pos < start) continue;
    if (!hit.Built.HasValue)
    {
        Unavailable(pos, hit, hit.Status);
        previous.Clear();
        missed++;
        Issue(hit.Status, new { status = hit.Status, requested = Road.StationKey(requested),
            before = hit.Before.HasValue ? Road.StationKey(hit.Before.Value) : null,
            after = hit.After.HasValue ? Road.StationKey(hit.After.Value) : null });
        continue;
    }
    if (!first) { duplicateRequests++; Unavailable(pos, hit, "duplicate"); continue; }
    var raw = hit.Built.Value;
    var key = Road.StationKey(raw);
    if (hit.Status == "snapped") snaps++;
    var index = built.IndexOf(raw);
    var candidates = regions.Where(r => raw >= r.start && raw <= r.end).ToArray();
    var regionIds = candidates.Select(r => r.id).ToArray();
    var regionId = candidates.Length == 1 ? candidates[0].id : (Guid?)null;
    Civil3DMcpPlugin.SectionGeometry geometry;
    string assemblyHandle = null;
    try
    {
        AppliedAssembly applied;
        try { applied = baseline.GetAppliedAssemblyAtStation(raw); }
        catch (System.ArgumentException ex) when (ex is not ArgumentOutOfRangeException) { applied = null; }
        if (applied == null)
        {
            Unavailable(pos, hit, "noAssembly");
            previous.Clear();
            missed++;
            Issue("noAssembly", new { status = "noAssembly", stationKey = key });
            continue;
        }
        var id = applied.AssemblyId;
        if (!id.IsNull) assemblyHandle = id.Handle.ToString();
        geometry = Observe(applied, raw);
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException)
    {
        previous.Clear();
        missed++;
        Unavailable(pos, hit, "readError", ex.Message);
        Issue("readError", new { status = "readError", stationKey = key, reason = ex.Message });
        continue;
    }
    read++;
    bool? rebuildEnabled = regionId == null ? null : baselineRebuildEnabled && candidates[0].enabled;
    if (regionId == null) uncertainRegions++;
    if (rebuildEnabled == false) rebuildDisabledStations++;
    var sides = new List<object>();
    foreach (var which in selectedSides)
    {
        var m = linkOnly ? geometry.MeasureLink(which) : geometry.Measure(which, allowChord);
        var target = schedule.At(which, raw) ?? Target(which);
        var delta = m.SlopePercent - target;
        var outside = delta.HasValue && Math.Abs(delta.Value) > tolerancePoints + 1e-10;
        if (m.SlopePercent.HasValue)
        {
            measured.Add((which, key, m.Width.Value, m.SlopePercent.Value, m.Direct == false, delta.HasValue, outside));
            if (!target.HasValue && schedule.Count(which) > 0)
                Issue("noReference", new { status = "noReference", stationKey = key, side = which });
            if (outside)
                RecordRun(which, index, regionId, m.SubassemblyHandle, m.Direct.Value, key, m.SlopePercent.Value, delta.Value);
        }
        else Issue(m.Status, new { status = m.Status, stationKey = key, side = which });
        if (!outside) previous.Remove(which);
        var status = outside ? "outside" : delta.HasValue ? "within" : m.Status;
        if (archive)
            records.Add(new { requestIndex = pos, stationKey = key, requestedKey = Road.StationKey(requested),
                stationDelta = raw - requested, regionGuids = regionIds, rebuildEnabled,
                assemblyHandle, side = which, status, subassembly = m.SubassemblyHandle, direct = m.Direct,
                innerX = m.Inner?.X, innerY = m.Inner?.Y, outerX = m.Outer?.X, outerY = m.Outer?.Y,
                innerOffset = m.Inner?.Offset, innerElevation = m.Inner?.Z, outerOffset = m.Outer?.Offset, outerElevation = m.Outer?.Z,
                width = m.Width, slopePercent = m.SlopePercent, targetPercent = target, deltaPoints = delta,
                sectionScope = ArchiveHeader(),
                // Numeric result cells have ten significant digits. Retain the
                // exact inputs to a later comparison, in drawing units and percent.
                exact = !m.SlopePercent.HasValue ? null : new[] { m.Inner.Value.Offset, m.Inner.Value.Z,
                    m.Outer.Value.Offset, m.Outer.Value.Z, m.Width.Value, m.SlopePercent.Value,
                    m.Inner.Value.X.Value, m.Inner.Value.Y.Value, m.Outer.Value.X.Value, m.Outer.Value.Y.Value }
                    .Select(v => v.ToString("R", culture)).ToArray() });
        if (!withRows) continue;
        if (detail)
            sides.Add(new { side = which, status, subassembly = m.SubassemblyHandle, direct = m.Direct,
                innerOffset = m.Inner?.Offset, innerElevation = m.Inner?.Z, outerOffset = m.Outer?.Offset, outerElevation = m.Outer?.Z,
                width = m.Width, slopePercent = m.SlopePercent, targetPercent = target, deltaPoints = delta });
        else sides.Add(varying
            ? new object[] { which, status, m.SubassemblyHandle, m.Direct, m.Width, m.SlopePercent, delta, target }
            : new object[] { which, status, m.SubassemblyHandle, m.Direct, m.Width, m.SlopePercent, delta });
    }
    if (withRows)
    {
        var source = requested == raw ? null : Road.StationKey(requested);
        rows.Add(detail ? new { stationKey = key, requestedKey = source, stationDelta = raw - requested, regionGuids = regionIds,
                assemblyHandle, rebuildEnabled, sides, design = Design(raw) }
            : new object[] { key, source, regionIds, assemblyHandle, sides });
    }
}

object Summary(string which)
{
    var hits = measured.Where(p => p.side == which).ToList();
    var target = Target(which);
    var count = schedule.Count(which);
    var compared = hits.Count(h => h.compared);
    var min = hits.OrderBy(h => h.slope).FirstOrDefault();
    var max = hits.OrderByDescending(h => h.slope).FirstOrDefault();
    return new { side = which, targetPercent = target, measurements = hits.Count, chords = hits.Count(h => h.chord),
        schedule = count > 0 ? new { spans = count, compared, withoutTarget = hits.Count - compared,
            coverage = compared == 0 ? "unknown" :
                compared < end - start - duplicateRequests || requests.Length > end - start ? "partial" : "complete" } : null,
        outside = compared > 0 ? hits.Count(h => h.outside) : (int?)null,
        minWidth = hits.Select(h => (double?)h.width).Min(), maxWidth = hits.Select(h => (double?)h.width).Max(),
        minSlope = hits.Count > 0 ? new { stationKey = min.key, percent = min.slope } : null,
        maxSlope = hits.Count > 0 ? new { stationKey = max.key, percent = max.slope } : null };
}
var issueCount = counts.Values.Sum();
var expected = (end - start - duplicateRequests) * selectedSides.Length;
return new
{
    success = true, view, corridor = corridor.Name, corridorHandle = corridor.Handle.ToString(),
    corridorOutOfDate, referenceStale, referenceUnavailable,
    baseline = baseline.Name, baselineGuid = baseline.BaselineGuid, featureBased,
    units,
    innerCode, outerCode, linkCode, exactCodes, mergedCodes = exactCodes ? null : labels.GroupBy(c => c, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.OrderBy(c => c, StringComparer.Ordinal).ToArray()).ToArray(), linkOnly, allowChord,
    tolerancePoints = double.IsFinite(tolerancePoints) ? tolerancePoints : (double?)null,
    coverage = requests.Length == 0 ? "empty" : expected == 0 || measured.Count == 0 ? "unknown"
        : measured.Count < expected || requests.Length > end - start ? "partial" : "complete",
    requests = requests.Length, stationOffset = start, processed = end - start, duplicateRequests, snaps,
    stationsRead = read, unavailableStations = missed, uncertainRegions, baselineRebuildEnabled, rebuildDisabledStations,
    expectedMeasurements = expected, measured = measured.Count,
    nextStationOffset = end < requests.Length ? end : (int?)null,
    statistics = selectedSides.Select(Summary).ToList(),
    offsetAssemblyParts = offsetParts.Count > 0 ? offsetParts.Values.ToList() : null,
    designErrors, issueCount, issueCounts = counts, issuesComplete = issueCount == issues.Count,
    runCount = runs.Count, runsComplete = runs.Count <= limit,
    archive = archive ? SaveTable("road-section", records, compact: true) : null,
    deviations = runs.Take(limit).Select(r => new { r.side, r.first, r.last, r.count, subassembly = r.sub, regionGuid = r.region, r.direct,
        worstKey = r.worst, slopePercent = r.slope, deltaPoints = r.delta }).ToList(),
    issues,
    columns = view == "table" ? new { rows = new[] { "stationKey", "requestedKey", "regionGuids", "assemblyHandle", "sides" },
        sides = varying ? new[] { "side", "status", "subassembly", "direct", "width", "slopePercent", "deltaPoints", "targetPercent" }
            : new[] { "side", "status", "subassembly", "direct", "width", "slopePercent", "deltaPoints" } } : null,
    rows
};
```

## Usage Notes

- Start with `corridor_code_inventory` in built view. Verify a direct segment, its layer and its endpoints at an exact key using `corridor_applied_section`. Point and link names belong to separate namespaces. Use `exactCodes: true` to keep case and spaces in labels. Use the same mode for both snapshots. Split calls by side, region or subassembly if codes differ.
- With only `linkCode`, a unique two-vertex link on each requested side supplies both endpoints. Point labels can be absent or equal. A second candidate, a crossing, a multi-segment link, missing vertices or zero width leaves that side unmeasured. Use `subassemblyHandle`, `side` and an appropriate range to isolate a strip. Supplying a point pair always uses the point method, even if it fails.
- The archive records both endpoints in world XY. In a comparison, `moved` checks each endpoint's plan distance against the distance tolerance. Inspect `delta.innerShift` and `delta.outerShift`. Unavailable or stale corridor references cannot establish an unchanged section.
- For before/after verification, capture this same archive again in a fresh query after rebuilding. Call `civil3d_skills` with `action: "result"`, the later `archive.resultRef` as `resultRef` and the earlier one as `slice.compareTo`. Inspect `snapshot.comparison` and both source stamps. Guide topic `results` explains tolerances and filters. Target assignments need their own `road_context` check.

- `view: "archive"` adds a table of both successful and unavailable observations, one per ordered request and selected side within the `maxStations` page. Duplicate requests are marked and never counted as new measurements. `limit` only shortens the inline issues and runs. Check `archive.complete`, then use `civil3d_skills` action `result` with `archive.resultRef`. Filter on `side`, `stationKey`, `status` (for example `outside`) or `subassembly`. Only measured rows have a slope.
- Select point codes with `corridor_points_by_code` or `corridor_applied_section`. Confirm that they represent the intended strip. Each measurement uses two points from a single applied subassembly occurrence. Negative offsets are left. A point on the axis can be the inner point on either side.
- The default needs one unique outward pair joined by a direct segment. A specified link code filters eligible segments. Coincident copies of the same point in one occurrence are counted once. Endpoint matching uses 1e-8 drawing units. Width must exceed 1e-9. With `allowChord`, the result can describe an average across breaks. Review `direct` and the chord count.
- `offsetAssemblyParts` names the measured subassemblies of an offset assembly; select one with `subassemblyHandle`, because the main assembly usually has the same codes on that side. With `measuredFrom: "offsetBaseline"` the offset assembly follows its own alignment and profile or feature line, and side, offset and outward direction count from that one. Elevations and XY are in the drawing in both cases.
- `mergedCodes` lists labels that differ only in upper and lower case and were treated as one code because `exactCodes` is false. If they are different edges or layers, repeat with `exactCodes: true`.
- Slope is 100 times outer minus inner drawing elevation divided by the positive horizontal offset difference. Negative means falling outwards. Delta in percentage points is measured minus target. A comparison uses a 1e-10 point numeric allowance. A deviation is evidence to inspect.
- Supply an independent reference using side constants or `slopeSpans`, for example `[["right",560,590,-2.5,-0.8,"Linear"]]`. Evaluate at the built raw station. Spans take precedence over a side constant. Shared endpoints must agree, and spans on one side cannot overlap. Put a flat span between transitions to hold its grade. Uncovered measurements without a constant stay unclassified. Read `statistics[].schedule.coverage` separately from geometry coverage. `outside` is null without any comparison. The table adds a target column when spans are present.
- Civil transition parameters can use different units, sign conventions, or an entirely different quantity. Confirm the intended outward percentage and the interpolation type. Never infer the required design from an observed transition alone.
- Without targets only measurements, issues and extrema are reported. Grouped deviations require consecutive built station indices, the same region, side, subassembly and measurement method. Unavailable places, ties and shared boundaries break runs. No interpolation. Duplicate snapped requests contribute once.
- `detail` adds exact request keys, coordinates in the section plane, the display station, horizontal entity and profile information on alignment-based baselines. Symmetric parabola PVI elevation is the tangent intersection. Profile elevation is evaluated on the profile. `gradeRaw` is the native Profile.GradeAt output. Display stations can repeat. The recipe never reads applied parameter overrides or recalculates superelevation.
- Check station coverage, unknown regions, read errors, missing design context, reference and rebuild state before design use. Coverage counts measured sides on the requested page. Inspect `corridorOutOfDate` independently of `baselineRebuildEnabled`. `rebuildDisabledStations` counts stations with exactly one region excluded by either rebuild switch. An excluded region can retain old geometry even in a current corridor. Comparisons cannot verify these stations or an ambiguous region. Re-capture both archives after upgrading from section format v2. Page inputs must be unchanged. For detail and table views the smaller of limit and maxStations caps a page. For exceptions, narrow the window or raise limit if issues or runs are incomplete.
