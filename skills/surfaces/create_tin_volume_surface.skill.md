---
name: create_tin_volume_surface
category: surfaces
description: Create a persistent TIN volume surface between an existing base and comparison surface with cut and fill factors
requires_write: true
aliases: ["térfogatfelület létrehozása két felület között", "create TIN volume surface between existing ground and design", "földmunka mennyiség térfogatfelülettel", "bevágás feltöltés térfogatfelület"]
workflow_tags: ["modeling", "quantity_read"]
tested_civil_version: "2025"
validation_summary: "Live 2025 creation, factors and reopened volumes verified earlier. On d67e5bc two of three generated runs saved expected prism volumes. One failed at Create without a commit. Inspect the receipt and both TINs before deciding how to proceed."
verify_after: "Read `surface_volume` by name. Check ordered source handles, factors, freshness and fillMinusCut before using the balance."
parameters:
  - name: baseSurfaceHandle
    type: string
    required: true
    description: Hex handle of the base surface (usually existing ground)
  - name: comparisonSurfaceHandle
    type: string
    required: true
    description: Hex handle of the comparison surface (usually design or corridor datum)
  - name: volumeSurfaceName
    type: string
    required: true
    description: New unique surface name
  - name: cutFactor
    type: double
    required: false
    description: Cut (swell) factor, finite and greater than 0, at most 10 (default 1.0)
  - name: fillFactor
    type: double
    required: false
    description: Fill (compaction) factor, finite and greater than 0, at most 10 (default 1.0)
  - name: styleName
    type: string
    required: false
    description: Existing surface style name; empty keeps the Civil 3D default (default "")
---

## Code Template

