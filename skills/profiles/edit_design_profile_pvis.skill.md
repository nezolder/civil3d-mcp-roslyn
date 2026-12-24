---
name: edit_design_profile_pvis
category: profiles
description: Edit the PVIs and vertical curves of an existing design profile in place - raise, move, add or remove PVIs, set curves by length or K, or replace the whole PVI list - keeping its handle, labels and corridor links
requires_write: true
aliases: ["hossz-szelvény töréspontjainak szerkesztése", "tervezett hossz-szelvény módosítása", "töréspont emelése vagy süllyesztése", "lekerekítő ív hosszának vagy K-értékének átállítása", "edit profile PVIs", "raise or lower PVIs of a design profile", "move, add or remove a PVI", "change vertical curve length or K value"]
workflow_tags: ["modeling"]
tested_civil_version: "2025"
validation_summary: "Live 2025.2.6: raise, move, add, remove, curves by length and by K, a whole layout, refusals, read back from drawing and file; 20 random layouts; the corridor followed, also with spirals; refused when an automatic rebuild would miss a file. Project profiles unverified."
verify_after: "Check the returned pviData with `profile_design_check`, then rebuild the corridors listed in corridorsToRebuild."
parameters:
  - name: profileHandle
    type: string
    required: true
    description: Hex handle of a local finished-ground design profile
  - name: expectedAlignmentHandle
    type: string
    required: false
    description: Refuse unless the profile belongs to this alignment (default "")
  - name: raiseBy
    type: double
    required: false
    description: Add this elevation to the existing PVIs from raiseFrom to raiseTo; negative lowers (default 0.0)
  - name: raiseFrom
    type: double
    required: false
    description: First station of the raised PVIs; NaN starts at the first PVI (default double.NaN)
  - name: raiseTo
    type: double
    required: false
    description: Last station of the raised PVIs; NaN ends at the last PVI (default double.NaN)
  - name: movePvis
    type: array
    required: false
    description: Rows of station (present), newStation and newElevation; a PVI cannot pass a neighbour
  - name: addPvis
    type: array
    required: false
    description: Rows of station, elevation and curveLength (0 for no curve; the K-value with curveMode k)
  - name: removeStations
    type: array
    required: false
    description: Present stations of PVIs to remove with their curves; the first and last PVI can only be moved
  - name: setCurves
    type: array
    required: false
    description: Rows of station (in the edited profile) and curveLength (the K-value with curveMode k); 0 removes the curve
  - name: pviData
    type: array
    required: false
    description: Instead of the edits above - the complete new list of station, elevation and curveLength rows, as in create_design_profile_from_pvis
  - name: curveMode
    type: string
    required: false
    description: length or k - meaning of every curve value given (default length)
  - name: minCurveLength
    type: double
    required: false
    description: Refuse a changed curve that would become shorter than this; 0 switches the check off (default 0.0)
  - name: stationTolerance
    type: double
    required: false
    description: Largest distance between a given station and the PVI it names (default 0.001)
  - name: allowMissingSubassemblyFiles
    type: bool
    required: false
    description: Go on although Civil 3D cannot find the file of a subassembly (default false); a corridor that is rebuilt automatically then loses the points of such a subassembly
---

## Code Template

