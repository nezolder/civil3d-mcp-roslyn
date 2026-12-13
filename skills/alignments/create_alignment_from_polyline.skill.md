---
name: create_alignment_from_polyline
category: alignments
description: Create a siteless alignment from one open non-degenerate 2D polyline while preserving its source
requires_write: true
aliases: ["nyomvonal létrehozása 2D polivonalból", "create alignment from open 2D polyline", "open polyline to alignment conversion"]
workflow_tags: ["modeling"]
tested_civil_version: "2025"
validation_summary: "Live 2025 on 174834f created and saved an alignment with explicit style and label set, confirmed the style and retained the source. Label appearance unverified."
verify_after: "Compare `alignment_geometry_audit` with the original vertices and bulges. Confirm the source polyline is intact."
parameters:
  - name: sourceHandle
    type: string
    required: true
    description: Hex handle of an existing open 2D model-space Polyline
  - name: alignmentName
    type: string
    required: true
    description: New unique alignment name
  - name: alignmentStyleName
    type: string
    required: true
    description: Existing alignment style name from road_design_readiness
  - name: alignmentLabelSetName
    type: string
    required: true
    description: Existing alignment label-set name from road_design_readiness
---

## Code Template

```csharp
var sourceHandle = "SOURCE_POLYLINE_HANDLE";
var alignmentName = "";
var alignmentStyleName = "";
var alignmentLabelSetName = "";

if (string.IsNullOrWhiteSpace(sourceHandle)
    || !System.Text.RegularExpressions.Regex.IsMatch(sourceHandle, "^[0-9A-Fa-f]{1,16}$"))
{
    return RejectWrite("sourceHandle must be a non-empty hexadecimal handle.");
}

if (string.IsNullOrWhiteSpace(alignmentName)
    || alignmentName != alignmentName.Trim()
    || alignmentName.Length > 255
    || alignmentName.Any(char.IsControl))
{
    return RejectWrite("alignmentName must be a trimmed non-empty name of at most 255 characters without control characters.");
}

if (string.IsNullOrWhiteSpace(alignmentStyleName) || string.IsNullOrWhiteSpace(alignmentLabelSetName))
    return RejectWrite("Supply alignmentStyleName and alignmentLabelSetName from road_design_readiness.");

// Host access starts here.
foreach (ObjectId existingAlignmentId in CivilDoc.GetAlignmentIds())
{
    var existing = Transaction.GetObject(existingAlignmentId, OpenMode.ForRead) as Alignment;
    if (existing != null && existing.Name.Equals(alignmentName, StringComparison.OrdinalIgnoreCase))
    {
        return RejectWrite("An alignment with this name already exists.", new { alignmentName });
    }
}

ObjectId sourceId;
try
{
    var sourceHandleValue = new Handle(System.Convert.ToInt64(sourceHandle, 16));
    sourceId = Database.GetObjectId(false, sourceHandleValue, 0);
}
catch
{
    return RejectWrite("sourceHandle does not resolve to an object in this drawing.", new { sourceHandle });
}

var source = Transaction.GetObject(sourceId, OpenMode.ForRead) as Polyline;
if (source == null || source.IsErased)
{
    return RejectWrite("sourceHandle must identify an existing Autodesk.AutoCAD.DatabaseServices.Polyline.", new { sourceHandle });
}

var blockTable = (BlockTable)Transaction.GetObject(Database.BlockTableId, OpenMode.ForRead);
var modelSpaceId = blockTable[BlockTableRecord.ModelSpace];
if (source.OwnerId != modelSpaceId)
{
    return RejectWrite("sourceHandle must identify a Polyline directly in ModelSpace.", new { sourceHandle });
}

if (source.Closed || source.NumberOfVertices < 2 || source.Length <= 1e-9)
{
    return RejectWrite("source polyline must be open and non-degenerate.", new { sourceHandle });
}

ObjectId styleId;
ObjectId labelSetId;
try
{
    styleId = CivilDoc.Styles.AlignmentStyles[alignmentStyleName];
    labelSetId = CivilDoc.Styles.LabelSetStyles.AlignmentLabelSetStyles[alignmentLabelSetName];
}
catch (System.Exception ex) when (ex is not OperationCanceledException)
{
    return RejectWrite("Cannot resolve the alignment style or label set. Check road_design_readiness.", new { alignmentStyleName, alignmentLabelSetName });
}

if (styleId.IsNull || labelSetId.IsNull)
{
    return RejectWrite("Required alignment style or alignment label set is invalid.", new { alignmentStyleName, alignmentLabelSetName });
}

var options = new PolylineOptions
{
    PlineId = sourceId,
    EraseExistingEntities = false,
    AddCurvesBetweenTangents = false
};

var alignmentId = Alignment.Create(
    CivilDoc,
    options,
    alignmentName,
    ObjectId.Null,
    source.LayerId,
    styleId,
    labelSetId
);
if (alignmentId.IsNull)
{
    throw new InvalidOperationException("Alignment creation returned an invalid object ID.");
}

var alignment = Transaction.GetObject(alignmentId, OpenMode.ForRead) as Alignment;
if (alignment == null || alignment.IsErased)
{
    throw new InvalidOperationException("Alignment creation did not return a readable alignment.");
}

if (alignment.StyleId != styleId)
    throw new InvalidOperationException("The new alignment does not use the requested style.");

var sourceAfter = Transaction.GetObject(sourceId, OpenMode.ForRead, false) as Polyline;
var sourcePreserved = sourceAfter != null && !sourceAfter.IsErased;
if (!sourcePreserved)
{
    throw new InvalidOperationException("The source polyline was not preserved.");
}

return new {
    success = true,
    name = alignment.Name,
    handle = alignment.Handle.ToString(),
    style = alignment.StyleName,
    requestedLabelSet = alignmentLabelSetName,
    layer = alignment.Layer,
    length = alignment.Length,
    startStation = alignment.StartingStation,
    endStation = alignment.EndingStation,
    entityCount = alignment.Entities.Count,
    sourceHandle = source.Handle.ToString(),
    sourcePreserved
};
```

## Usage Notes

- This is a write-capable template; confirm the full drawing identity before execution and use `saveDrawing: true` only for an approved save.
- The source must be a directly owned ModelSpace `Polyline`, open, and longer than the tolerance above. It is not erased.
- Query `road_design_readiness` with `families: ["alignment","alignmentLabelSet"]`. Supply both existing names from this drawing. The recipe checks the created alignment style. Verify the resulting labels separately.
- This creates only the siteless alignment. It does not add spirals, superelevation, profiles, corridors, or sections.
