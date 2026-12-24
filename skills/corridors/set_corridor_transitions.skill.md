---
name: set_corridor_transitions
category: corridors
description: Add, replace or remove one corridor transition set - a subassembly parameter such as a width, slope or kerb height that changes along the stations of one region - leaving every other set as it was
requires_write: true
aliases: ["nyomterv-átmenet beállítása", "szélességátmenet megadása", "szegélymagasság átmenet szelvények között", "set corridor transitions", "transition a subassembly parameter along stations", "lane width taper", "kerb height transition"]
workflow_tags: ["modeling"]
tested_civil_version: "2025"
validation_summary: "Live 2025.2.6: sets added, replaced, removed, every curve kind, both sides, overlaps, refusals, preview, undo; widths measured on the built sections in drawing and file. On a designed model only the edited set and its stations changed. Offset baselines unverified."
verify_after: "Read `corridor_transition_audit` for the sets and `corridor_points_by_code` for the built widths or heights in the range."
parameters:
  - name: corridorHandle
    type: string
    required: true
    description: Hex handle of one corridor of this drawing
  - name: regionGuid
    type: string
    required: true
    description: GUID of the region, from corridor_region_inventory
  - name: setName
    type: string
    required: true
    description: Name of the transition set to add, replace or remove
  - name: mode
    type: string
    required: false
    description: add a new set, replace the set with this name, or remove it (default "add")
  - name: subassembly
    type: string
    required: false
    description: Exact name or hex handle of a subassembly of the region's assembly; needed unless mode is remove (default "")
  - name: side
    type: string
    required: false
    description: left or right, when the assembly has the same subassembly name on both sides (default "")
  - name: parameter
    type: string
    required: false
    description: Key of a number parameter of that subassembly, from assembly_inventory, for example Width; a set holds one parameter (default "")
  - name: transitions
    type: array
    required: false
    description: Rows of startStation, endStation (raw, inside the region), startValue and endValue (as the parameter stores them, slopes as a ratio)
  - name: interpolation
    type: string
    required: false
    description: Linear, BayTaper, CubicIn, CubicOut, ParabolicIn, ParabolicOut or ReverseParabolic, for every row (default "Linear")
  - name: comment
    type: string
    required: false
    description: Comment stored with the set; a replaced set keeps its own when this is empty (default "")
  - name: checkOnly
    type: bool
    required: false
    description: Only report what would change, without building the corridor (default false)
  - name: allowMissingSubassemblyFiles
    type: bool
    required: false
    description: Go on although Civil 3D cannot find the file of a subassembly (default false); such a subassembly loses its points, links and shapes in this call
---

## Code Template

