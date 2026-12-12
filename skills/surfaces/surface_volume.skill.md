---
name: surface_volume
category: surfaces
description: Read cut/fill volumes from an existing TIN volume surface
requires_write: false
aliases: ["meglévő TIN térfogatfelület vágás és töltés térfogata", "read cut and fill volume from existing TIN volume surface", "meglévő térfogatfelület mennyiségének olvasása", "bevágás és töltés meglévő térfogatfelületen"]
workflow_tags: ["quantity_read"]
tested_civil_version: "2025"
validation_summary: "Live 2025 on d67e5bc confirmed ordered sources and signed balances in active and saved drawings. Fill minus cut was -12800, adjusted -23136. No temporary surfaces."
parameters:
  - name: surfaceName
    type: string
    required: true
    description: Name of an existing TIN volume surface
---

## Code Template

```csharp
var surfaceName = "";
if (string.IsNullOrWhiteSpace(surfaceName)) return new { error = "surfaceName is required" };

TinVolumeSurface volumeSurface = null;

foreach (ObjectId id in CivilDoc.GetSurfaceIds())
{
    var candidate = Transaction.GetObject(id, OpenMode.ForRead) as TinVolumeSurface;
    if (candidate != null && candidate.Name.Equals(surfaceName, StringComparison.OrdinalIgnoreCase))
    {
        if (volumeSurface != null) return new { error = "More than one TIN volume surface matches this name." };
        volumeSurface = candidate;
    }
}

if (volumeSurface == null) return new { error = "TIN volume surface not found" };

var volumeProps = volumeSurface.GetVolumeProperties();
var baseId = volumeProps.BaseSurface;
var comparisonId = volumeProps.ComparisonSurface;

return new {
    surfaceName = volumeSurface.Name,
    handle = volumeSurface.Handle.ToString(),
    baseSurfaceHandle = baseId.IsNull ? null : baseId.Handle.ToString(),
    comparisonSurfaceHandle = comparisonId.IsNull ? null : comparisonId.Handle.ToString(),
    drawingUnits = CivilDoc.Settings.DrawingSettings.UnitZoneSettings.DrawingUnits.ToString(),
    volumeUnits = "drawing units cubed",
    isOutOfDate = volumeSurface.IsOutOfDate,
    cutFactor = volumeSurface.CutFactor,
    fillFactor = volumeSurface.FillFactor,
    cutVolume = volumeProps.UnadjustedCutVolume,
    fillVolume = volumeProps.UnadjustedFillVolume,
    netVolume = volumeProps.UnadjustedNetVolume,
    fillMinusCut = volumeProps.UnadjustedFillVolume - volumeProps.UnadjustedCutVolume,
    adjustedCut = volumeProps.AdjustedCutVolume,
    adjustedFill = volumeProps.AdjustedFillVolume,
    adjustedNet = volumeProps.AdjustedNetVolume,
    adjustedFillMinusCut = volumeProps.AdjustedFillVolume - volumeProps.AdjustedCutVolume
};
```

## Usage Notes
- Run this template through `civil3d_query`; it only reads an existing `TinVolumeSurface`
- Create the volume surface beforehand in Civil 3D or in a separately approved write operation
- Do not create a temporary `TinVolumeSurface` inside `civil3d_query`: a live Civil 3D 2025 test rolled the object back but still changed `DBMOD` from 0 to 1
- A live Civil 3D 2025 read test kept both the surface count and `DBMOD` unchanged
- `netVolume` and `adjustedNet` preserve Civil's native API values. Use `fillMinusCut` for the
  signed raw balance and `adjustedFillMinusCut` after factors. Positive means excess fill.
  120 cut and 80 fill give -40. The Composite Volumes UI can use the opposite convention.
- Quantities are in drawing units cubed. Check the order of the source handles and
  `isOutOfDate`. A stale surface can still return plausible values. The surface flag alone
  does not verify the freshness of upstream data references.
