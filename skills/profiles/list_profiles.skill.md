---
name: list_profiles
category: profiles
description: List existing profiles with alignment, station range, elevation range, and reference state
requires_write: false
aliases: ["hossz-szelvények listázása nyomvonallal és szelvénytartománnyal", "list profiles with alignment station and elevation ranges", "profilleltár"]
workflow_tags: ["source_state"]
tested_civil_version: "2025"
validation_summary: "Offline: 2025 API compilation. Live: empty inventory fixture only; data-bearing cases remain unverified."
parameters:
  - name: alignmentName
    type: string
    required: false
    description: Optional exact alignment name filter
  - name: limit
    type: int
    required: false
    description: Maximum profiles to return (default 100)
---

## Code Template

```csharp
var alignmentName = "";
var limit = 100;
if (limit < 1) return new { error = "limit must be at least 1" };

var profiles = new List<object>();
var total = 0;

foreach (ObjectId alignmentId in CivilDoc.GetAlignmentIds())
{
    var alignment = Transaction.GetObject(alignmentId, OpenMode.ForRead) as Alignment;
    if (alignment == null) continue;
    if (!string.IsNullOrWhiteSpace(alignmentName)
        && !alignment.Name.Equals(alignmentName, StringComparison.OrdinalIgnoreCase))
        continue;

    var profileIds = alignment.GetProfileIds();
    total += profileIds.Count;

    foreach (ObjectId profileId in profileIds)
    {
        if (profiles.Count >= limit) continue;
        var profile = Transaction.GetObject(profileId, OpenMode.ForRead) as Profile;
        if (profile == null) continue;

        profiles.Add(new {
            alignmentName = alignment.Name,
            alignmentHandle = alignment.Handle.ToString(),
            name = profile.Name,
            handle = profile.Handle.ToString(),
            type = profile.ProfileType.ToString(),
            startStation = profile.StartingStation,
            endStation = profile.EndingStation,
            startKey = profile.StartingStation.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            endKey = profile.EndingStation.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            minElevation = profile.ElevationMin,
            maxElevation = profile.ElevationMax,
            style = profile.StyleName,
            entityCount = profile.Entities.Count,
            pviCount = profile.PVIs.Count,
            isReference = profile.IsReferenceObject,
            isReferenceStale = profile.IsReferenceStale
        });
    }
}

return new {
    total,
    returned = profiles.Count,
    truncated = total > profiles.Count,
    limit,
    alignmentNameFilter = string.IsNullOrWhiteSpace(alignmentName) ? null : alignmentName,
    profiles
};
```

## Usage Notes
- Leave `alignmentName` empty to inspect every alignment
- Run through `civil3d_query`; this skill opens profiles only for reading
- Result size is bounded by `limit`