```csharp
var corridorHandle = "CORRIDOR_HANDLE";
var regionGuid = "REGION_GUID";
var setName = "SET_NAME";
var mode = "add";
var subassembly = "";
var side = "";
var parameter = "";
var transitions = new (double startStation, double endStation, double startValue, double endValue)[] { };
var interpolation = "Linear";
var comment = "";
var checkOnly = false;
var allowMissingSubassemblyFiles = false;

var names = StringComparer.OrdinalIgnoreCase;
var invariant = System.Globalization.CultureInfo.InvariantCulture;
mode = (mode ?? "").Trim().ToLowerInvariant();
setName = (setName ?? "").Trim();
subassembly = (subassembly ?? "").Trim();
side = (side ?? "").Trim().ToLowerInvariant();
parameter = (parameter ?? "").Trim();
transitions ??= new (double startStation, double endStation, double startValue, double endValue)[] { };
if (mode != "add" && mode != "replace" && mode != "remove") return RejectWrite("mode must be add, replace or remove.");
if (setName.Length == 0) return RejectWrite("setName is required.");
if (side.Length > 0 && side != "left" && side != "right") return RejectWrite("side must be left or right.");
if (!Guid.TryParse((regionGuid ?? "").Trim(), out var wantedRegion) || wantedRegion == Guid.Empty) return RejectWrite("regionGuid must be a non-empty GUID.");
if (!Enum.GetNames(typeof(CorridorTransitionType)).Any(name => names.Equals(name, (interpolation ?? "").Trim())))
    return RejectWrite("interpolation is not one of Civil 3D's transition types.", new { types = Enum.GetNames(typeof(CorridorTransitionType)) });
var type = (CorridorTransitionType)Enum.Parse(typeof(CorridorTransitionType), interpolation.Trim(), true);
if (mode != "remove")
{
    if (subassembly.Length == 0 || parameter.Length == 0 || transitions.Length == 0) return RejectWrite("Give subassembly, parameter and at least one row of transitions.");
    if (transitions.Length > 500) return RejectWrite("Give at most 500 transitions.");
    foreach (var t in transitions)
    {
        if (!double.IsFinite(t.startStation) || !double.IsFinite(t.endStation) || !double.IsFinite(t.startValue) || !double.IsFinite(t.endValue))
            return RejectWrite("Stations and values must be finite numbers.");
        // Civil 3D takes a transition without length, and then ignores it.
        if (t.endStation - t.startStation < 1e-6) return RejectWrite("Each transition must end after it starts.", new { t.startStation, t.endStation });
    }
    var ordered = transitions.OrderBy(t => t.startStation).ToList();
    for (var i = 1; i < ordered.Count; i++)
        if (ordered[i].startStation < ordered[i - 1].endStation - 1e-6)
            return RejectWrite("Two of the given transitions overlap.", new { first = ordered[i - 1].endStation, second = ordered[i].startStation });
}

// Host access starts here.
if (!long.TryParse((corridorHandle ?? "").Trim(), System.Globalization.NumberStyles.HexNumber, invariant, out var number)
    || number <= 0 || !Database.TryGetObjectId(new Handle(number), out var corridorId) || corridorId.IsErased
    || !(Transaction.GetObject(corridorId, OpenMode.ForRead) is Corridor corridor))
    return RejectWrite("corridorHandle does not resolve to a corridor in this drawing.");
if (corridor.IsReferenceObject) return RejectWrite("The corridor is a data reference; change it in its source drawing.");
(Baseline baseline, BaselineRegion region)? Find(Corridor from)
{
    foreach (Baseline b in from.Baselines)
        foreach (BaselineRegion r in b.BaselineRegions) if (r.RegionGUID == wantedRegion) return (b, r);
    return null;
}
if (!(Find(corridor) is (Baseline baseline, BaselineRegion region))) return RejectWrite("The corridor has no region with this GUID.");

// Setting transitions builds the corridor at once, and Civil 3D builds a subassembly without any point when it cannot find its file.
List<string> MissingFiles(Corridor c)
{
    var files = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var assemblyId in c.Baselines.Cast<Baseline>().SelectMany(b => b.BaselineRegions.Cast<BaselineRegion>()).Select(r => r.AssemblyId).Where(id => !id.IsNull).Distinct().ToList())
    {
        var made = (Autodesk.Civil.DatabaseServices.Assembly)Transaction.GetObject(assemblyId, OpenMode.ForRead);
        var groups = made.Groups.Cast<AssemblyGroup>().Concat(made.OffsetAssemblies.Cast<OffsetAssembly>().SelectMany(offset => offset.Groups.Cast<AssemblyGroup>()));
        foreach (var id in groups.SelectMany(group => group.GetSubassemblyIds().Cast<ObjectId>()))
            if (Transaction.GetObject(id, OpenMode.ForRead) is Autodesk.Civil.DatabaseServices.Subassembly part && part.Status == SubassemblyStatus.FileNotFound)
                files.Add(part.GeometryGenerator?.ProjectOrAssemblyName ?? part.Name);
    }
    return files.ToList();
}
var missingSubassemblyFiles = MissingFiles(corridor);
if (missingSubassemblyFiles.Count > 0 && !checkOnly && !allowMissingSubassemblyFiles)
    return RejectWrite("Civil 3D cannot find the files of subassemblies in this corridor and would build them without any point. Make the files reachable (network drive, VPN, country kit) and open the drawing again.", new { missingSubassemblyFiles });

// A set as plain values, for the comparison and the answer.
object Value(object value) => value is double d ? Math.Round(d, 9) : value;
List<(string text, object shown, string part, string key, string side, double from, double to)> Rows(CorridorTransitionSet set)
{
    var rows = new List<(string text, object shown, string part, string key, string side, double from, double to)>();
    for (var i = 0; i < set.TransitionCount; i++)
    {
        var t = set.GetTransitionAt(i);
        var (key, at) = (t.ParameterName, t.HasSide ? t.Side.ToString() : null);
        var (from, to) = (t.HasStartStation ? t.StartStation : double.NaN, t.HasEndStation ? t.EndStation : double.NaN);
        var (first, last) = (Value(t.StartValue), Value(t.EndValue));
        rows.Add((string.Format(invariant, "{0}|{1}|{2:F6}|{3:F6}|{4}|{5}|{6}", key, at, from, to, first, last, t.TransitionType),
            new { startStation = from, endStation = to, startValue = first, endValue = last, interpolation = t.TransitionType.ToString() }, set.SubassemblyName, key, at, from, to));
    }
    return rows;
}
string Text(CorridorTransitionSet set) => string.Join("\n", new[] { set.Name, set.SubassemblyName, set.NameType.ToString(), set.StationLocked.ToString(), set.Comment ?? "" }.Concat(Rows(set).Select(r => r.text)));
object Shown(CorridorTransitionSet set)
{
    if (set == null) return null;
    var rows = Rows(set);
    return new { name = set.Name, subassembly = set.SubassemblyName, side = rows.Select(r => r.side).FirstOrDefault(), parameter = rows.Select(r => r.key).FirstOrDefault(), transitions = rows.Take(100).Select(r => r.shown).ToList(), transitionCount = rows.Count };
}

var present = baseline.getTransitions().ToList();
var sameName = present.Where(set => names.Equals(set.Name, setName)).ToList();
if (mode == "add" && sameName.Count > 0) return RejectWrite("The baseline already has a transition set with this name. Use mode replace, or another name.", new { set = Shown(sameName[0]) });
if (mode != "add" && sameName.Count != 1)
    return RejectWrite(sameName.Count == 0 ? "The baseline has no transition set with this name." : "Several transition sets of the baseline have this name; rename them in the corridor's properties first.",
        new { sets = present.Select(set => set.Name).Take(100).ToList() });
var place = mode == "add" ? present.Count : present.FindIndex(set => names.Equals(set.Name, setName));
// Seen live: Civil 3D takes an empty list without a word and leaves the sets as they are.
if (mode == "remove" && present.Count == 1)
    return RejectWrite("This is the only transition set of the baseline, and Civil 3D's programming interface cannot remove the last one. Delete it in the corridor's properties (Parameters tab, Set all Transitions), or replace it.", new { set = Shown(present[0]) });

ObjectId partId = ObjectId.Null;
string partName = null, partSide = null;
if (mode != "remove")
{
    if (region.AssemblyId.IsNull) return RejectWrite("The region has no assembly.");
    var assembly = (Autodesk.Civil.DatabaseServices.Assembly)Transaction.GetObject(region.AssemblyId, OpenMode.ForRead);
    var parts = assembly.Groups.Cast<AssemblyGroup>().Concat(assembly.OffsetAssemblies.Cast<OffsetAssembly>().SelectMany(offset => offset.Groups.Cast<AssemblyGroup>()))
        .SelectMany(group => group.GetSubassemblyIds().Cast<ObjectId>())
        .Select(id => (Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(id, OpenMode.ForRead))
        .Select(part => (id: part.ObjectId, name: part.Name, handle: part.Handle.ToString(), side: part.HasSide ? part.Side.ToString() : null)).ToList();
    var fitting = parts.Where(part => names.Equals(part.name, subassembly)).ToList();
    if (fitting.Count == 0) fitting = parts.Where(part => names.Equals(part.handle, subassembly)).ToList();
    if (side.Length > 0) fitting = fitting.Where(part => names.Equals(part.side, side)).ToList();
    if (fitting.Count != 1)
        return RejectWrite(fitting.Count == 0 ? "The region's assembly has no such subassembly." : "Several subassemblies fit; give side, or the handle as subassembly.",
            new { subassemblies = parts.Take(60).Select(part => new { part.name, part.handle, part.side }).ToList() });
    (partId, partName, partSide) = (fitting[0].id, fitting[0].name, fitting[0].side);
    // A set is stored with the name and the side, so two parts that share both cannot be told apart.
    if (parts.Count(part => names.Equals(part.name, partName) && part.side == partSide) > 1)
        return RejectWrite("Two subassemblies of the assembly have this name on the same side, and a transition set knows only name and side. Rename one of them first.", new { subassembly = partName, side = partSide });
    var keys = ((Autodesk.Civil.DatabaseServices.Subassembly)Transaction.GetObject(partId, OpenMode.ForRead)).ParamsDouble.Select(p => p.Key).ToList();
    var key = keys.FirstOrDefault(k => k == parameter) ?? keys.FirstOrDefault(k => names.Equals(k, parameter));
    if (key == null) return RejectWrite("The subassembly has no number parameter with this key.", new { subassembly = partName, keys });
    parameter = key;
    foreach (var t in transitions)
        if (t.startStation < region.StartStation - 1e-6 || t.endStation > region.EndStation + 1e-6)
            return RejectWrite("A transition reaches out of the region.", new { t.startStation, t.endStation, regionStart = region.StartStation, regionEnd = region.EndStation });
}
CorridorTransitionSet Made(BaselineRegion at)
{
    var set = new CorridorTransitionSet(setName, at, partId, CorridorTransitionNameType.SubassemblyName);
    if (mode == "replace")
    {
        set.StationLocked = present[place].StationLocked;
        if (!string.IsNullOrEmpty(present[place].Comment)) set.Comment = present[place].Comment;
    }
    if (!string.IsNullOrWhiteSpace(comment)) set.Comment = comment.Trim();
    foreach (var row in transitions.OrderBy(t => t.startStation))
    {
        var t = set.AddTransition(parameter);
        t.TransitionType = type;
        t.StartStation = Math.Max(row.startStation, at.StartStation);
        t.EndStation = Math.Min(row.endStation, at.EndStation);
        t.StartValue = row.startValue;
        t.EndValue = row.endValue;
    }
    return set;
}

// The set exists on its own until it is handed to the baseline, so Civil 3D's own checks run before anything changes.
CorridorTransitionSet planned = null;
if (mode != "remove")
{
    try { planned = Made(region); }
    catch (System.Exception ex) when (ex is not OperationCanceledException) { return RejectWrite("Civil 3D does not accept this transition set.", new { reason = ex.Message, subassembly = partName, parameter }); }
}
var before = present.Select(Text).ToList();
var expected = new List<string>(before);
if (mode == "add") expected.Add(Text(planned));
else if (mode == "replace") expected[place] = Text(planned);
else expected.RemoveAt(place);
var old = mode == "add" ? null : Shown(present[place]);
var unchanged = mode == "replace" && expected[place] == before[place];

// Where sets overlap, the later one in Civil 3D's list decides.
var overlaps = new List<object>();
if (planned != null)
{
    var own = Rows(planned);
    for (var i = 0; i < present.Count; i++)
    {
        if (mode == "replace" && i == place) continue;
        foreach (var other in Rows(present[i]))
            foreach (var mine in own)
                if (names.Equals(other.part, partName) && names.Equals(other.key, mine.key) && other.side == mine.side && Math.Min(other.to, mine.to) - Math.Max(other.from, mine.from) > 1e-6)
                    overlaps.Add(new { otherSet = present[i].Name, from = Math.Max(other.from, mine.from), to = Math.Min(other.to, mine.to), decides = i < place ? "this set" : "the other set" });
    }
}

var rebuiltAsWell = false;
if (!checkOnly && !unchanged)
{
    var writable = (Corridor)Transaction.GetObject(corridorId, OpenMode.ForWrite);
    foreach (Baseline line in writable.Baselines)
        foreach (BaselineRegion part in line.BaselineRegions)
        {
            if (part.RegionGUID != wantedRegion) continue;
            var sets = line.getTransitions().ToList();
            if (mode == "add") sets.Add(Made(part));
            else if (mode == "replace") sets[place] = Made(part);
            else sets.RemoveAt(place);
            line.SetTransitions(sets);
        }
    // Seen live: the sections and surfaces are built now, but a corridor that was marked out of date stays marked. A rebuild takes the mark off.
    if (writable.IsOutOfDate)
    {
        writable.Rebuild();
        rebuiltAsWell = true;
    }
    var kept = Find(writable).Value.baseline.getTransitions().Select(Text).ToList();
    if (!kept.SequenceEqual(expected)) throw new InvalidOperationException("Civil 3D does not keep the transition sets as given; nothing was changed.");
}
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
var garbageCollectionHeld = !checkOnly && !unchanged && HoldGarbageCollection();
var result = (Corridor)Transaction.GetObject(corridorId, OpenMode.ForRead);
return new
{
    success = true, checkOnly, mode, changed = !checkOnly && !unchanged, corridor = result.Name, corridorHandle = result.Handle.ToString(),
    baseline = baseline.Name, region = region.Name, regionStart = region.StartStation, regionEnd = region.EndStation,
    before = old, after = Shown(planned), position = mode == "remove" ? (int?)null : place, setsBefore = before.Count, setsAfter = expected.Count,
    overlapCount = overlaps.Count, overlaps = overlaps.Take(50).ToList(), builtInThisCall = !checkOnly && !unchanged, rebuiltAsWell, corridorOutOfDate = result.IsOutOfDate, garbageCollectionHeld, missingSubassemblyFiles
};
```

