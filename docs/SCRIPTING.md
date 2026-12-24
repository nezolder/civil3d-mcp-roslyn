# Writing scripts: globals, results, long tables, pictures, other drawings

What a C# script sent through `civil3d_query` or `civil3d_execute` can use and what comes back.
The order of work around a call (status, target drawing, write inputs, readback) is in the
[usage guide](USAGE.md); the write inputs and the receipt are in [WRITE_SAFETY.md](WRITE_SAFETY.md).

Scripts are synchronous: a script that uses `await` is rejected before compiling, because awaiting
on the Civil 3D main thread can deadlock the application.

## Script globals

Code executed via `civil3d_execute` or `civil3d_query` has access to:

| Global | Type | Description |
|--------|------|-------------|
| `Document` | `Document` | Active AutoCAD document (not available when a query reads `drawingFile`) |
| `CivilDoc` | `CivilDocument` | Active Civil 3D document, or that of the `drawingFile` |
| `Database` | `Database` | Document database, or the database read from the `drawingFile` |
| `Transaction` | `Transaction` | Active transaction (on the `drawingFile` database when one is given) |
| `Editor` | `Editor` | Document editor (not available when a query reads `drawingFile`) |
| `DrawingFile` | `string` | The saved file a query reads instead of the active drawing; `null` otherwise. See [reading another drawing](#reading-another-drawing-and-switching-drawings) |
| `ImageFile(path)` | function | Marks a PNG or JPEG file as a picture to return; see [pictures](#pictures) |
| `NewImagePath(extension)` | function | A fresh file path in the plugin's image folder for a plot or export (`"png"` by default, also `"jpg"` and `"pdf"`) |
| `SaveTable(name, rows)` | function | Writes a long list to a JSON Lines file in the plugin's result folder and returns a summary to return instead of the rows; see [long tables and result files](#long-tables-and-result-files) |
| `ResultFilesEnabled` | bool | Whether this call can write a table or full-result file. Read only. |
| `ActivateDrawingAfterCall(path, openReadOnly)` | function | Write only: opens or activates a `.dwg` once the call has ended (read-only by default); used by the `switch_drawing` recipe |
| `RejectWrite(reason, details)` | function | Return this value directly to end a write before commit, save and drawing switch. The second argument is optional. |
| `Road` | `RoadMath` | Index built stations and preserve raw coordinates with `roadMath`. The `corridorCodes` feature adds `Road.Codes()` and link-only measurements. See [project codes](CORRIDOR_CODES.md). |

`QueryInput<T>(index)` is reserved for the plugin's [named query cache](SKILL_CATALOG.md#repeated-reads-with-different-inputs).
Write recipe parameters as ordinary declarations. Free C# receives no argument array.

### Offset targets

Use `Road.OffsetPath()` to collect a target's plan geometry once. Add line
segments with `Line(x0,y0,x1,y1)`, circular arcs with
`Arc(x0,y0,x1,y1,centerX,centerY,clockwise)` or signed world-XY bulges with
`Bulge(x0,y0,x1,y1,bulge)`. The first call to
`Intersect(axisX,axisY,rightX,rightY)` builds a range index. Supply a
direction vector pointing toward **positive offset**. Inspect the signed
`Offsets` and the separate `Overlap` flag. For the subassembly side, subtract
its applied attachment offset. See the `corridor_offset_check` recipe.

### Built stations

Build one index per baseline. For data-referenced corridors the 2025 API documents
`SortedStations()` as unavailable. Use the individual regions' applied station lists.

```csharp
var index = Road.Stations(corridor.IsReferenceObject
    ? baseline.BaselineRegions.Cast<BaselineRegion>().SelectMany(r => r.AppliedAssemblies.Stations())
    : baseline.SortedStations());
var match = index.Locate(requested, tolerance);
return new { match.Status, match.Before, match.After,
    stationKey = match.Built.HasValue ? Road.StationKey(match.Built.Value) : null };
```

`Values` is sorted with exact duplicates removed. `Between(from, to)` uses closed bounds.
`Locate` returns the strict neighbours and one of `exact`, `snapped`, `ambiguous` or
`notBuilt`. A midpoint tie within floating-point precision has no chosen station. Only
pass `Built.Value` to an applied assembly lookup after checking `HasValue`. Use the invariant
text key for a later lookup. Display labels can repeat under station equations.

`Road.StationRange(start, end, step, maxCount)` returns a closed grid without
accumulating the step. `Road.Stationing(start, end, endWithEquations, equations)`
accepts tuples of raw station, back station, ahead station and whether the outgoing
segment increases. Its `RawCandidates(number)` can return none, one, or several
raw stations. Use numeric values before display rounding. See `road_samples`.

`Road.ComparisonKey(fields)` hashes a sequence of UTF-8 strings with length prefixes.
Null and empty fields are distinct. Order and case matter. Use invariant text for numbers.
Keep the same field selection for both observations. For example, `road_context` compares
configured target assignments independently of measured geometry.

Use `Road.Section()` for a single built cross section. Create a part with
`AddPart(handle)` for each applied subassembly occurrence. On that part call `Inner`
and `Outer` with signed offset and world Z for the chosen point codes, then
`Link(offsetA, zA, offsetB, zB)` for each eligible segment. The section's
`Measure("left")` or `Measure("right")` returns the status and the unique outward
pair if available. See `road_section` for ambiguity handling and the optional chord.

`Road.Dependencies()` creates a drawing-local graph. Call `Link(source, dependent)`
with handles, then `Trace(changedHandles)`. Its `Layers` contain schedulable handles in
dependency order. `Cycles` groups mutually reachable members, including self-loops.
`Blocked` names downstream handles whose prerequisites lie in a cycle. The graph has
only the links supplied by the script. It does not read or rebuild a drawing.

`Road.ProfileDesign(pviData, useK: true)` builds an independent vertical layout from
ordered `(double station, double elevation, double curveLength)` tuples. The third
value means K in length per percentage point when `useK` is true. Otherwise it is
length. Endpoint values must be zero. `Points` describes tangent intersections
and symmetric curves. Evaluate `ElevationAt(rawStation)` at `Controls` or any
station in the design. Compare against native elevations with `profile_design_check`.

## Type names

All Civil 3D namespaces are auto-imported. A few type names exist in two of them and would otherwise be rejected as ambiguous (CS0104); they have a default meaning:

| Bare name | Means | Other type, by full name |
|-----------|-------|--------------------------|
| `DBObject`, `Entity` | `Autodesk.AutoCAD.DatabaseServices.*` | `Autodesk.Civil.DatabaseServices.*` |
| `ErrorStatus` | `Autodesk.AutoCAD.Runtime.ErrorStatus` | `Autodesk.Civil.ErrorStatus` |
| `Exception` | `System.Exception` | `Autodesk.AutoCAD.Runtime.Exception` |
| `Surface`, `Section` | `Autodesk.Civil.DatabaseServices.*` | `Autodesk.AutoCAD.DatabaseServices.*` |

A full name, the script's own `using X = …;` alias or a type the script declares still wins. Other duplicated names (for example `Table`) stay ambiguous and need the full name.

## Return values

For example, `return RejectWrite("No such corridor.", new { handle });` produces the tool error
`CIVIL3D.WRITE_REJECTED` with the receipt and optional `rejection` details. The plugin checks
this marker only as the script's return value. A nested marker or an ordinary object such as
`new { success = false }` cannot stop a commit. Use simple JSON-compatible diagnostics. An
already created backup or an external file written by the script remains on disk.

Return a value to get it back as JSON. Supported: primitives, strings, `Guid`, dates and times (ISO 8601 text), anonymous objects and classes or records declared in the script (public properties and fields, camelCase names), arrays, lists and any other sequence including LINQ queries without `.ToList()`, tuples (as arrays; element names do not exist at run time), `Dictionary<string, …>`, `ObjectId`, `Handle`, `Point2d/3d`, `Vector2d/3d`, `Scale2d/3d` and `Extents2d/3d` (as `{"min": …, "max": …}`). Enums return as their names (`"Tangent"`; combined flags as `"A, B"`). `DBObject` instances are refused.

Replies are kept small for the assistant that reads them. A `double` is rounded to 10 significant digits, and its whole part is never rounded: `650123.456789012` returns as `650123.4568`, `0.30000000000000004` as `0.3`. That is a tenth of a millimetre on a seven-digit coordinate and far finer than any angle or slope in a drawing; a script that needs every digit returns the number as text. `float` and `decimal` values are returned as they are.

A collection with more than 1000 items keeps its first 1000, and the reply is then wrapped as `{"result": …, "truncated": [{"path": "$.items", "returned": 1000, "total": 5234}]}`; `total` is `null` for a lazy sequence whose length is unknown. A lazy sequence runs the script's own code while the result is read, still inside the transaction and under the same loop checkpoints and timeout; an exception there is reported with its type and path.

The plugin limits the inline script value to 40000 characters of JSON before adding truncation
notices, file references and other reply metadata. It first removes items from the end of the
largest list, then shortens the longest text, then drops the last entries of a table keyed by name.
Lists also stop taking items once about 10000 values were converted. Each such cut appears under
`truncated` with `"reason": "size"`, for example
`{"path": "$.rows", "returned": 412, "total": 900, "reason": "size"}`, or with `returnedCharacters`
and `totalCharacters` for text. For named section queries the server can also withhold an incomplete
row. Check `rowsDelivered` and `rowsComplete` when present. Use `fullResult.resultRef` for stored
rows or narrow the request by name, station range, `Skip` or `Take`. Depth stays limited to 8.

NaN and Infinity have no JSON form. Each one becomes `null`, and the reply is wrapped as `{"result": …, "nonFinite": {"count": 3, "paths": ["$.rows[4].elevation", …]}}` with the first 20 paths, so one undefined number no longer discards the whole result. `truncated` and `nonFinite` appear side by side when both apply; a result with neither keeps its plain shape.

## Long tables and result files

Most of what a reply costs is long lists: every row stays in the assistant's conversation even when
the task needed one of them. A script can instead write a long list to a file and return a summary:

```csharp
var rows = new List<object>();
foreach (ObjectId id in CivilDoc.GetAlignmentIds())
{
    var alignment = (Alignment)Transaction.GetObject(id, OpenMode.ForRead);
    rows.Add(new { alignment.Name, alignment.StartingStation, alignment.EndingStation, alignment.Length });
}
return SaveTable("alignments", rows);
```

`SaveTable(name, rows)` converts each row like a result (same rounding, enum names, `ObjectId` and
point shapes; NaN and Infinity become `null`) and writes it as one line of JSON to
`%LOCALAPPDATA%\Civil3dMcpRoslyn\results\<date>-<time>-<name>-<id>.jsonl`. It returns:

```json
{
  "file": "C:\\Users\\...\\results\\20261208-170512-alignments-1a2b3c4d.jsonl",
  "rows": 214,
  "columns": ["name", "startingStation", "endingStation", "length"],
  "sample": [{"name": "A-1", "startingStation": 0, "endingStation": 812.4, "length": 812.4}],
  "summary": {
    "name": {"count": 214, "empty": 0, "distinct": 214},
    "length": {"count": 214, "empty": 0, "min": 12.5, "max": 3410.2}
  }
}
```

When your script supplies its own statistics, use `SaveTable(name, rows, compact: true)`.
This overload and the public `ResultFilesEnabled` flag require the plugin's `compactTables`
feature. A recipe that references either needs this support even in its inline views.
For on-disk tables this skips the generic summary and sample. The returned `complete`
flag covers file and row limits. Missing measurements still require separate counts.
With files disabled the same inline fallback applies to both forms.

`sample` holds the first 5 rows. `summary` has, per column, `count` (rows with a value), `empty`
(missing, `null` or empty text), `min` and `max` of the numbers, `distinct` texts (`distinctAtLeast`
past 1000) and `trues` of a yes/no column. A nested object such as a point is summarised as dotted
columns (`location.x`), three levels deep; the file keeps the row as it was. A row nested more
than four levels deep is shown in `sample` as its JSON text, so that the table still fits the
result's depth limit. `nonFinite` counts
NaN and Infinity values with the first 20 paths, and `rowsWithCutLists` counts lists inside rows
that were cut (1000 items, or 10 million characters of text in one row). A table stops at 1 000 000 rows or 100 MB, and `stopped` then says
which limit it reached. Up to 200 columns are summarised; `moreColumns` says how many more there are.
The assistant reads or searches the lines it needs from the file (each row is one line), so a
question about one object does not bring every row into the conversation.

**A result too long for the reply.** When a result would be cut (a list over 1000 items or more than
40000 characters), the plugin also writes the whole result to a `.json` file in the same folder and
the reply adds `fullResult`: `{"result": ..., "truncated": [...], "fullResult": {"file": "...",
"characters": 182344}}`. The `result` and `truncated` parts are cut by the same rules as without a file. The
file holds every item up to 100 000 per list, about 200 000 values and 20 million characters of text
in all; past those
`fullResult.truncated` says what even the file lacks (the first 20 cuts, with `truncatedCount` when
there are more). Small parts of the file stay on one line, and
a list longer than 1000 characters has one item per line. A file that cannot be written leaves
`fullResult: {"error": ...}` and the cut reply. A result that fits the reply looks exactly as
before and writes nothing.

**Remote detail.** With the `resultPages` feature, `SaveTable` and `fullResult` can include
a short-lived `resultRef`. Use `civil3d_skills` action `result` to project and filter a page
of stored rows without executing C# or reopening a drawing. See the [results guide](USAGE.md#reading-a-snapshot-without-another-drawing-call).
Tables are streamed. A full JSON document over 32 MiB stays available by local path only.
Each page checks the original file stamp and hash. A snapshot of a preview or pending
write is evidence about its returned data only.

**Where it works, and the switch.** The files stay on the Civil 3D computer. The MCP server setting
`CIVIL3D_MCP_RESULT_FILES=off` ([environment variables](INSTALL.md#environment-variables)) turns
both off for that client: nothing is written, `SaveTable` returns `file: null` with the first rows
under `items` instead of `sample` (at most 1000 rows and about 40000 characters; `itemsCut` then gives
how many came back and why), and a long result is cut as before. The setting is per MCP
server, so each client chooses for itself. `status` shows `resultFiles: false` when it is off, and
the tool description states the `SaveTable` rule only when it is on.

**Housekeeping.** Before allocating a new result path the plugin removes its own unchanged
output files (`.json`, `.jsonl`) older than three days, then the oldest until those files fit in
300 MB. The image folder uses the same ownership checks with a one-day lifetime. Each finished
file has a small record in `.civil3d-mcp-outputs` in its folder. Cleanup compares its name, size,
modification time and SHA-256. Files without a valid matching record (including legacy outputs)
stay in place and may need manual cleanup. Keep permanent exports in a separate location.
`CIVIL3D_MCP_RESULT_DIR` moves the folder. An older plugin knows neither: `SaveTable` fails there at
compilation (the server refuses it first with `CIVIL3D.PLUGIN_UPDATE_REQUIRED`, since the plugin
lists `resultFiles` among its `features`), and a long result is cut without a file.

## Pictures

A script can hand a picture to the assistant: it writes a PNG or JPEG file, for example by plotting to a raster device, and returns `ImageFile(path)` anywhere in its result. The plugin reads the file and sends it next to the JSON result; the MCP server passes it on as an image block after the text. In the JSON the picture is replaced by a reference in the order of the image blocks, `{"image": 1, "mimeType": "image/png", "bytes": 48213, "width": 1600, "height": 1280}`.

One result carries at most 4 pictures, 2 MB each and 4 MB together. A missing file, an unsupported
image or an exceeded limit fails the call with a message. `NewImagePath()` gives a temporary
path in `%LOCALAPPDATA%\Civil3dMcpRoslyn\images` subject to the cleanup above. Passing a path
to `ImageFile` alone never registers it for cleanup. The `plot_view_image` recipe uses both helpers.
Displaying the image block depends on the client. Check for `images` in the plugin's `features`
under `status` before using the helpers with older plugins.

## Reading another drawing and switching drawings

`civil3d_query` takes an optional `drawingFile`: the full path of a saved `.dwg` or `.dwt`. The plugin reads that file into a database of its own (`ReadDwgFile`, shared read access), points `Database`, `Transaction` and `CivilDoc` at it, runs the code or read recipe, and closes the file again before it answers; nothing is ever written back and the file is not locked while the script runs. `Document` and `Editor` are not available then (they throw), and `Application` and `HostApplicationServices.WorkingDatabase` still mean the active drawing. The reply carries a second text block `{"drawingFile": {...}}` with the path, fingerprint, file time and size, the time the read took, and `openInThisCivil`: a drawing open in Civil 3D may hold unsaved changes that the file does not. A file Civil 3D cannot read ends with `CIVIL3D.DRAWING_FILE_UNREADABLE` (`not_started`). Civil 3D still needs an open drawing to run the call, and `expectedDrawing`, when given, still guards that active drawing.

To open another drawing or bring it to the front, the `switch_drawing` recipe runs through `civil3d_execute` (so it asks for approval). Its script only calls `ActivateDrawingAfterCall(path, openReadOnly)`; the plugin carries the switch out after the call's command has ended, from the application's idle event, while the call still holds the operation lock. A drawing that is not open is opened read-only unless `openReadOnly` is false; a file another program holds is not opened for writing. Drawings are never closed. The receipt's `drawingSwitch` block says what happened: `done`, `opened`, `alreadyActive`, `skipped` (`"notIdle"` when Civil 3D did not become idle within 60 s; the switch is then dropped, never carried out later), `error`, and `activeDrawing` with the path, fingerprint and read-only state of the drawing active afterwards. A preview does not switch (`skipped: "preview"`). A switch made inside a script itself takes effect only after the command and leaves the call bound to the drawing it started on, which is why scripts must not do it.

The `status` action lists the other drawings open in each instance next to the active one (`otherOpenDrawings`; `isReadOnly: true` marks a read-only drawing), and with `view: "full"` every open drawing (`openDrawings`, with `isActive` and `isReadOnly`). The plugin reports the three abilities as the features `drawingFile`, `drawingSwitch` and `openDrawings`; the server refuses `drawingFile` and a script that calls `ActivateDrawingAfterCall` with `CIVIL3D.PLUGIN_UPDATE_REQUIRED` when the plugin lacks them.

## Compile a single C# code body offline

The skill test runner can check an individual UTF-8 `.cs` code body against locally supplied Civil 3D 2025 assemblies:

```powershell
dotnet run --project tests/skills/Civil3dMcp.SkillTests.csproj --configuration Release -- --code (Resolve-Path ./probe.cs).Path --as query
```

The file contains a script body as it would be sent to `civil3d_query` or `civil3d_execute`. It is compiled the way the plugin compiles it: as a script with the same imports, the default names for `Surface`, `Section`, `Entity` and the others, the globals `Document`, `CivilDoc`, `Database`, `Transaction` and `Editor`, and the picture helpers; the body may start with its own `using` lines and declare classes or records. The plugin's `await` rule and script guard are applied too. The optional `--as query`, `--as preview` or `--as write` also applies [what that kind of call may change](SECURITY.md#changes-a-call-may-not-make); without it that part is not checked. This checks diagnostics only; it does not execute the code or connect to Civil 3D. Success is exit code `0` together with the line `Civil 3D single C# code-body compilation passed: <file>`; `1` means compile errors, an `await` or a guard refusal, and `2` invalid arguments, a missing input file or missing Autodesk references. Calling the runner without arguments checks every skill template and its input tests instead, not your file. A successful compile is not live behavior evidence.