```csharp
var profileHandle = "PROFILE_HANDLE";
var expectedAlignmentHandle = "";
var raiseBy = 0.0;
var raiseFrom = double.NaN;
var raiseTo = double.NaN;
var movePvis = new (double station, double newStation, double newElevation)[] { };
var addPvis = new (double station, double elevation, double curveLength)[] { };
var removeStations = new double[] { };
var setCurves = new (double station, double curveLength)[] { };
var pviData = new (double station, double elevation, double curveLength)[] { };
var curveMode = "length";
var minCurveLength = 0.0;
var stationTolerance = 0.001;
var allowMissingSubassemblyFiles = false;

var culture = System.Globalization.CultureInfo.InvariantCulture;
const double exact = 1e-6;
movePvis ??= new (double station, double newStation, double newElevation)[] { };
addPvis ??= new (double station, double elevation, double curveLength)[] { };
removeStations ??= new double[] { };
setCurves ??= new (double station, double curveLength)[] { };
pviData ??= new (double station, double elevation, double curveLength)[] { };
curveMode = (curveMode ?? "").Trim().ToLowerInvariant();
if (curveMode != "length" && curveMode != "k") return RejectWrite("curveMode must be length or k.");
if (!double.IsFinite(raiseBy)) return RejectWrite("raiseBy must be finite.");
if (!double.IsFinite(minCurveLength) || minCurveLength < 0) return RejectWrite("minCurveLength must be finite and not negative.");
if (!double.IsFinite(stationTolerance) || stationTolerance < 0 || stationTolerance > 1)
    return RejectWrite("stationTolerance must be between 0 and 1.");
if (movePvis.Any(p => !double.IsFinite(p.station) || !double.IsFinite(p.newStation) || !double.IsFinite(p.newElevation))
    || addPvis.Any(p => !double.IsFinite(p.station) || !double.IsFinite(p.elevation) || !double.IsFinite(p.curveLength) || p.curveLength < 0)
    || removeStations.Any(s => !double.IsFinite(s))
    || setCurves.Any(p => !double.IsFinite(p.station) || !double.IsFinite(p.curveLength) || p.curveLength < 0)
    || pviData.Any(p => !double.IsFinite(p.station) || !double.IsFinite(p.elevation) || !double.IsFinite(p.curveLength) || p.curveLength < 0))
    return RejectWrite("Stations, elevations and nonnegative curve values must be finite.");
var replaceAll = pviData.Length > 0;
var singleEdits = raiseBy != 0 || movePvis.Length + addPvis.Length + removeStations.Length + setCurves.Length > 0;
if (replaceAll == singleEdits)
    return RejectWrite(replaceAll ? "pviData is the complete new list; do not combine it with the other edits." : "Give at least one edit, or the complete pviData.");
if (raiseBy == 0 && (!double.IsNaN(raiseFrom) || !double.IsNaN(raiseTo))) return RejectWrite("raiseFrom and raiseTo need raiseBy.");
if (pviData.Length == 1 || pviData.Length > 500 || movePvis.Length + addPvis.Length + removeStations.Length + setCurves.Length > 500)
    return RejectWrite("Give 2 to 500 PVIs, or at most 500 edits.");
string Text(double v) => v.ToString("0.######", culture);

// Host access starts here.
ObjectId Resolve(string text) =>
    long.TryParse((text ?? "").Trim(), System.Globalization.NumberStyles.HexNumber, culture, out var value)
        && value > 0 && Database.TryGetObjectId(new Handle(value), out var id) && !id.IsErased ? id : ObjectId.Null;
var profileId = Resolve(profileHandle);
var profile = profileId.IsNull ? null : Transaction.GetObject(profileId, OpenMode.ForRead) as Profile;
if (profile == null) return RejectWrite("profileHandle does not resolve to a profile in this drawing.");
if (profile.ProfileType != ProfileType.FG)
    return RejectWrite("Only a finished-ground design profile can be edited here.", new { type = profile.ProfileType.ToString() });
if (profile.IsReferenceObject) return RejectWrite("The profile is a data reference; edit it in its source drawing.");
var alignment = profile.AlignmentId.IsNull ? null : Transaction.GetObject(profile.AlignmentId, OpenMode.ForRead) as Alignment;
if (alignment == null) return RejectWrite("The parent alignment is unavailable.");
if (!string.IsNullOrWhiteSpace(expectedAlignmentHandle) && Resolve(expectedAlignmentHandle) != profile.AlignmentId)
    return RejectWrite("The profile belongs to another alignment.", new { alignmentHandle = alignment.Handle.ToString(), alignment = alignment.Name });
if (alignment.StationEquations.Count != 0) return RejectWrite("The alignment has station equations; this recipe needs plain stations.");
if (profile.PVIs.Count < 2) return RejectWrite("The profile has fewer than two PVIs.");

// The present layout. A curve is "length" or "k" by what it keeps when a tangent moves; "other" is anything this recipe cannot recalculate.
var old = new List<(double station, double elevation, string curve, double value, double start, double end, string type)>();
foreach (ProfilePVI pvi in profile.PVIs)
{
    var curve = pvi.VerticalCurve;
    if (curve == null) { old.Add((pvi.Station, pvi.Elevation, "none", 0, pvi.Station, pvi.Station, null)); continue; }
    var parabola = curve as ProfileParabolaSymmetric;
    var kind = parabola == null || curve.Constraint1 != ProfileEntityConstraintType.Free ? "other"
        : curve.Constraint2 == EntityVerticalConstraintType.CurveLength ? "length"
        : curve.Constraint2 == EntityVerticalConstraintType.KValue || curve.Constraint2 == EntityVerticalConstraintType.Radius ? "k" : "other";
    old.Add((pvi.Station, pvi.Elevation, kind, kind == "length" ? curve.EndStation - curve.StartStation : kind == "k" ? parabola.K : double.NaN,
        curve.StartStation, curve.EndStation, curve.EntityType + "/" + curve.Constraint2));
}
for (var i = 1; i < old.Count; i++)
    if (!(old[i].station > old[i - 1].station)) return RejectWrite("The present PVI stations do not increase; correct the profile by hand first.", new { station = old[i].station });
var last = old.Count - 1;
int Find(double station)
{
    var best = 0;
    for (var i = 1; i < old.Count; i++) if (Math.Abs(old[i].station - station) < Math.Abs(old[best].station - station)) best = i;
    return Math.Abs(old[best].station - station) <= stationTolerance ? best : -1;
}
object NoPvi(double station) => new { station, nearest = old.OrderBy(p => Math.Abs(p.station - station)).Take(3).Select(p => p.station).ToList() };

// The edited layout: "from" is the present index of a PVI that stays, -1 for a new one.
var plan = new List<(int from, double station, double elevation, string curve, double value)>();
if (replaceAll)
{
    for (var i = 1; i < pviData.Length; i++)
        if (!(pviData[i].station > pviData[i - 1].station)) return RejectWrite("pviData stations must increase strictly.", new { station = pviData[i].station });
    for (var i = 0; i < pviData.Length; i++)
    {
        var from = i == 0 ? 0 : i == pviData.Length - 1 ? last : Find(pviData[i].station);
        if (i > 0 && i < pviData.Length - 1 && (from == 0 || from == last || plan.Any(p => p.from == from))) from = -1;
        plan.Add((from, pviData[i].station, pviData[i].elevation, pviData[i].curveLength > 0 ? curveMode : "none", pviData[i].curveLength));
    }
}
else
{
    var removed = new HashSet<int>();
    foreach (var station in removeStations)
    {
        var i = Find(station);
        if (i < 0) return RejectWrite("No PVI at a station to remove.", NoPvi(station));
        if (i == 0 || i == last) return RejectWrite("The first and the last PVI cannot be removed; move them instead.", new { station });
        if (!removed.Add(i)) return RejectWrite("A PVI is removed twice.", new { station });
    }
    var moves = new Dictionary<int, (double station, double elevation)>();
    foreach (var move in movePvis)
    {
        var i = Find(move.station);
        if (i < 0) return RejectWrite("No PVI at a station to move.", NoPvi(move.station));
        if (removed.Contains(i) || moves.ContainsKey(i)) return RejectWrite("A PVI is edited twice.", new { station = move.station });
        moves.Add(i, (move.newStation, move.newElevation));
    }
    var raised = 0;
    for (var i = 0; i < old.Count; i++)
    {
        if (removed.Contains(i)) continue;
        var (station, elevation) = (old[i].station, old[i].elevation);
        var inRange = raiseBy != 0 && !(station < raiseFrom - stationTolerance) && !(station > raiseTo + stationTolerance);
        if (inRange) raised++;
        if (inRange && moves.ContainsKey(i)) return RejectWrite("A PVI is both moved and raised; give its final elevation in movePvis and leave it out of the raised range.", new { station });
        if (moves.TryGetValue(i, out var target)) (station, elevation) = target;
        else if (inRange) elevation += raiseBy;
        plan.Add((i, station, elevation, old[i].curve, old[i].value));
    }
    if (raiseBy != 0 && raised == 0) return RejectWrite("No PVI lies between raiseFrom and raiseTo.");
    for (var i = 1; i < plan.Count; i++)
        if (!(plan[i].station > plan[i - 1].station + exact))
            return RejectWrite("A moved PVI would reach or pass its neighbour.", new { station = plan[i].station, neighbour = plan[i - 1].station });
    foreach (var add in addPvis)
    {
        var at = plan.FindIndex(p => p.station > add.station);
        if (at < 0) at = plan.Count;
        if (plan.Any(p => Math.Abs(p.station - add.station) <= Math.Max(stationTolerance, exact)))
            return RejectWrite("There is already a PVI at an added station; use movePvis or setCurves.", new { add.station });
        plan.Insert(at, (-1, add.station, add.elevation, add.curveLength > 0 ? curveMode : "none", add.curveLength));
    }
    var curvesSet = new HashSet<int>();
    foreach (var set in setCurves)
    {
        // The nearest one: a large tolerance can cover two PVIs.
        var i = Enumerable.Range(0, plan.Count).OrderBy(k => Math.Abs(plan[k].station - set.station)).First();
        if (Math.Abs(plan[i].station - set.station) > stationTolerance) return RejectWrite("No PVI of the edited profile at a setCurves station.", new { set.station, pvis = plan.OrderBy(p => Math.Abs(p.station - set.station)).Take(3).Select(p => p.station).ToList() });
        if (!curvesSet.Add(i) || plan[i].from < 0) return RejectWrite("The curve of this PVI is already given.", new { set.station });
        plan[i] = (plan[i].from, plan[i].station, plan[i].elevation, set.curveLength > 0 ? curveMode : "none", set.curveLength);
    }
}
var n = plan.Count;
if (plan[0].station < alignment.StartingStation - exact || plan[n - 1].station > alignment.EndingStation + exact)
    return RejectWrite("The edited profile would leave the alignment.", new { alignmentStart = alignment.StartingStation, alignmentEnd = alignment.EndingStation });
if (plan[0].curve != "none" || plan[n - 1].curve != "none") return RejectWrite("The first and the last PVI cannot have a vertical curve.");

// Curve extents of the edited layout, and which present curves have to be taken out and made again.
double Grade(int i) => (plan[i + 1].elevation - plan[i].elevation) / (plan[i + 1].station - plan[i].station);
bool Moved(int i) => plan[i].from < 0 || Math.Abs(plan[i].station - old[plan[i].from].station) > 1e-9;
bool Lifted(int i) => plan[i].from >= 0 && Math.Abs(plan[i].elevation - old[plan[i].from].elevation) > 1e-9;
var start = plan.Select(p => p.station).ToArray();
var end = plan.Select(p => p.station).ToArray();
var remake = new bool[n];
var changed = new bool[n];
for (var i = 0; i < n; i++)
{
    var p = plan[i];
    var was = p.from < 0 ? (station: p.station, elevation: p.elevation, curve: "none", value: 0.0, start: p.station, end: p.station, type: (string)null) : old[p.from];
    changed[i] = Moved(i) || Lifted(i) || p.curve != was.curve || (p.curve != "none" && p.curve != "other" && Math.Abs(p.value - was.value) > exact * Math.Max(1, was.value));
    if (p.curve == "none") continue;
    // Neighbours that are other PVIs than before, or stand elsewhere, change the room and the tangents of the curve.
    var stationsChange = Moved(i) || Moved(i - 1) || Moved(i + 1) || plan[i - 1].from != p.from - 1 || plan[i + 1].from != p.from + 1;
    var tangentsChange = stationsChange || Lifted(i - 1) || Lifted(i) || Lifted(i + 1);
    if (p.curve == "other")
    {
        if (tangentsChange) return RejectWrite($"The curve at station {Text(was.station)} ({was.type}) is not a free symmetric parabola set by length, K or radius; give its new value in setCurves or edit it by hand.");
        (start[i], end[i]) = (was.start, was.end);
        continue;
    }
    var change = Math.Abs(Grade(i) - Grade(i - 1)) * 100;
    if (!double.IsFinite(change) || change <= 1e-7) return RejectWrite($"The tangents at station {Text(p.station)} have the same grade; a vertical curve needs two different ones.");
    var length = p.curve == "k" ? p.value * change : p.value;
    if (!double.IsFinite(length) || length <= exact) return RejectWrite($"The curve at station {Text(p.station)} would have no usable length.");
    (start[i], end[i]) = (p.station - length / 2, p.station + length / 2);
    var sameCurve = p.curve == was.curve && Math.Abs(p.value - was.value) <= exact * Math.Max(1, was.value);
    var lengthChanges = Math.Abs(length - (was.end - was.start)) > exact * Math.Max(1, length);
    remake[i] = !sameCurve || stationsChange || (tangentsChange && p.curve == "k");
    if ((remake[i] || lengthChanges) && minCurveLength > 0 && length < minCurveLength - exact)
        return RejectWrite($"The curve at station {Text(p.station)} would be {Text(length)} long, shorter than minCurveLength {Text(minCurveLength)}.");
    changed[i] |= lengthChanges;
}
for (var i = 1; i < n; i++)
{
    if (!(changed[i] || changed[i - 1] || remake[i] || remake[i - 1]) || end[i - 1] <= start[i] + exact) continue;
    var room = plan[i].station - plan[i - 1].station;
    return RejectWrite($"The curves do not fit between the PVIs at {Text(plan[i - 1].station)} and {Text(plan[i].station)}: the half lengths {Text(end[i - 1] - plan[i - 1].station)} and {Text(plan[i].station - start[i])} need more than the {Text(room)} there.");
}
var kept = plan.Where(p => p.from >= 0).Select(p => p.from).ToHashSet();
var removedRows = old.Select((p, i) => (p, i)).Where(x => !kept.Contains(x.i)).ToList();
if (removedRows.Count == 0 && !changed.Any(c => c)) return RejectWrite("The profile already has this layout; nothing to change.");

// The corridors on this profile, and those whose uses Civil 3D cannot tell.
// Civil 3D builds a subassembly without any point when it cannot find its file, and gives no error and no out-of-date mark for it.
List<string> MissingFiles(Corridor c)
{
    var files = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
    if (c.IsReferenceObject) return files.ToList();
    foreach (var assemblyId in c.Baselines.Cast<Baseline>().SelectMany(b => b.BaselineRegions.Cast<BaselineRegion>()).Select(r => r.AssemblyId).Where(id => !id.IsNull).Distinct().ToList())
    {
        var made = (Autodesk.Civil.DatabaseServices.Assembly)Transaction.GetObject(assemblyId, OpenMode.ForRead);
        var groups = made.Groups.Cast<AssemblyGroup>().Concat(made.OffsetAssemblies.Cast<OffsetAssembly>().SelectMany(side => side.Groups.Cast<AssemblyGroup>()));
        foreach (var id in groups.SelectMany(group => group.GetSubassemblyIds().Cast<ObjectId>()))
            if (Transaction.GetObject(id, OpenMode.ForRead) is Autodesk.Civil.DatabaseServices.Subassembly part && part.Status == SubassemblyStatus.FileNotFound)
                files.Add(part.GeometryGenerator?.ProjectOrAssemblyName ?? part.Name);
    }
    return files.ToList();
}
var usesOf = new Dictionary<ObjectId, (List<string> uses, List<string> missing)>();
var readErrors = 0;
foreach (ObjectId id in CivilDoc.CorridorCollection)
{
    if (!(Transaction.GetObject(id, OpenMode.ForRead) is Corridor corridor)) continue;
    var uses = new List<string>();
    List<string> missing = null;
    try
    {
        foreach (Baseline baseline in corridor.Baselines)
        {
            if (!baseline.IsFeatureLineBased() && baseline.ProfileId == profileId) uses.Add("baseline " + baseline.Name);
            if (baseline.BaselineRegions.Cast<BaselineRegion>().Any(region => region.OffsetBaselines.Cast<OffsetBaseline>().Any(offset => !offset.IsFeatureLineBased() && offset.ProfileId == profileId)))
                uses.Add("offset baseline on " + baseline.Name);
        }
        if (corridor.GetTargets().Cast<SubassemblyTargetInfo>().Any(t => t.TargetIds.Contains(profileId))) uses.Add("elevation target");
        missing = MissingFiles(corridor);
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { readErrors++; uses.Add("unreadable: " + ex.GetType().Name); }
    // The targets of a subassembly without its file are not listed, so this profile can be one of them.
    if (missing?.Count > 0 && uses.Count == 0) uses.Add("unknown: targets of subassemblies whose files are missing");
    if (uses.Count > 0) usesOf[id] = (uses, missing);
    if (missing?.Count > 0 && corridor.RebuildAutomatic && !allowMissingSubassemblyFiles)
        return RejectWrite("A corridor that Civil 3D rebuilds automatically follows this profile, and Civil 3D cannot find the files of some of its subassemblies: it would build them without any point. Make the files reachable (network drive, VPN, country kit) and open the drawing again, or have the automatic rebuild switched off.",
            new { corridor = corridor.Name, corridorHandle = corridor.Handle.ToString(), uses, missingSubassemblyFiles = missing });
}

// The height change is a parabola between two neighbouring break points of the old and new layout, so three heights per interval give its exact extremes.
var from0 = Math.Max(profile.StartingStation, plan[0].station);
var to0 = Math.Min(profile.EndingStation, plan[n - 1].station);
var breaks = new List<double>();
foreach (var s in old.SelectMany(p => new[] { p.station, p.start, p.end }).Concat(start).Concat(end).Concat(plan.Select(p => p.station)).Append(from0).Append(to0).OrderBy(s => s))
    if (s >= from0 && s <= to0 && (breaks.Count == 0 || s - breaks[^1] > exact)) breaks.Add(s);
var samples = new List<double>();
for (var i = 0; i < breaks.Count; i++) { if (i > 0) samples.Add((breaks[i - 1] + breaks[i]) / 2); samples.Add(breaks[i]); }
var heightsBefore = samples.Select(s => profile.ElevationAt(s)).ToArray();
var rangeBefore = (start: profile.StartingStation, end: profile.EndingStation);

// Apply: take out the curves that change, then remove, move and add PVIs, then make the curves again.
var edited = (Profile)Transaction.GetObject(profileId, OpenMode.ForWrite);
ProfilePVI At(double station)
{
    ProfilePVI best = null;
    foreach (ProfilePVI pvi in edited.PVIs) if (best == null || Math.Abs(pvi.Station - station) < Math.Abs(best.Station - station)) best = pvi;
    if (best == null || Math.Abs(best.Station - station) > exact) throw new InvalidOperationException($"The PVI at station {Text(station)} was not found while editing; nothing was changed.");
    return best;
}
string Failed(string what, System.Exception ex) => $"Civil 3D refused to {what} ({ex.Message.Trim()}); nothing was changed.";
for (var i = 0; i < n; i++)
{
    if (plan[i].from < 0) continue;
    var was = old[plan[i].from];
    if (was.curve == "none" || (plan[i].curve != "none" && !remake[i])) continue;
    try { edited.Entities.Remove(At(was.station).VerticalCurve); }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { throw new InvalidOperationException(Failed($"take out the curve at station {Text(was.station)}", ex), ex); }
}
foreach (var row in removedRows)
{
    try { edited.PVIs.Remove(At(row.p.station)); }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { throw new InvalidOperationException(Failed($"remove the PVI at station {Text(row.p.station)}", ex), ex); }
}
// A PVI moved past another one is silently reordered: right-going ones from the right end, then left-going ones from the left, never meet.
var goingRight = Enumerable.Range(0, n).Where(i => plan[i].from >= 0 && plan[i].station > old[plan[i].from].station).Reverse();
var goingLeft = Enumerable.Range(0, n).Where(i => plan[i].from >= 0 && plan[i].station < old[plan[i].from].station);
foreach (var i in goingRight.Concat(goingLeft).ToList())
{
    var was = old[plan[i].from].station;
    if (!Moved(i)) continue;
    try { At(was).Station = plan[i].station; }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { throw new InvalidOperationException(Failed($"move the PVI from station {Text(was)} to {Text(plan[i].station)}", ex), ex); }
}
for (var i = 0; i < n; i++)
{
    if (!Lifted(i)) continue;
    try { At(plan[i].station).Elevation = plan[i].elevation; }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { throw new InvalidOperationException(Failed($"set the elevation of the PVI at station {Text(plan[i].station)}", ex), ex); }
}
for (var i = 0; i < n; i++)
{
    if (plan[i].from >= 0) continue;
    var count = edited.PVIs.Count;
    try { edited.PVIs.AddPVI(plan[i].station, plan[i].elevation); }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { throw new InvalidOperationException(Failed($"add a PVI at station {Text(plan[i].station)}", ex), ex); }
    // Inside a curve Civil 3D adds nothing and reports nothing.
    if (edited.PVIs.Count != count + 1) throw new InvalidOperationException($"Civil 3D did not add the PVI at station {Text(plan[i].station)}; nothing was changed.");
}
for (var i = 0; i < n; i++)
{
    if (!remake[i]) continue;
    try
    {
        if (plan[i].curve == "k") edited.Entities.AddFreeSymmetricParabolaByPVIAndK(At(plan[i].station), plan[i].value);
        else edited.Entities.AddFreeSymmetricParabolaByPVIAndCurveLength(At(plan[i].station), plan[i].value);
    }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { throw new InvalidOperationException(Failed($"make the curve {Text(start[i])} to {Text(end[i])} at station {Text(plan[i].station)}", ex), ex); }
}

// Everything must read back as planned; a difference throws, and the host rolls the edit back.
if (edited.PVIs.Count != n) throw new InvalidOperationException($"The edited profile has {edited.PVIs.Count} PVIs instead of {n}; nothing was changed.");
var changes = new List<object>();
var layout = new List<object>();
var simple = true;
for (var i = 0; i < n; i++)
{
    var p = plan[i];
    var pvi = edited.PVIs[i];
    if (Math.Abs(pvi.Station - p.station) > exact || Math.Abs(pvi.Elevation - p.elevation) > exact)
        throw new InvalidOperationException($"PVI {i} reads back at {Text(pvi.Station)} / {Text(pvi.Elevation)} instead of {Text(p.station)} / {Text(p.elevation)}; nothing was changed.");
    var curve = pvi.VerticalCurve;
    var parabola = curve as ProfileParabolaSymmetric;
    var room = exact * Math.Max(1, end[i] - start[i]);
    if ((curve == null) != (p.curve == "none") || (curve != null && (Math.Abs(curve.StartStation - start[i]) > room || Math.Abs(curve.EndStation - end[i]) > room)))
        throw new InvalidOperationException($"The curve at station {Text(p.station)} reads back as {(curve == null ? "none" : Text(curve.StartStation) + " to " + Text(curve.EndStation))} instead of {(p.curve == "none" ? "none" : Text(start[i]) + " to " + Text(end[i]))}; nothing was changed.");
    // profile_design_check takes only symmetric curves that do not touch.
    if (p.curve == "other" || (i > 0 && end[i - 1] >= start[i] - exact)) simple = false;
    var length = curve == null ? 0.0 : curve.EndStation - curve.StartStation;
    layout.Add(new { station = pvi.Station, elevation = pvi.Elevation, curveLength = length });
    if (!changed[i]) continue;
    var was = p.from < 0 ? default : old[p.from];
    changes.Add(new
    {
        change = p.from < 0 ? "added" : Moved(i) ? "moved" : Lifted(i) ? "raised" : "curve",
        station = pvi.Station, elevation = pvi.Elevation, curveLength = length, k = parabola?.K, radius = parabola?.Radius, curveKeeps = p.curve == "none" ? null : p.curve,
        before = p.from < 0 ? null : new { station = was.station, elevation = was.elevation, curveLength = was.end - was.start, curveKeeps = was.curve == "none" ? null : was.curve }
    });
}
foreach (var row in removedRows) changes.Add(new { change = "removed", row.p.station, row.p.elevation, curveLength = row.p.end - row.p.start });

double Planned(double s)
{
    for (var i = 1; i < n - 1; i++)
    {
        if (s < start[i] || s > end[i] || end[i] <= start[i]) continue;
        if (plan[i].curve == "other") return double.NaN;
        var x = s - start[i];
        return plan[i].elevation + Grade(i - 1) * (s - plan[i].station) + (Grade(i) - Grade(i - 1)) * x * x / (2 * (end[i] - start[i]));
    }
    var left = 0;
    while (left < n - 2 && plan[left + 1].station <= s) left++;
    return plan[left].elevation + Grade(left) * (s - plan[left].station);
}
var delta = new double[samples.Count];
for (var i = 0; i < samples.Count; i++)
{
    var height = edited.ElevationAt(Math.Min(Math.Max(samples[i], edited.StartingStation), edited.EndingStation));
    var expected = Planned(samples[i]);
    if (!double.IsNaN(expected) && !(Math.Abs(height - expected) <= 1e-5))
        throw new InvalidOperationException($"The edited profile is {Text(height)} high at station {Text(samples[i])} instead of {Text(expected)}; nothing was changed.");
    delta[i] = height - heightsBefore[i];
}
double affectedFrom = double.NaN, affectedTo = double.NaN;
(double station, double value) raise = (double.NaN, 0), lower = (double.NaN, 0);
void Extreme(double station, double value)
{
    if (value > raise.value + exact) raise = (station, value);
    if (value < lower.value - exact) lower = (station, value);
}
for (var i = 2; i < samples.Count; i += 2)
{
    var (d0, dm, d1) = (delta[i - 2], delta[i - 1], delta[i]);
    if (Math.Max(Math.Abs(d0), Math.Max(Math.Abs(dm), Math.Abs(d1))) <= exact) continue;
    if (double.IsNaN(affectedFrom)) affectedFrom = samples[i - 2];
    affectedTo = samples[i];
    var (a, b) = (2 * (d0 + d1 - 2 * dm), 4 * dm - 3 * d0 - d1);
    var t = Math.Abs(a) < 1e-12 ? -1 : -b / (2 * a);
    Extreme(samples[i - 2], d0);
    Extreme(samples[i], d1);
    if (t > 0 && t < 1) Extreme(samples[i - 2] + t * (samples[i] - samples[i - 2]), d0 + b * t + a * t * t);
}

var corridors = usesOf.Select(item =>
{
    var corridor = (Corridor)Transaction.GetObject(item.Key, OpenMode.ForRead);
    return new { name = corridor.Name, handle = corridor.Handle.ToString(), item.Value.uses, isOutOfDate = corridor.IsOutOfDate, rebuildAutomatic = corridor.RebuildAutomatic, missingSubassemblyFiles = item.Value.missing };
}).ToList();
// After the call Civil 3D rebuilds the corridors that are set to rebuild automatically. In a large model it crashed or hung
// there in about one write of four, when .NET collected garbage meanwhile, and in none of 64 with the collection held.
// So none is collected until 512 MB more have been used.
bool HoldGarbageCollection()
{
    if (!CivilDoc.CorridorCollection.Cast<ObjectId>().Any(id => Transaction.GetObject(id, OpenMode.ForRead) is Corridor { IsReferenceObject: false, RebuildAutomatic: true })) return false;
    try
    {
        if (System.Runtime.GCSettings.LatencyMode == System.Runtime.GCLatencyMode.NoGCRegion) GC.EndNoGCRegion();
        return GC.TryStartNoGCRegion(512L * 1024 * 1024);
    }
    catch (System.Exception ex) when (ex is InvalidOperationException or ArgumentException) { return false; }
}
var garbageCollectionHeld = changes.Count > 0 && HoldGarbageCollection();
return new
{
    success = true,
    profile = new { handle = edited.Handle.ToString(), name = edited.Name, alignmentHandle = alignment.Handle.ToString(), alignment = alignment.Name },
    pviCount = new { before = old.Count, after = n },
    range = new { before = new { rangeBefore.start, rangeBefore.end }, after = new { start = edited.StartingStation, end = edited.EndingStation },
        common = to0 > from0 ? new { start = from0, end = to0 } : null },
    changes,
    heightChange = double.IsNaN(affectedFrom) ? null : new
    {
        from = affectedFrom, to = affectedTo,
        largestRaise = raise.value > 0 ? new { raise.station, raise.value } : null,
        largestLowering = lower.value < 0 ? new { lower.station, lower.value } : null
    },
    corridorsToRebuild = corridors,
    corridorReadErrors = readErrors, garbageCollectionHeld,
    pviDataForCheck = simple,
    pviData = layout
};
```