## Usage Notes

- Read `corridor_region_inventory` for the region GUID and `assembly_inventory` for the subassembly names and parameter keys first, and `corridor_transition_audit` for the sets that are there. Run once with `checkOnly: true`; it lists the change and the overlaps without building anything.
- Civil 3D builds the whole corridor and its surfaces as soon as the sets are written, also when the corridor is not rebuilt automatically, so no rebuild has to follow. A corridor that is marked out of date is rebuilt once more, because only that takes the mark off (`rebuiltAsWell`). Give a large corridor a `timeoutSeconds` for that; the same holds for `preview`.
- A set holds one parameter. For a second parameter, or the other side, add a further set. Outside its stations the parameter keeps the value of the subassembly.
- Where two sets change the same parameter at the same station, the later one in the list decides. A new set is added at the end; a replaced one keeps its place. `overlaps` names the stretches and which set decides there.
- At a station where one transition ends and the next begins with another value, the later one decides. For a jump, end the first one a little before.
- Stations are raw and must lie in the region. When a region gets a new start or end later, check its sets again.
- Read the full `Database.Filename` and `FingerprintGuid` first and follow the write order of the usage guide (`civil3d_skills` with `action: "guide"`, topic `writing`): send the write once with the matching `expectedDrawing` and `saveDrawing: true`.
- `garbageCollectionHeld` is true when other corridors rebuild automatically after the call; see `rebuild_corridors` for the reason.
- A corridor with a subassembly whose file Civil 3D cannot find (`missingSubassemblyFiles`) is refused, see `rebuild_corridors`. `checkOnly` still answers.
