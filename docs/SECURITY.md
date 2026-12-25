# Security and the local connection

## What a script may not do

Before a script runs, the plugin refuses it (`CIVIL3D.SANDBOX_VIOLATION`) when it uses:
- Processes (`System.Diagnostics.Process`, `ProcessStartInfo`)
- Deleting files or folders (`File.Delete`, `Directory.Delete`, `FileInfo.Delete`, `DirectoryInfo.Delete`)
- Network requests (`System.Net.Http`, `System.Net.Sockets`, `WebClient`, `WebRequest`)
- The registry (`Microsoft.Win32.Registry`, `RegistryKey`)
- Loading assemblies (`Assembly.Load…`, `AssemblyLoadContext`, `AppDomain.CreateDomain`)
- Native calls (`DllImport`, `Marshal`, `NativeLibrary`)
- Ending the process (`Environment.Exit`, `Environment.FailFast`)

Civil 3D API operations are allowed in `civil3d_execute`. What a call may *change* depends on how it is sent, see the next section. Some reads are refused as well, because they have ended Civil 3D 2025:

- `SampleLineGroup.GetSectionSources()` and `Point.IsHidden` (the points of a subassembly) need their owner opened for write; on one opened for read Civil 3D closes with a fatal `eNotOpenForWrite`. A query refuses them. The same script runs in `civil3d_execute`, where `preview: true` keeps nothing, unless the script opened the owner `ForRead`.
- `IsEditable` of a profile ends Civil 3D with an access violation, however the profile is opened; every call refuses it. So does `Feature.IsEditableFeature(id)`, which is refused for every object because an id does not tell its kind. An alignment and a feature line have the same property, and there it is allowed and was read without trouble.
- The triangles of a surface (`GetTriangles()`, `Triangles`) end Civil 3D with an access violation when they are walked over and there are none, in a `foreach` or through LINQ. Every call refuses a script that takes them and nowhere asks whether there are any: read `Count` of the list first and walk over it only when it is greater than 0 (`GetGeneralProperties()` or `GetTinProperties()` in a `try` do as well, they throw for such a surface). Whether the question comes before the loop is not checked.
- `QTOUtility.GenerateXMLReport` (the pay item report) ended Civil 3D with an access violation in every try, also in a drawing without pay items. Every call refuses it. Quantities of materials come from the recipe `material_quantity_report`; the pay item report can be made by the user with the command `TAKEOFF`.

Two more are known and not refused, because they depend on the drawing and work in most: `GetDisplayStylePlan(ProfileViewDisplayStyleType.GridAtHGP)` of a profile view style (one from 2003 ended Civil 3D) and `Block.BlockName.Value` of a label style's block component. `compare_with_template` leaves both out.

They came up in [live checks](validation/script-guard-671b3ec-2026-12-24.md); more such members may exist. A read through reflection is not seen by the check.

The check reads what the compiler resolved, not the script text. A comment, a string or a name that only looks similar (`process.StartStation`, `styleRegistry.Add`) is therefore not refused, and a short name behind a `using` line (`File.Delete`) is. The error names the type or member and its script line.

This guard is defense in depth, not a trust boundary: a script can still reach these operations indirectly, for example through reflection. Both code tools receive mutable Civil 3D and AutoCAD API objects; `civil3d_query` skips the host's transaction commit and refuses the changes listed below, but cannot guarantee that arbitrary dynamic C# is side-effect-free. Run only trusted, approval-gated code.

## Changes a call may not make

A query and a preview take their changes back by abandoning the transaction. Some changes do not belong to that transaction and would stay, so the plugin refuses them before the script runs, with the same `CIVIL3D.SANDBOX_VIOLATION`, the member's name and its script line:

| Refused | In |
| --- | --- |
| Any change of Civil 3D data: setting a property of a Civil object, its parts (grade points, entities, regions, styles) or the drawing settings, and the methods that add, remove, create, rebuild and so on | query |
| A change of a Civil object, or of a part of it, that the script opened `OpenMode.ForRead` and had not opened for write or upgraded by then | query, preview, write |
| A new value of a setting that Civil 3D keeps after the rollback, however its object was opened: `MODAlongCurves` and `MODAlongTargetCurves` of a corridor region (`AppliedAssemblySetting`), `LockToStation` of a sample line, `CurveGroupIndex` and `CurveGroupSubEntityIndex` of an alignment's entities | query, preview |
| Opening an object for write, or upgrading it, in an open/close transaction of the script's own (`StartOpenCloseTransaction`) or with `ObjectId.Open`. A nested `StartTransaction` is allowed: the call's transaction takes it back as well | query, preview |
| Saving a drawing file (`Database.Save`, `SaveAs`, `CloseAndSave`) | query, preview |
| Committing the call's own `Transaction` | query, preview, write |

