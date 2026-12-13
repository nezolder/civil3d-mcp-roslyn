---
name: material_quantity_report
category: sections
description: Read bounded station-based cut/fill/usable quantities from one explicitly selected existing Civil material list
requires_write: false
aliases: ["meglévő QTO anyaglista mennyiségei szelvényenként", "mintavonalankénti bevágás és töltés", "meglévő földmunka mennyiségek két mintavonal között", "existing material list cut fill quantities by station", "Civil 3D kész mennyiségi eredmény lekérdezése", "earthwork report from an existing sample line group material list", "read quantity by sample line from an existing material list"]
workflow_tags: ["quantity_read"]
tested_civil_version: "2025"
validation_summary: "Earlier live three-section AverageEndArea QTO. Window checks, paging, empty selections and archives tested offline only. Check sources and factors in Civil."
parameters:
  - name: groupHandle
    type: string
    required: true
    description: Hex handle of the sample-line group with existing computed quantities
  - name: materialListGuid
    type: string
    required: true
    description: Exact nonempty GUID selected with material_list_inventory
  - name: startStation
    type: double
    required: true
    accepts_station_key: true
    description: Inclusive first station to report
  - name: endStation
    type: double
    required: true
    accepts_station_key: true
    description: Inclusive last station to report
  - name: limit
    type: int
    required: false
    description: Maximum returned station rows from 1 to 1000 (default 200)
  - name: view
    type: string
    required: false
    description: rows (default), summary, or archive for all selected numeric records with a resultRef
  - name: rowOffset
    type: int
    required: false
    description: Zero-based position among selected numeric rows (default 0, rows view only)
  - name: scanLimit
    type: int
    required: false
    description: Maximum group size and native report length to inspect (default 5000)
---

## Code Template

