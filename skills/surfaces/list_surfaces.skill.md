---
name: list_surfaces
category: surfaces
description: List all surfaces in the active Civil 3D drawing with name, type, layer, and basic statistics
requires_write: false
aliases: ["Civil 3D felületek listázása típus és alapstatisztika szerint", "list surfaces with type and basic statistics", "terepfelület leltár", "meglévő terepfelületek listája", "list existing ground surfaces"]
workflow_tags: ["source_state"]
tested_civil_version: "2025"
validation_summary: "Offline: 2025 API compilation. Recipe-specific live coverage is not recorded here; verify the required case before use."
parameters: []
---

## Code Template

```csharp
var surfaces = new List<object>();

foreach (ObjectId id in CivilDoc.GetSurfaceIds())
{
    var surface = Transaction.GetObject(id, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Surface;
    if (surface == null) continue;

    var info = new Dictionary<string, object>
    {
        ["name"] = surface.Name,
        ["handle"] = surface.Handle.ToString(),
        ["layer"] = surface.Layer,
        ["style"] = surface.StyleName,
        ["type"] = surface is TinVolumeSurface ? "TINVolume" : surface is TinSurface ? "TIN" : surface is GridSurface ? "Grid" : "Other"
    };

    if (surface is TinSurface tin)
    {
        try
        {
            var props = tin.GetGeneralProperties();
            info["minElevation"] = props.MinimumElevation;
            info["maxElevation"] = props.MaximumElevation;
            info["numberOfPoints"] = props.NumberOfPoints;
        }
        catch (InvalidOperationException error)
        {
            // Civil 3D has no statistics for a surface that nothing was added to yet.
            info["statistics"] = error.Message;
        }
    }

    surfaces.Add(info);
}

return new { count = surfaces.Count, surfaces };
```

## Usage Notes
- Returns all surfaces in the drawing (TIN, Grid, TINVolume)
- TIN surfaces include elevation statistics; Grid and TIN volume surfaces are listed without them
- A TIN surface without points or triangles has Civil 3D's message in `statistics` instead of the numbers
- Use the `name` field to reference surfaces in other operations
