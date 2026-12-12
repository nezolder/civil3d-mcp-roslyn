---
name: profile_elevation_at_station
category: profiles
description: Read the elevation of an existing profile at one station
requires_write: false
aliases: ["hossz-szelvény magassága adott szelvénynél", "profile elevation query at one station", "profil magasság lekérdezése szelvényszám alapján", "pályaszint a szelvényben", "profile level by chainage", "existing ground or design profile elevation at station"]
workflow_tags: ["geometry_query"]
tested_civil_version: "2025"
validation_summary: "Offline: 2025 API compilation. Live: empty inventory fixture only; data-bearing cases remain unverified."
parameters:
  - name: alignmentName
    type: string
    required: true
    description: Exact alignment name
  - name: profileName
    type: string
    required: true
    description: Exact profile name on the alignment
  - name: station
    type: double
    required: true
    accepts_station_key: true
    description: Station to evaluate in drawing units
---

## Code Template

```csharp
var alignmentName = "ALIGNMENT_NAME";
var profileName = "PROFILE_NAME";
var station = 100.0;

var alignmentMatches = new List<Alignment>();
foreach (ObjectId id in CivilDoc.GetAlignmentIds())
{
    var candidate = Transaction.GetObject(id, OpenMode.ForRead) as Alignment;
    if (candidate != null && string.Equals(candidate.Name, alignmentName, StringComparison.OrdinalIgnoreCase))
        alignmentMatches.Add(candidate);
}
if (alignmentMatches.Count > 1 && alignmentMatches.Any(item => item.Name == alignmentName))
    alignmentMatches.RemoveAll(item => item.Name != alignmentName);
if (alignmentMatches.Count > 1)
    return new { success = false, error = "Ambiguous alignment name. Check the exact spelling and handles.",
        matches = alignmentMatches.Count, candidates = alignmentMatches.Take(10).Select(item => new { name = item.Name, handle = item.Handle.ToString() }).ToArray() };
var alignment = alignmentMatches.SingleOrDefault();
if (alignment == null) return new { error = "Alignment not found", alignmentName };

var profileMatches = new List<Profile>();
foreach (ObjectId id in alignment.GetProfileIds())
{
    var candidate = Transaction.GetObject(id, OpenMode.ForRead) as Profile;
    if (candidate != null && string.Equals(candidate.Name, profileName, StringComparison.OrdinalIgnoreCase))
        profileMatches.Add(candidate);
}
if (profileMatches.Count > 1 && profileMatches.Any(item => item.Name == profileName))
    profileMatches.RemoveAll(item => item.Name != profileName);
if (profileMatches.Count > 1)
    return new { success = false, error = "Ambiguous profile name. Check the exact spelling and handles.",
        matches = profileMatches.Count, candidates = profileMatches.Take(10).Select(item => new { name = item.Name, handle = item.Handle.ToString() }).ToArray() };
var profile = profileMatches.SingleOrDefault();
if (profile == null) return new { error = "Profile not found", alignmentName, profileName };

if (station < profile.StartingStation || station > profile.EndingStation)
{
    return new {
        error = "Station is outside the profile range",
        alignmentName,
        profileName,
        station,
        startStation = profile.StartingStation,
        endStation = profile.EndingStation
    };
}

return new {
    alignmentName = alignment.Name, alignmentHandle = alignment.Handle.ToString(),
    profileName = profile.Name, profileHandle = profile.Handle.ToString(),
    profileType = profile.ProfileType.ToString(),
    station, stationKey = station.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
    elevation = profile.ElevationAt(station),
    startStation = profile.StartingStation,
    endStation = profile.EndingStation
};
```

## Usage Notes
- Copy the object name from this drawing. Exact spelling takes priority. A case-insensitive match is accepted only when unique.
- For a station list, regular interval or TIN comparison, use `road_samples` with the profile and alignment handles
- The station must use the alignment's stationing convention
- This reads an existing profile and does not create profile views or geometry