```csharp
var groupHandle = "SAMPLE_LINE_GROUP_HANDLE";
var materialListGuid = "MATERIAL_LIST_GUID";
var startStation = double.NaN;
var endStation = double.NaN;
var limit = 200;
var view = "rows";
var rowOffset = 0;
var scanLimit = 5000;
var isHandle = new Func<string, bool>(value =>
    !string.IsNullOrWhiteSpace(value)
    && System.Text.RegularExpressions.Regex.IsMatch(value, "^[0-9A-Fa-f]{1,16}$")
    && long.TryParse(value, System.Globalization.NumberStyles.HexNumber,
        System.Globalization.CultureInfo.InvariantCulture, out var parsed) && parsed > 0);
if (!isHandle(groupHandle) || !Guid.TryParse(materialListGuid, out var listGuid) || listGuid == Guid.Empty)
    return new { success = false, error = "Configure an existing groupHandle and nonempty materialListGuid." };
if (!Double.IsFinite(startStation) || !Double.IsFinite(endStation) || endStation < startStation || limit < 1 || limit > 1000)
    return new { success = false, error = "Station range must be finite/ordered and limit must be 1..1000." };
if (scanLimit < 1 || rowOffset < 0 || (view != "rows" && rowOffset != 0)
    || (view != "rows" && view != "summary" && view != "archive"))
    return new { success = false, error = "Use positive scanLimit and rows, summary or archive. Only rows can use a nonnegative rowOffset." };

// Host access starts here.
if (view == "archive" && !ResultFilesEnabled)
    return new { success = false, error = "Result files are disabled. Use rows or summary." };
if (!Database.TryGetObjectId(new Handle(Convert.ToInt64(groupHandle, 16)), out var groupId) || groupId.IsErased
    || !(Transaction.GetObject(groupId, OpenMode.ForRead) is SampleLineGroup group))
    return new { success = false, error = "groupHandle must identify an existing SampleLineGroup." };
var ids = group.GetSampleLineIds();
if (ids.Count > scanLimit)
    return new { success = false, error = "Group size exceeds scanLimit.", sampleLines = ids.Count, scanLimit };
QTOMaterialList selected = null;
foreach (QTOMaterialList list in group.MaterialLists)
    if (list.Guid == listGuid) { selected = list; break; }
if (selected == null) return new { success = false, error = "The selected material-list GUID is not in this group." };
var alignment = Transaction.GetObject(group.ParentAlignmentId, OpenMode.ForRead) as Alignment;
if (alignment == null || alignment.StationEquations.Count != 0)
    return new { success = false, error = "The parent alignment must exist and have no station equations for this report." };

// Match the report to this group's actual sample lines, independently of names and display precision.
var key = new Func<double, string>(s => s.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
var suspect = new Func<Autodesk.Civil.DatabaseServices.Entity, bool>(e => e.IsReferenceObject
    && (!e.IsReferenceValid || !e.IsReferencedSourceExisting || e.IsReferenceStale));
var referenceWarnings = (suspect(group) ? 1 : 0) + (suspect(alignment) ? 1 : 0);
var lines = new Dictionary<ObjectId, double>();
var unreadableLines = 0;
foreach (ObjectId id in ids)
{
    try
    {
        if (id.IsNull || id.IsErased || !(Transaction.GetObject(id, OpenMode.ForRead) is SampleLine line))
        { unreadableLines++; continue; }
        if (suspect(line)) referenceWarnings++;
        var station = line.Station;
        if (!Double.IsFinite(station) || !lines.TryAdd(id, station)) unreadableLines++;
    }
    catch (OperationCanceledException) { throw; }
    catch { unreadableLines++; }
}
var rows = new List<object>();
var total = 0;
var valid = 0;
var invalid = 0;
var seen = new HashSet<ObjectId>();
var mismatched = 0;
var duplicates = 0;
var unlocated = 0;
var reportRows = 0;
var atStart = false;
var atEnd = false;
var priorKey = (string)null;
double? previous = null;
var selectedSum = (cut: 0.0, fill: 0.0, usable: 0.0);
var inside = (cut: 0.0, fill: 0.0, usable: 0.0);
using (var takeoff = group.GetTotalVolumeResultDataForMaterialList(listGuid))
{
    var sections = takeoff.GetResultsAlongSampleLines();
    reportRows = sections.Length;
    if (reportRows > scanLimit)
        return new { success = false, error = "Report size exceeds scanLimit.", reportRows, scanLimit };
    foreach (var section in sections.OrderBy(s => s?.Station))
    {
        if (section == null || !Double.IsFinite(section.Station)) { unlocated++; invalid++; continue; }
        var station = section.Station;
        var id = section.SampleLineId;
        if (!lines.TryGetValue(id, out var actual) || actual != station || !seen.Add(id)) mismatched++;
        if (previous == station) duplicates++;
        var prior = previous;
        previous = station;
        if (station < startStation || station > endStation) continue;
        if (total++ == 0 && prior.HasValue) priorKey = key(prior.Value);
        if (station == startStation) atStart = true;
        if (station == endStation) atEnd = true;
        var volume = section.VolumeResult;
        if (volume == null) { invalid++; continue; }
        var cut = volume.IncrementalCutVolume;
        var fill = volume.IncrementalFillVolume;
        var usable = volume.IncrementalUsableVolume;
        var cumulativeCut = volume.CumulativeCutVolume;
        var cumulativeFill = volume.CumulativeFillVolume;
        var cumulativeUsable = volume.CumulativeUsableVolume;
        if (!Double.IsFinite(cut) || !Double.IsFinite(fill) || !Double.IsFinite(usable)
            || !Double.IsFinite(cumulativeCut) || !Double.IsFinite(cumulativeFill) || !Double.IsFinite(cumulativeUsable))
        { invalid++; continue; }
        selectedSum.cut += cut;
        selectedSum.fill += fill;
        selectedSum.usable += usable;
        if (station > startStation)
        {
            inside.cut += cut;
            inside.fill += fill;
            inside.usable += usable;
        }
        var index = valid++;
        if (view == "archive" || (view == "rows" && index >= rowOffset && index - rowOffset < limit))
            rows.Add(new {
                station, stationKey = key(station), previousStationKey = prior.HasValue ? key(prior.Value) : null,
                sampleLineName = section.SampleLineName, sampleLineHandle = id.IsNull ? null : id.Handle.ToString(),
                cumulativeCut, cumulativeFill, cumulativeUsable, incrementalCut = cut, incrementalFill = fill,
                incrementalUsable = usable
            });
    }
}
if (!Double.IsFinite(selectedSum.cut) || !Double.IsFinite(selectedSum.fill) || !Double.IsFinite(selectedSum.usable)
    || !Double.IsFinite(inside.cut) || !Double.IsFinite(inside.fill) || !Double.IsFinite(inside.usable))
    throw new InvalidOperationException("Quantity totals exceeded the numeric range.");
var missing = lines.Count - seen.Count;
var matched = missing == 0 && unreadableLines == 0 && mismatched == 0 && duplicates == 0 && unlocated == 0;
var complete = matched && referenceWarnings == 0 && invalid == 0 && valid > 0;
var canSum = complete && atStart && atEnd && endStation > startStation;
Dictionary<string, object> snapshot = null;
if (view == "archive" && rows.Count > 0)
{
    snapshot = SaveTable("material-quantities", rows, compact: true);
    rows.Clear();
}
return new {
    success = true, groupHandle = group.Handle.ToString(), groupName = group.Name,
    alignmentName = alignment.Name, alignmentHandle = alignment.Handle.ToString(),
    materialListName = selected.Name, materialListGuid = selected.Guid.ToString(),
    calculationMethod = group.MaterialLists.VolumeCalculationMethodType.ToString(),
    drawingLengthUnits = CivilDoc.Settings.DrawingSettings.UnitZoneSettings.DrawingUnits.ToString(),
    volumeUnits = "cubic drawing units", startStation, endStation,
    coverage = complete ? "complete" : valid > 0 ? "partial" : matched && invalid == 0 ? "empty" : "unknown",
    sourceChecks = new { sampleLines = ids.Count, reportRows, missing, unreadableLines, mismatched,
        duplicateStations = duplicates, unlocated, referenceWarnings },
    total, valid, invalid, totalsComplete = complete, firstIncludedIntervalStartKey = priorKey,
    incrementalTotalsForSelectedEndingStations = valid == 0 ? null : new { selectedSum.cut, selectedSum.fill, selectedSum.usable },
    window = new { startKey = key(startStation), endKey = key(endStation), atStart, atEnd,
        intervals = canSum ? valid - 1 : (int?)null,
        totals = canSum ? new { inside.cut, inside.fill, inside.usable } : null },
    view, rowOffset, limit, returned = rows.Count, truncated = view == "rows" && rows.Count < valid,
    nextRowOffset = view == "rows" && rowOffset < valid - limit ? rowOffset + limit : (int?)null,
    archive = snapshot, rows
};
```

