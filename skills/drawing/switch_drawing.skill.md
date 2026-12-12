---
name: switch_drawing
category: drawing
description: Open a DWG or bring an already open drawing to the front, once the call has ended; opens read-only unless asked otherwise, never closes a drawing, and the receipt names the drawing that is active afterwards
requires_write: true
aliases: ["másik rajz megnyitása vagy előtérbe hozása", "open or activate another drawing", "rajzváltás aktív rajz cseréje", "switch the active drawing", "rajz megnyitása csak olvasásra"]
workflow_tags: ["source_state"]
tested_civil_version: "2025"
validation_summary: "Live 2025 on 174834f opened a copy read-only and returned. The original drawing then had DBMOD 1 in three runs. Trigger and opening for write unverified. Idle timeout tested offline."
verify_after: "Refresh status and match path, fingerprint and DBMOD on the destination. The receipt’s dbmodAfter belongs to the source."
parameters:
  - name: filePath
    type: string
    required: true
    description: Full path of the .dwg to open or bring to the front
  - name: openReadOnly
    type: bool
    required: false
    description: Open a drawing that is not open yet read-only; false opens it for writing, which is refused when another program holds the file. No effect on a drawing that is already open (default true)
---

## Code Template

```csharp
var filePath = "";
var openReadOnly = true;

filePath = (filePath ?? "").Trim();
if (filePath.Length == 0)
    return RejectWrite("filePath is empty.");
if (!System.IO.Path.IsPathFullyQualified(filePath))
    return RejectWrite("filePath must be a full path, for example C:\\Projects\\Site.dwg.");
if (!string.Equals(System.IO.Path.GetExtension(filePath), ".dwg", StringComparison.OrdinalIgnoreCase))
    return RejectWrite("Only .dwg drawings can be opened or brought to the front.");
var target = System.IO.Path.GetFullPath(filePath);

bool SamePath(string a, string b)
{
    if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
    try
    {
        return string.Equals(System.IO.Path.GetFullPath(a), System.IO.Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
    }
    catch (System.Exception)
    {
        return false;
    }
}

// Whether the drawing is open already, and whether it is the one this call runs in.
var alreadyOpen = false;
bool? openIsReadOnly = null;
foreach (Document open in Application.DocumentManager)
{
    string openFile = null;
    try { openFile = open.Database.Filename; } catch (System.Exception) { }
    if (SamePath(open.Name, target) || SamePath(openFile, target))
    {
        alreadyOpen = true;
        openIsReadOnly = open.IsReadOnly;
        break;
    }
}
var alreadyActive = SamePath(Database.Filename, target);
if (!alreadyOpen && !System.IO.File.Exists(target))
    return RejectWrite("The drawing is not open in this Civil 3D and its file does not exist.", new { filePath = target });

var note = ActivateDrawingAfterCall(target, openReadOnly);
return new
{
    success = true,
    requested = target,
    openReadOnly,
    alreadyOpen,
    alreadyOpenReadOnly = openIsReadOnly,
    alreadyActive,
    callRanIn = Database.Filename,
    note
};
```

## Usage Notes
- Switch only when the work needs another drawing active, and tell the user first: it changes what the person at the computer sees. To only read another drawing, run the query or read recipe with `drawingFile` instead; that changes nothing on screen.
- Send it with `civil3d_execute` and the usual `expectedDrawing` of the drawing that is active now. It changes no object, so `requireClean`, `backup` and `saveDrawing` are not needed.
- The switch happens after the call has ended. The receipt's `drawingSwitch` says what happened: `done` (the requested drawing is active), `opened`, `alreadyActive`, `error`, and `activeDrawing` with its path, fingerprint and `isReadOnly`. `skipped: "notIdle"` means Civil 3D did not become idle within 60 s: nothing was switched and nothing is left pending; call `status` before asking again.
- Identify again after the switch: pass the new path and fingerprint as `expectedDrawing` on the next call. Copies of one file share a fingerprint, so compare the path too.
- A drawing that is not open yet is opened read-only by default, so a later `saveDrawing` is refused there. Ask the user before opening for writing; a file held by another program (for example another Civil 3D) is not opened for writing.
- The recipe never closes a drawing, and does not switch in a `preview` (`skipped: "preview"`). It refuses a path that is not a full `.dwg` path, and a drawing that is neither open nor on disk.
- `receipt.dbmodAfter` and the change list describe the source transaction, which ends before activation. In [three live checks](../../docs/validation/live-smoke-174834f-2026-12-12.md), the source reported zero while the reactivated drawing showed `DBMOD=1`. Check the destination's `dbmod` in `status`. Investigate an unexpected change before saving or closing. Do not clear the flag or save just to satisfy `requireClean`.