```csharp
var baseSurfaceHandle = "BASE_SURFACE_HANDLE";
var comparisonSurfaceHandle = "COMPARISON_SURFACE_HANDLE";
var volumeSurfaceName = "NEW_VOLUME_SURFACE_NAME";
var cutFactor = 1.0;
var fillFactor = 1.0;
var styleName = "";

var isHandle = new Func<string, bool>(value =>
    !string.IsNullOrWhiteSpace(value)
    && System.Text.RegularExpressions.Regex.IsMatch(value, "^[0-9A-Fa-f]{1,16}$"));
if (!isHandle(baseSurfaceHandle) || !isHandle(comparisonSurfaceHandle)
    || baseSurfaceHandle.Equals(comparisonSurfaceHandle, StringComparison.OrdinalIgnoreCase))
{
    return RejectWrite("Supply two distinct hexadecimal surface handles.");
}

if (string.IsNullOrWhiteSpace(volumeSurfaceName)
    || volumeSurfaceName != volumeSurfaceName.Trim()
    || volumeSurfaceName.Length > 255
    || volumeSurfaceName.Any(char.IsControl))
{
    return RejectWrite("volumeSurfaceName must be a trimmed non-empty name of at most 255 characters without control characters.");
}

if (!double.IsFinite(cutFactor) || !double.IsFinite(fillFactor)
    || cutFactor <= 0 || fillFactor <= 0 || cutFactor > 10 || fillFactor > 10)
{
    return RejectWrite("cutFactor and fillFactor must be finite, greater than 0 and at most 10.");
}

foreach (ObjectId existingId in CivilDoc.GetSurfaceIds())
{
    var existing = Transaction.GetObject(existingId, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Surface;
    if (existing != null && existing.Name.Equals(volumeSurfaceName, StringComparison.OrdinalIgnoreCase))
    {
        return RejectWrite("A surface with this name already exists.", new { volumeSurfaceName });
    }
}

Autodesk.Civil.DatabaseServices.Surface ResolveSurface(string handle)
{
    try
    {
        var id = Database.GetObjectId(false, new Handle(System.Convert.ToInt64(handle, 16)), 0);
        var surface = Transaction.GetObject(id, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Surface;
        return surface == null || surface.IsErased || surface is TinVolumeSurface || surface is GridVolumeSurface ? null : surface;
    }
    catch
    {
        return null;
    }
}

var baseSurface = ResolveSurface(baseSurfaceHandle);
var comparisonSurface = ResolveSurface(comparisonSurfaceHandle);
if (baseSurface == null || comparisonSurface == null)
{
    return RejectWrite(
        "Both handles must identify existing non-volume Civil 3D surfaces in this drawing.",
        new { baseFound = baseSurface != null, comparisonFound = comparisonSurface != null });
}

ObjectId styleId = ObjectId.Null;
if (styleName.Length > 0)
{
    try
    {
        styleId = CivilDoc.Styles.SurfaceStyles[styleName];
    }
    catch
    {
        styleId = ObjectId.Null;
    }
    if (styleId.IsNull)
    {
        return RejectWrite("The requested surface style does not exist.", new { styleName });
    }
}

var volumeSurfaceId = styleId.IsNull
    ? TinVolumeSurface.Create(volumeSurfaceName, baseSurface.ObjectId, comparisonSurface.ObjectId)
    : TinVolumeSurface.Create(volumeSurfaceName, baseSurface.ObjectId, comparisonSurface.ObjectId, styleId);
if (volumeSurfaceId.IsNull)
{
    throw new InvalidOperationException("TIN volume surface creation returned an invalid object ID.");
}

var volumeSurface = (TinVolumeSurface)Transaction.GetObject(volumeSurfaceId, OpenMode.ForWrite);
volumeSurface.CutFactor = cutFactor;
volumeSurface.FillFactor = fillFactor;

var volumes = volumeSurface.GetVolumeProperties();
return new {
    success = true,
    name = volumeSurface.Name,
    handle = volumeSurface.Handle.ToString(),
    style = volumeSurface.StyleName,
    baseSurface = new { name = baseSurface.Name, handle = baseSurface.Handle.ToString() },
    comparisonSurface = new { name = comparisonSurface.Name, handle = comparisonSurface.Handle.ToString() },
    drawingUnits = CivilDoc.Settings.DrawingSettings.UnitZoneSettings.DrawingUnits.ToString(),
    volumeUnits = "drawing units cubed",
    isOutOfDate = volumeSurface.IsOutOfDate,
    cutFactor = volumeSurface.CutFactor,
    fillFactor = volumeSurface.FillFactor,
    unadjustedCut = volumes.UnadjustedCutVolume,
    unadjustedFill = volumes.UnadjustedFillVolume,
    unadjustedNet = volumes.UnadjustedNetVolume,
    fillMinusCut = volumes.UnadjustedFillVolume - volumes.UnadjustedCutVolume,
    adjustedCut = volumes.AdjustedCutVolume,
    adjustedFill = volumes.AdjustedFillVolume,
    adjustedNet = volumes.AdjustedNetVolume,
    adjustedFillMinusCut = volumes.AdjustedFillVolume - volumes.AdjustedCutVolume
};
```

## Usage Notes

- This is a write-capable template: confirm the full drawing identity first and run it with `civil3d_execute`; use `saveDrawing: true` only for an approved save.
- The volume surface stays in the drawing. It references its base and comparison surfaces, so after the road model or ground changes it can be rebuilt and read again with `bounded_volumes` or `surface_volume` instead of being recreated. Until it is rebuilt, `isOutOfDate` is true and the old volumes are returned; with automatic rebuild off, rebuild it in Civil 3D first.
- Base is subtracted from comparison: where the comparison surface is lower than the base, the volume is cut; where it is higher, fill. Choose the order deliberately (for example existing ground as base, corridor datum as comparison).
- Volumes are in drawing units cubed (m³ in a metric drawing). Use `fillMinusCut` (raw) or `adjustedFillMinusCut` (after factors) for an explicit balance, positive for excess fill. The other net fields retain their native values.
- Source surfaces may be data-shortcut references; they are not modified.