## Usage Notes

- Select a group via `section_inventory`, then a GUID via `material_list_inventory`. Check drawing identity, units, material mapping, factors, source freshness and DBMOD. This reads existing native results. It does not recompute the report or inspect every material source. Station equations are outside this recipe's scope.
- For a **bounded quantity**, use `window.totals`. This sums native increments ending **after** the exact start through the exact end, both confirmed sample lines. Null means the window is unavailable. No clipping, rounding, nearest-station snapping or interpolation. Use the raw `stationKey` values on both boundaries.
- `incrementalTotalsForSelectedEndingStations` also includes the first selected row. Its interval can start before the request at `firstIncludedIntervalStartKey`. Civil's cumulative quantities still refer to the original report. Usable volumes are native fields. Do not derive them from cut or fill.
- `totalsComplete` checks the selected numeric rows and whole report's one-to-one sample-line correspondence and reference flags. A missing row, duplicate station, unreadable line, stale reference or invalid selected value withholds the window. An incomplete ending-station sum is diagnostic only. An empty selection has null totals. A measured zero is numeric.
- `view: "summary"` omits detail. For rows, follow `nextRowOffset` on an unchanged drawing. Check the outer truncation report too. `view: "archive"` saves all selected numeric records in one scan, before the inline limit. Check `archive.complete` and `archive.rows` against `valid` before using `archive.resultRef` with `civil3d_skills` action `result`. Empty selections produce no file.
- Independently written from the 2025 public API, informed by the Apache-2.0 [Civil3DFactory QTO workflow](https://github.com/7pka111223-jpg/C3D/blob/6b821fe627728c45547f37fc9eb2503c6b5bb255/engine/Ops.Chain.cs#L886). No upstream implementation, file writer or framework is copied.
- An earlier Civil 3D 2025 live test (2026-10-01) of the original report found 2000 cubic drawing units of fill over three AverageEndArea sections with and without a two-row cap and unchanged DBMOD. Repeat with this revision before relying on native IDs, exact station matches, reference flags and window results.
