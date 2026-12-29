---
name: drawing_info
category: drawing
description: Get comprehensive information about the active Civil 3D drawing, or about a saved DWG read with drawingFile
requires_write: false
aliases: ["aktív rajz adatai és koordináta-beállításai", "active drawing metadata and coordinate information", "rajzadatok összefoglalója"]
workflow_tags: ["source_state"]
tested_civil_version: "2025"
validation_summary: "Offline: 2025 API compilation. Live: empty inventory fixture; with drawingFile on a saved backup of the smoke drawing (f79c6b6) it said so and counted its alignment. Other data-bearing cases remain unverified."
parameters: []
---

## Code Template

```csharp
// With drawingFile the call reads a saved file: Database and CivilDoc are that
// file's, there is no Document, and the active drawing's name, read-only state
// and DBMOD do not apply. Detected through Document, so the recipe still
// compiles on older plugins that have no global for the file.
bool fromFile;
try { fromFile = Document == null; }
catch (InvalidOperationException) { fromFile = true; }
var settings = CivilDoc.Settings.DrawingSettings;
int? dbmod = fromFile ? (int?)null : Convert.ToInt32(
    Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("DBMOD")
);
var isNamed = fromFile || Convert.ToInt16(
    Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("DWGTITLED")
) != 0;

// Count objects
var surfaceCount = CivilDoc.GetSurfaceIds().Count;
var alignmentCount = CivilDoc.GetAlignmentIds().Count;
var corridorCount = CivilDoc.CorridorCollection.Count;
var siteCount = CivilDoc.GetSiteIds().Count;
var pipeNetworkCount = CivilDoc.GetPipeNetworkIds().Count;
var pointCount = CivilDoc.CogoPoints.Count;

// 8 (window) and 16 (view) say only how the drawing was looked at.
var unsavedContent = ((dbmod ?? 0) & ~24) != 0;

return new {
    drawing = new {
        source = fromFile ? "saved file (drawingFile)" : "active drawing",
        name = fromFile ? System.IO.Path.GetFileName(Database.Filename) : Document.Name,
        path = Database.Filename,
        fingerprintGuid = Database.FingerprintGuid.ToString(),
        isNamed,
        isReadOnly = fromFile ? (bool?)null : Document.IsReadOnly,
        dbmod,
        hasUnsavedChanges = fromFile ? (bool?)null : unsavedContent,
        isSavedAndClean = fromFile ? (bool?)null : isNamed && !unsavedContent,
        coordinateSystem = settings.UnitZoneSettings.CoordinateSystemCode,
        units = settings.UnitZoneSettings.DrawingUnits.ToString(),
        angularUnits = settings.UnitZoneSettings.AngularUnits.ToString()
    },
    objectCounts = new {
        surfaces = surfaceCount,
        alignments = alignmentCount,
        corridors = corridorCount,
        sites = siteCount,
        pipeNetworks = pipeNetworkCount,
        cogoPoints = pointCount
    }
};
```

## Usage Notes
- This is a good first query to understand the drawing contents
- `path`, `fingerprintGuid`, and `dbmod` are the minimum identity check before a separately approved write
- `hasUnsavedChanges` leaves out a changed view or window (`DBMOD` 8, 16, 24), as `requireClean` does; `isSavedAndClean` is true only for a named drawing without unsaved changes
- `isReadOnly` is true when the drawing was opened read-only; `saveDrawing` is refused for it before anything runs
- Coordinate system code follows EPSG or Autodesk format
- Units can be Meter, Foot, etc.
- With `drawingFile` it describes that saved file: `source` says so, and `isReadOnly`, `dbmod`, `hasUnsavedChanges` and `isSavedAndClean` are `null` because they belong to an open drawing