## Usage Notes

- Read the present PVIs first with `profile_design_check` (no `pviData` needed) and give stations as they come from there. A station has to be within `stationTolerance` of a PVI; otherwise the recipe names the nearest ones and changes nothing.
- The edits can be combined in one call: remove, move and raise refer to the present PVIs, `addPvis` and `setCurves` to the edited profile. Use `pviData` when the whole vertical design is replaced: the first and last PVI are moved to the new ends, the others are matched by station. The profile object stays the same, so its handle, style, labels, profile views and the corridors on it stay connected.
- **What a curve keeps.** A curve set by its length keeps the length when a tangent changes, and its radius changes with it; a curve set by K (or radius) keeps K, and its length changes. The recipe leaves that choice of each untouched curve alone and computes the resulting length first. `setCurves` with the other `curveMode` changes the kind, `pviData` gives every curve the kind of `curveMode`, and a remade curve set by radius is kept by the same K. The result lists every curve whose length changed, also next to an edited PVI.
- The whole layout is checked before anything is written: order of the PVIs, alignment range, equal grades under a curve, room between neighbouring curves (they may touch, not overlap). Circular and asymmetric curves and parabolas through a point are left alone; an edit next to one is refused unless `setCurves` replaces it.
- Civil 3D says nothing when a PVI is added inside a curve (it is not added) or moved past a neighbour (the order changes). The recipe takes out the affected curves first, orders the moves, and reads every PVI, curve end and height back; any difference throws and the edit is rolled back. A remade curve can lose a hand-dragged position of its own label.
- `heightChange` gives the station range where the profile height changed and the largest raise and lowering, computed exactly from the two layouts within `range.common`, the stations that both have. `corridorsToRebuild` lists corridors with the profile as baseline or elevation target; they are not rebuilt here.
- A corridor with `rebuildAutomatic` is built by Civil 3D itself after the edit. When Civil 3D cannot find the file of one of its subassemblies (`missingSubassemblyFiles`), that build leaves the subassembly without points, without an error (seen live), so the recipe refuses before the edit; see `rebuild_corridors`. The targets of such a subassembly are not listed, so every such corridor counts as a possible user of the profile.
- `pviDataForCheck: false` means `profile_design_check` cannot take the returned `pviData`: a curve touches its neighbour or is not a symmetric parabola. The heights were still compared with the planned geometry here.
- Read the full `Database.Filename` and `FingerprintGuid` first and follow the write order of the usage guide (`civil3d_skills` with `action: "guide"`, topic `writing`): send the write once with the matching `expectedDrawing` and `saveDrawing: true`. Data references, station equations, surface profiles, offset and superimposed profiles are refused. Design criteria and standards are not checked; the caller supplies the approved values.
