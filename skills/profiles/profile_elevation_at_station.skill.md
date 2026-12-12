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

Alignment alignment = null;
foreach (ObjectId alignmentId in CivilDoc.GetAlignmentIds())
{
    var candidate = Transaction.GetObject(alignmentId, OpenMode.ForRead) as Alignment;
    if (candidate != null && candidate.Name.Equals(alignmentName, StringComparison.OrdinalIgnoreCase))
    {
        alignment = candidate;
        break;
    }
}
if (alignment == null) return new { error = "Alignment not found", alignmentName };

Profile profile = null;
foreach (ObjectId profileId in alignment.GetProfileIds())
{
    var candidate = Transaction.GetObject(profileId, OpenMode.ForRead) as Profile;
    if (candidate != null && candidate.Name.Equals(profileName, StringComparison.OrdinalIgnoreCase))
    {
        profile = candidate;
        break;
    }
}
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
    alignmentName,
    profileName,
    profileType = profile.ProfileType.ToString(),
    station, stationKey = station.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
    elevation = profile.ElevationAt(station),
    startStation = profile.StartingStation,
    endStation = profile.EndingStation
};
```

## Usage Notes
- For a station list, regular interval or TIN comparison, use `road_samples` with the profile and alignment handles
- The station must use the alignment's stationing convention
- This reads an existing profile and does not create profile views or geometry
