---
name: earthwork_report
category: workflows
description: Summarize an existing ground surface, alignments, and existing profiles in a read-only report
requires_write: false
aliases: ["meglévő terepfelület nyomvonal és profil leltára", "existing ground surface alignment and profile inventory", "földmunka modell adatainak read-only összefoglalója"]
workflow_tags: ["source_state"]
tested_civil_version: "2025"
validation_summary: "Offline: 2025 API compilation. Recipe-specific live coverage is not recorded here; verify the required case before use."
parameters:
  - name: surfaceName
    type: string
    required: true
    description: The existing ground surface name
---

## Code Template

```csharp
var surfaceName = "";
if (string.IsNullOrWhiteSpace(surfaceName)) return new { error = "surfaceName is required" };

// Find the EG surface
var surfaceMatches = new List<TinSurface>();
foreach (ObjectId id in CivilDoc.GetSurfaceIds())
{
    var candidate = Transaction.GetObject(id, OpenMode.ForRead) as TinSurface;
    if (candidate != null && string.Equals(candidate.Name, surfaceName, StringComparison.OrdinalIgnoreCase))
        surfaceMatches.Add(candidate);
}
if (surfaceMatches.Count > 1 && surfaceMatches.Any(item => item.Name == surfaceName))
    surfaceMatches.RemoveAll(item => item.Name != surfaceName);
if (surfaceMatches.Count > 1)
    return new { success = false, error = "Ambiguous surface name. Check the exact spelling and handles.",
        matches = surfaceMatches.Count, candidates = surfaceMatches.Take(10).Select(item => new { name = item.Name, handle = item.Handle.ToString() }).ToArray() };
var egSurface = surfaceMatches.SingleOrDefault();
if (egSurface == null) return new { error = "Surface not found" };

// Iterate all alignments and gather data
var report = new List<object>();

foreach (ObjectId alignId in CivilDoc.GetAlignmentIds())
{
    var alignment = Transaction.GetObject(alignId, OpenMode.ForRead) as Alignment;
    if (alignment == null) continue;

    // Get profiles for this alignment
    var profiles = new List<object>();
    foreach (ObjectId profId in alignment.GetProfileIds())
    {
        var profile = Transaction.GetObject(profId, OpenMode.ForRead) as Profile;
        if (profile == null) continue;
        profiles.Add(new {
            name = profile.Name, handle = profile.Handle.ToString(),
            type = profile.ProfileType.ToString(),
            startStation = profile.StartingStation,
            endStation = profile.EndingStation
        });
    }

    report.Add(new {
        alignmentName = alignment.Name, alignmentHandle = alignment.Handle.ToString(),
        length = alignment.Length,
        startStation = alignment.StartingStation,
        endStation = alignment.EndingStation,
        profileCount = profiles.Count,
        profiles
    });
}

object surfaceStats;
try
{
    var general = egSurface.GetGeneralProperties();
    surfaceStats = new { minElevation = general.MinimumElevation, maxElevation = general.MaximumElevation, pointCount = general.NumberOfPoints };
}
catch (InvalidOperationException error)
{
    // Civil 3D has no statistics for a surface without points or triangles.
    surfaceStats = new { statistics = error.Message };
}

return new {
    surfaceName = egSurface.Name, surfaceHandle = egSurface.Handle.ToString(),
    surfaceStats,
    alignmentCount = report.Count,
    alignments = report
};
```

## Usage Notes
- Copy the object name from this drawing. Exact spelling takes priority. A case-insensitive match is accepted only when unique.
- This is an inventory report; it does not create profiles or compute cut/fill volumes
- The report lists every alignment of the drawing; adapt the returned fields in adapted code when a narrower report is needed
- Combine with station_offset skill for detailed station-by-station analysis