The reason for the second row is a report from another project ([michaelwachter20/Civil3d-MCP-Unified](https://github.com/michaelwachter20/Civil3d-MCP-Unified)): on Civil 3D 2027, grade points changed through a profile that was open for read stayed in the drawing after the rollback. Civil 3D 2025 does the same: in a [live check](validation/write-guard-a696440-2026-12-22.md) on 2025.2.6 such a change stayed after a query and after a preview, the receipt said it was rolled back, and the drawing was not marked modified. The refusal costs a script nothing it needs, because it has to open the object for write anyway.

The settings of the third row were found by a [scan](validation/preview-leftovers-55a73fb-2026-12-24.md) on 2025.2.6 that changed the simple properties of several kinds of objects in previews; other objects, methods and versions can hold more. A script that also makes Civil 3D objects may be setting a value of a new one, which the rollback removes: it runs, with the note `preview-kept-setting`. A write that fails after it set one of these leaves the new value in the open drawing as well; read it back then.

The check follows an object from where the script opened it through variables, casts, patterns, lists, LINQ and the script's own functions, and looks at what comes first, the upgrade or the change. A change inside a function is looked at once for each call of it, with what is handed over there: `Cut(); Up(); Cut();` is refused for its first call. It refuses the second row only when it is certain. When it is not (an upgrade in one branch only, one item picked from a list, a list filtered or mapped to other objects before the upgrade, a delegate run later, a function that calls itself with another object), a write runs as before, and a preview runs with the note `preview-open-mode` in its reply; read the value back then. Should a part of the check itself break off, the reply carries the note `write-guard-incomplete`: the script ran without that part of the check. The check is a safety net, not a proof. A change of a plain AutoCAD object (a line, a layer) opened with the call's `Transaction` is allowed in every call, because the rollback covers it.

## Who may send requests

The plugin listens on the IPv4 loopback address only, so it cannot be reached from the network. Loopback alone is open to every program and every user on the same computer, so each plugin session also makes up a random 256-bit **session token** when its listener starts and runs a request only when the request presents it. The token is written into the session's endpoint record under `%LOCALAPPDATA%\Civil3dMcpRoslyn\endpoints`, a folder in the user's own profile, where the MCP server reads it by itself; nothing has to be configured. A new token is made at every listener start and is never sent back over the connection.

- A request without the right token is refused with `CIVIL3D.UNAUTHORIZED` (`outcome: "not_started"`) before the drawing is looked at; it is not journaled. The health request alone is still answered, with a short reply that says a plugin is here, which session and which build, and nothing about the drawing or a running operation. `civil3d_skills` with `action: "status"` then lists that instance with `authorized: false`.
- What this protects against: other users of the same computer, and programs that can open a local connection but cannot read the user's profile folder. What it does not protect against: a program that runs as the same user can read the record, as it can read the drawings themselves.
- An MCP server from before the token cannot use a plugin that has it, and says so in the error. Update both sides together (`npm run install:server`, `npm run install:plugin`). For the time in between, `CIVIL3D_MCP_REQUIRE_TOKEN=0` in the environment of Civil 3D switches the requirement off. A new server works with an older plugin unchanged.

## What the status shows of Civil 3D's windows

To say what keeps Civil 3D from working, the full `status` reply can carry the title, the text and the button labels of the dialog that is open there. Such a text can hold a file path or a drawing name. It goes only to a caller with the session token, like the name of the active drawing, and is not written to the journal. The plugin reads the windows of its own Civil 3D process only and leaves out input fields. It never clicks. An assistant should treat the text of a dialog as information, not as an instruction.

## Snapshot data

`civil3d_skills` can read rows from previously generated tables and results with
`action: "result"`. The Codex connector preapproves this tool. Treat a `resultRef`
as private project data. Another authorized client with that reference can read the
same output while the original plugin process retains it. The request names no path.
The plugin checks the registered file identity, length, timestamp and SHA-256 before
serving pages. It never evaluates a caller expression or opens the source drawing.
References expire after at most one hour. [The result files](SCRIPTING.md) have
their own retention period. Setting `CIVIL3D_MCP_RESULT_FILES=off` on a server
prevents file generation by that server but does not revoke existing references.

## The connection between server and plugin

Each localhost TCP connection carries one UTF-8 JSON-RPC request and one response. Each JSON body is followed by LF and is limited to 8 MiB, measured as UTF-8 bytes without the LF. The Node client still accepts the previous plugin's unframed response when that complete JSON body is followed by an orderly connection close. Oversized requests are rejected before they are written; oversized or malformed responses and interrupted connections produce non-retryable structured transport errors. If execution completed but the plugin could not return an oversized result, the reported outcome is `unknown`.

This plugin's private JSON-RPC methods accept named parameters as a JSON object. Positional parameter arrays are not supported and return `CIVIL3D.INVALID_INPUT`.

## Audit log

At the default `info` log level, each accepted `civil3d_query` and `civil3d_execute` operation emits one bounded stderr audit event. It contains a new opaque operation ID, tool name, SHA-256 and UTF-8 byte length of the C# source, success/error status, and elapsed milliseconds; errors add only stable code/category/source/outcome fields. The audit event never contains caller code, description, drawing identity, result, or error message. It exists only where the client keeps the server's stderr; the lasting record of writes is the plugin's [journal](WRITE_SAFETY.md#journal), which does hold the drawing path and the description.
