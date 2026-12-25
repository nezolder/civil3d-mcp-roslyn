# Using the Civil 3D MCP: the working order

This is the one place that says how an assistant should work with this server: which call comes
first, how the target drawing is identified, how a write is sent and checked, and what to do after
an error. The README and the other documents refer here and do not repeat it.

The server hands this text to the assistant by itself, so no separate skill has to be installed:

- the first part ("Working order") is sent as the server's MCP `instructions` and is the reply to
  `civil3d_skills` with `action: "guide"`;
- each later part is the reply to `action: "guide"` with the `topic` named in its marker line;
- the descriptions of `civil3d_query` and `civil3d_execute` point to the guide, because a tool
  description is the one channel every MCP client passes on.

The marker lines (`<!-- topic: name -->`) are read by the server; keep one in front of each part.
The first part must stay under 2 KB and every other part under 6 KB. The guide describes the
mechanism only. Rules that belong to an office or a project (where backups are kept, how many
attempts are allowed, how results are reported) are not part of it.

<!-- topic: core -->
## Working order

1. Use `civil3d_skills` with `action: "status"` for the target instance, drawing and activity.
   Pass its full `databaseFilename` and `fingerprintGuid` as `expectedDrawing`. Recheck after a switch.
2. Prefer a reviewed recipe: `search`, `get` with `view: "card"`, then run it by name with `skill`
   and `params`. Adapt the nearest template or write synchronous C# only when no recipe fits.
3. Read with `civil3d_query`. Filter by handle or station. Check freshness, coverage and
   truncation. Distinguish built geometry from estimates.
4. Write authorized changes with `civil3d_execute`, each with `requireClean: true`, `saveDrawing:
   true` for a change to keep and a one-line `description`. Add `backup: true` on the first write
   to a drawing in a session and before a large or risky change (deleting, many objects,
   rebuilding). Preview an unfamiliar change first. Never save in code. Query and preview roll
   back their transaction. External effects can persist.
5. Check the `receipt` for `committed`, `saved` and `changes`. Verify the intended geometry by query.
   On error check `outcome` and the receipt. Never repeat an unknown write.

Read topic `writing` before the first write and `errors` after any error or timeout. Other topics
of `action: "guide"`: `drawing`, `csharp` (before new C#), `civil`, `corridors`, `results`, or a task guide name.

<!-- topic: drawing -->
## Target drawing and reading

### Identifying the target drawing

- `civil3d_skills` with `action: "status"` gives, for each running instance, `activeDrawing` with
  `databaseFilename` (full path) and `fingerprintGuid`, `buildMatchesServer` (`pluginBuild` when
  it does not match), `operationInProgress` and `queueDepth`. It runs no command in Civil 3D, so
  it does not disturb an instance somebody else is working in.
- `activeDrawing` includes cached `dbmod` (0 means clean at `observedAtUtc`; `dbmodMeaning` names
  bits other than 1, objects, such as `view`), `activeCommand` (`null` when idle or unknown).
  Use `requireClean: true` to check again in a write that needs a clean drawing.
- `blockingWindow` (title, text, buttons) is a dialog that stops Civil 3D; see topic `errors`.
- `otherOpenDrawings` lists the other drawings open in that instance (`databaseFilename`,
  `fingerprintGuid`), as of the same look; missing from an older build. `isReadOnly: true` marks
  a read-only drawing. `view: "full"` adds `openDrawings`, process, port and times.
- When `activeDrawingKnown` is false, or the action is not available (older installation), read
  `Database.Filename` and `Database.FingerprintGuid.ToString()` with one small `civil3d_query`
  sent without `expectedDrawing`. That is the only call that may omit it.
- Drawings made from the same template or copied from one file can share a fingerprint. The full
  path then tells them apart, compared case-insensitively.
- These do not identify the target: a window title, the active document seen through COM, a file
  time stamp, or the user's statement about what is open. The visible window and the MCP
  connection can belong to different instances.
- An instance listed with `authorized: false` did not accept this server's session token. It
  tells nothing about its drawing, and a call to it ends with `CIVIL3D.UNAUTHORIZED`
  (`not_started`). The server and the plugin are of different versions or use different endpoint
  folders; tell the user.
- With several instances running, `expectedDrawing` selects the instance whose active drawing
  matches. A call without it is refused with `CIVIL3D.INSTANCE_SELECTION_REQUIRED`, which lists
  the candidates; pass `instanceId` for that one bootstrap query.
- The plugin compares `expectedDrawing` with the active drawing immediately before the script
  runs. A difference is `CIVIL3D.DRAWING_MISMATCH` with `outcome: "not_started"`.
- Identify again after the user switches windows or drawings, after a drawing is closed or
  reopened, and after Civil 3D restarts. Object references kept from before (an `ObjectId`, a
  cached object) are no longer valid then; look the objects up again.
- To only read another drawing, use `drawingFile` (below); it changes nothing on screen.
- To activate a drawing, tell the user first and run `switch_drawing` via `civil3d_execute`.
  It brings an open drawing forward or opens a file read-only unless `openReadOnly: false`.
  It closes nothing. The receipt's `dbmodAfter` belongs to the source. Check `drawingSwitch`
  (`done`, `opened`, `error`, `activeDrawing`) and match the destination path and fingerprint
  in `status`. Investigate unexpected changes before saving or closing. Scripts must never
  open, close or activate documents themselves (`DocumentManager.Open`, `MdiActiveDocument`).

### Reading

- A read needs no saved state, no `DBMOD` check and no backup. The query transaction is never
  committed. `civil3d_query` still runs the code it is given, so send only code meant to read.
- For large results, choose useful fields, aggregate in the script or page by scope.
  Preserve the identities and station precision needed for follow-up calls.
- The inline value has a 40000 character limit before metadata. A collection keeps at most 1000 items, and a result
  that is still too long loses the end of its largest lists, then of long texts. The reply is
  then wrapped as `{result, truncated: [{path, returned, total}]}`, with `reason: "size"` on a
  cut made for size. NaN and Infinity come back as `null` with
  `{result, nonFinite: {count, paths}}`. Separate scan coverage from rows delivered.
  Check `rowsComplete` when present. Use `fullResult.resultRef` for pages (topic `results`), read
  `fullResult.file` locally or narrow the query by handle, station range, `Skip` and `Take`.
- Numbers are rounded to 10 significant digits; the whole part is never rounded. Return a
  number as text when every digit matters.
- Do not create temporary objects in a query. The rollback removes them, but Civil 3D can
  still mark the drawing as modified, and `requireClean` then refuses the next write.
- A query reads the open drawing as it is in memory, including unsaved changes. Say whether a
  statement rests on the open drawing or on the saved file.
- To read a drawing without opening it (another file, a backup), pass `drawingFile` with its full
  path to `civil3d_query`, with code or a read skill. `Database`, `Transaction` and `CivilDoc` then
  point at that file as saved on disk; `Document` and `Editor` are not available, and
  `Application` and `WorkingDatabase` still mean the active drawing. The reply's `drawingFile`
  block names the file, its fingerprint and time, and `openInThisCivil`: unsaved changes of a
  drawing open in Civil 3D are not in the read. Reading the active drawing's own file once raised
  its `DBMOD` to 16 (view only) in a test; check `dbmod` before a write with `requireClean`.
- Pass `timeoutSeconds` in advance for a read that is known to take long.
- To see the drawing, run the skill `plot_view_image`: it returns a picture of the extents or of
  a window, drawn by the plot engine. A picture shows the look; read sizes and coordinates with
  a query. `plot_layouts_to_pdf` checks the page setup of sheets and plots them to PDF files.
  A plot can mark the drawing as modified without writing an object (`dbmodAfter` in the
  result), and `requireClean` then refuses the next write: take pictures after the writes they
  check.

<!-- topic: writing -->
## Writing

A write is one `civil3d_execute` call, which does its own checks; do not replace them with
separate calls.

| Input | Effect |
| --- | --- |
| `expectedDrawing` | Required for a write. The freshly identified full path and fingerprint. On a difference nothing runs. With several instances it selects the right one. |
| `requireClean: true` | Nothing runs on a drawing with unsaved changes (`CIVIL3D.DRAWING_NOT_CLEAN`, `not_started`). |
| `backup: true` | Before the script runs, the saved DWG file is copied to a time-stamped file. A file unchanged since its last copy is not copied again (`backupReused`). It needs a named drawing and asks for a clean one unless `requireClean: false` is set. If the copy fails nothing runs (`CIVIL3D.BACKUP_FAILED`). |
| `backupDirectory` | Absolute folder for that copy; by default a per-user folder on the computer that runs Civil 3D. Ask the user where backups belong. |
| `saveDrawing: true` | The call saves the named drawing after the transaction and the document lock are closed. A read-only or unnamed drawing is refused before anything runs. |
| `preview: true` | The script runs with write access, then its transaction is abandoned: no commit, no save, no backup, and `idempotencyKey` is not used up. Leave the other inputs as the real call will have them; their checks still run. |
| `changeItems` | How many objects the receipt lists by handle and name in each group, 0 to 100, default 10. |
| `description` | One line about the change. Shown on the command line and kept in the write journal. |
| `timeoutSeconds` | Script time limit, 1 to 1800 seconds, default 120. Set it in advance for a known long operation. |
| `idempotencyKey` | For a long or timeout-prone write (rebuild, many objects), so that `status` can report its outcome. See `errors`. |
| `undoWriteId` | Instead of `code` or `skill`: takes back the last write, see below. |

Rules for the script:

- No `Database.SaveAs`, no queued `QSAVE`; `WBLOCK` is no backup.
- It runs on the main thread inside the provided `Transaction`, which the call commits. Open what
  you change with it, `ForWrite`. No parallel work, no two writes at once.
- Check postconditions inside the script. Throw or return `RejectWrite(reason, details)`
  on failure. Keep related changes atomic when a partial edit would be invalid; split a risky
  change of independent steps (clone, move to another layer, delete) into separate calls and
  read the state back between them.

Request `backup: true` on the first write to a drawing in a session and before a large or risky
change (deleting, many objects, rebuilding a corridor or alignment). A later small write in a
series that saved after each step needs no new copy. After a new copy the plugin removes its own
older copies of that drawing, except the last days' and each older day's first (`backupThinning`),
so an earlier `backupPath` can be gone. Do not add routine copies by hand. `requireClean` can stay on a later call only when the previous call also saved.
Civil 3D can mark a saved drawing modified by itself (topic `civil`).

### Several drawings

A call covers the active drawing of the selected instance only. To change several, identify all
of them first, then send one call per drawing, one after another, each with its own inputs. Stop
when one fails or its outcome is unknown, and report which ones were changed and saved.

### Receipt and readback

Every write that reached the drawing returns a receipt as a second text block,
`{"receipt": {...}}`, failed and refused ones too, also in `structuredContent.receipt`.
Fields: `dbmodBefore`, `dbmodAfter`, `preview`, `committed`, `saved`, `fileLastWriteUtc`,
`backupPath`, `changes`, `saveSettle`, and `drawing` when it is not the `expectedDrawing`.

- `committed` says whether the change is in the open drawing, `saved` whether this call wrote the
  file. Take the save state (`saved: true`, `dbmodAfter: 0`) and the backup location from the
  receipt, not from a separate `DBMOD` query.
- After a failed save the receipt shows `committed: true`, `saved: false`: the change is in the
  open drawing and not in the file.
- `changes` is what the write did, read back from the drawing and not taken from the script:
  `added`, `modified` and `erased`, each with `count`, `byType` and the first `items`
  (`type`, `handle`, `name`, `layer`; `more` counts the rest). `containers` counts tables,
  dictionaries, layout blocks and draw order lists apart. `complete: false` comes with a `note`
  on what can be missing. Stop at an unexpected type or count, also after a script that reported
  success. After a failed script `changes` has no list, only `rolledBack`.
- A preview has `preview: true`, `committed: false` and `rolledBack` in `changes`. On
  `rolledBack: false` stop and report what `leftTypes` or `notRestored` names; `(moved)` is an
  object left in another block or space (`AssumeOwnershipOf`). Civil 3D can update dependent
  objects after a real commit. Check `dbmodAfter`; keep `requireClean` and `backup` on the real call.
- To undo your last write (one Undo step each), send `undoWriteId` with its `writeId` (receipt, or
  `lastWrite` in `status`) and `expectedDrawing`, with `saveDrawing: true` if the write was saved.
  It is refused (`CIVIL3D.UNDO_REFUSED`) once anything else happened, and always for a changed
  surface (`undoWarning`): Undo can end Civil 3D there, also by hand. Tell the user.
- Civil 3D keeps corridor targets after a preview or an Undo; the plugin sets them back
  (`valuesSetBack`). What it could not is in `notRestored`: write `before` back, then rebuild.
- The receipt and a clean state do not prove that the geometry is right. Read the result back
  with a targeted query (objects, values, extents), or report the check as missing.
- To check the saved file itself rather than the open drawing, run the skill
  `saved_drawing_readback` with the handles from the receipt.

### Older plugin

`CIVIL3D.PLUGIN_UPDATE_REQUIRED` (`not_started`) names an unsupported feature. No script ran.
Keep the inputs (without `preview` a trial is a real write) and arrange an update with the user.

<!-- topic: errors -->
## Errors, time limits and uncertain outcomes

An error reply has `isError: true`, a text message and `structuredContent` with schema
`civil3d-mcp-error/v1`: `code`, `category`, `message`, `source`, `outcome`, `retryable`. The
server never repeats a call by itself.

| `outcome` | Meaning | What to do |
| --- | --- | --- |
| `not_started` | Nothing ran. | Fix the cause (target drawing, clean state, an input), then send again. |
| `reported_error` | The plugin ended the operation and reported it. | The receipt's `committed` says whether the change went in. |
| `unknown` | The outcome is not known. | Stop and reconcile as described below. Do not resend. |

### Time limits

- `CIVIL3D.TIMEOUT` is the script limit (120 s, or `timeoutSeconds`). The plugin stopped before
  commit (`reported_error`). Check the receipt and external effects before increasing the limit.
- `CIVIL3D.COMMAND_TIMEOUT`, `CIVIL3D.TRANSPORT_ERROR`, `CIVIL3D.RESPONSE_TOO_LARGE`,
  `CIVIL3D.CANCELLED` after sending and the MCP client's own timeout mean `unknown`. The operation
  may still be running or committed.
- `CIVIL3D.COMMAND_CONTEXT_TIMEOUT` means the call did not start: nothing began within 15 seconds,
  or a window has held the operation before it for half a minute. The message, and
  `blockingWindow` in `status`, name the dialog or command in the way. Tell the user which it is;
  the answer is theirs, so never press its buttons yourself.

### Uncertain outcome

1. Stop: no write, no save, no retry. A timeout, a responsive Civil 3D window or the Esc key
   proves neither a rollback nor a completion.
2. Use `civil3d_skills` with `action: "status"` outside the drawing queue. Check
   `operationInProgress`, `queueDepth` and, while busy, `currentOperation`, `operationStage`,
   `operationElapsedMs`, `stageElapsedMs`. Avoid queuing more calls or probing with C#.
   If Civil is idle but the call is stuck, the user can type `C3DMCPRESET`. Only a call whose
   script has ended can be released (`CIVIL3D.COMMAND_FAILED`).
3. If the write used an `idempotencyKey`, pass it with the original `instanceId` to status.
   Check `writeStatus` for pending, committed or uncertain writes. Neither `notRetained`
   nor `unavailable` proves rollback. Match `writeId` with the receipt and local journal
   `%LOCALAPPDATA%\Civil3dMcpRoslyn\journal\<year>-<month>.jsonl` (`timeUtc`, `description`,
   `ok`, `errorCode`, `committed`, `saved`, `backupPath`). One that has not ended: folder `running`.
4. Identify the drawing again and compare the real objects and the saved state with what the
   write intended. Only then decide whether anything has to be sent again.
5. A repeated `idempotencyKey` can return `CIVIL3D.IDEMPOTENCY_COMPLETED`, `_IN_PROGRESS`,
   `_UNCERTAIN` or `_CONFLICT`. That attempt did not start. Only 256 finished keys survive
   within a session. A key never replaces step 4.
6. While the state is uncertain, do not reload the plugin, restart Civil 3D, or overwrite or
   restore files. Restore from the unchanged backup only when damage is proven or the user asks.
   Evidence from outside the MCP can help the comparison but does not close a pending operation.
   A stuck call is no reason to `NETLOAD` another plugin or helper.

### After a crash of Civil 3D

Send no further drawing call. Keep the error text and the data of the last save and backup.
Every earlier `instanceId`, document and object reference is stale. Continue only after the user
has reopened the drawing (or the recovered file), with a fresh `status`, path, fingerprint and
`DBMOD`. Check what remains of the interrupted operation and do not replay it automatically.

### Common error codes

| Code | Outcome | Meaning and next step |
| --- | --- | --- |
| `CIVIL3D.CONNECTION_FAILED`, `CIVIL3D.CONNECTION_TIMEOUT` | `not_started` | No Civil 3D with the plugin answered. Ask the user to start Civil 3D and load the plugin. |
| `CIVIL3D.INSTANCE_SELECTION_REQUIRED` | `not_started` | Several instances and no `expectedDrawing`. Pass `expectedDrawing`, or `instanceId` for the bootstrap query. |
| `CIVIL3D.DRAWING_GUARD_REQUIRED` | `not_started` | A write was sent without `expectedDrawing`. |
| `CIVIL3D.DRAWING_MISMATCH` | `not_started` | Another drawing is active. Identify again; do not guess. |
| `CIVIL3D.DRAWING_NOT_CLEAN` | `not_started` | Unsaved changes, or a modified flag Civil 3D raised by itself (topic `civil`). Do not save them or drop the switch silently. |
| `CIVIL3D.DRAWING_READ_ONLY`, `CIVIL3D.SAVE_PATH_REQUIRED` | `not_started` | The file cannot be saved: open read-only, or never named. The user has to fix it. |
| `CIVIL3D.BACKUP_FAILED` | `not_started` | The copy could not be made or verified. Fix the folder; do not write without the copy. |
| `CIVIL3D.PLUGIN_UPDATE_REQUIRED` | `not_started` | Older plugin; see the `writing` topic. |
| `CIVIL3D.COMPILATION_ERROR` | `reported_error` | The script did not start. Fix it from the diagnostics; see the `csharp` topic. |
| `CIVIL3D.SANDBOX_VIOLATION` | `reported_error` | The script uses a refused type or member; the message names it and its line. Nothing ran. See the `csharp` topic. |
| `CIVIL3D.TRANSACTION_FAILED`, `CIVIL3D.COMMAND_FAILED` | `reported_error` | Check the receipt. A host failure can follow a commit. |
| `CIVIL3D.WRITE_REJECTED` | `reported_error` | A script refused the write before commit. See `rejection` details if present. |
| `CIVIL3D.COMMIT_UNCERTAIN` | `unknown` | Commit or undo was interrupted. Reconcile before any write. |
| `CIVIL3D.UNDO_REFUSED`, `CIVIL3D.UNDO_FAILED` | `not_started`, `reported_error` | The write is still in the drawing; the message says why. Correct it with a new write or ask the user. |
| `CIVIL3D.RESULT_SERIALIZATION_FAILED` | `reported_error` | The return value could not be turned into JSON, before the commit (`committed: false`); return simpler values. |
| `CIVIL3D.SAVE_FAILED` | `reported_error` | Committed in the open drawing, not saved. Do not repeat the change or close the drawing; resolve the save with the user. |

Base a retry on fresh evidence and check its result.

<!-- topic: csharp -->
## Writing C# for the scripts

### What a script is

Use a synchronous method body with `Document`, `CivilDoc`, `Database`, `Transaction`, `Editor`
and `return`. Common AutoCAD and Civil 3D namespaces are imported. No `await`.

To refuse a write before commit, `return RejectWrite("reason", new { handle });`.
Returning a plain object with `success = false` does not stop a commit.

With plugin feature `roadMath`, `Road.Stations(values).Locate(raw, tolerance)` gives
`Status`, nullable `Built`, `Before` and `After`. Preserve precision with `Road.StationKey(raw)`.

- Returnable: primitives, strings, `Guid`, dates and times, anonymous objects and classes or
  records declared in the script, arrays, lists and other sequences (LINQ included), tuples,
  `Dictionary<string, ...>`, `ObjectId`, `Handle`, `Point2d/3d`, `Vector2d/3d`, `Scale2d/3d`,
  `Extents2d/3d`.
  Enums come back as their names.
- Not returnable: `DBObject` instances (entities, Civil objects). Return their fields.
- Return `ImageFile(path)` for a PNG or JPEG plotted to `NewImagePath()` (up to 4 images,
  2 MB each). See `plot_view_image`.
- Inline limits are 1000 items per collection, depth 8, 40000 characters before metadata
  and about 10000 values in total. Check `truncated`. Summarize or page large results.
- For long tables `return SaveTable("name", rows);` gives `{file, rows, columns, sample, summary}`
  and a JSON Lines file on the Civil 3D computer. See `results` for `resultRef` and `fullResult`.
  With `resultFiles: false`, filter in C#.
- Refused before the script runs (`CIVIL3D.SANDBOX_VIOLATION`): starting processes, deleting
  files or folders, HTTP and sockets, loading assemblies, native calls, the registry, ending the
  process. A guard against accidents, not a security boundary.
- Also refused, because Civil 3D could keep the change: in a query every change of Civil 3D data
  (and `SampleLineGroup.GetSectionSources()`); in a query or preview a write in a transaction of
  its own or a file save; in any call `Transaction.Commit()` and a change to a Civil object
  opened `ForRead`. Open what you change `ForWrite`.
- A reply can carry `{"apiNotes": [...]}`: notes on members the script uses that crashed or
  misled earlier work (`source` `live`, `field` or `api`). They refuse nothing; read them before
  trusting the result or sending the call again.
- `{"recipeHint": ...}` names recipes for what your own script just did. Look at them before
  the next one.
- Names that exist twice have a default: `DBObject`, `Entity` and `ErrorStatus` are the AutoCAD
  types, `Surface` and `Section` the Civil 3D ones, `Exception` is `System.Exception`. Write the
  full name for the other one, and for other duplicated names such as `Table`. Write
  `Autodesk.Civil.DatabaseServices.Subassembly` in full: once a drawing with a corridor is open,
  the stock subassembly library adds a namespace `Subassembly` and the short name fails (CS0118).
- Other namespaces need a `using` line or a full name, for example
  `Autodesk.Civil.DatabaseServices.Styles`.

### Before sending new code

- Prefer a named recipe; otherwise adapt the nearest template, and write new code only when
  none fits. Use `view: "card"` on `get` or `search` for parameter types, defaults and
  row fields.
- For an API member you are not sure of, use `civil3d_skills` with `action: "api_lookup"`. It
  searches the loaded Civil 3D assemblies and runs nothing. Do not dump whole assemblies.
- A compile error (`CIVIL3D.COMPILATION_ERROR`) is reported before anything runs. Fix it from the
  diagnostics and send again.
- A checkout of this repository compiles a code body without Civil 3D, with the plugin's
  `await` rule and script guards:
  `dotnet run --project tests/skills/Civil3dMcp.SkillTests.csproj --configuration Release -- --code <file.cs> --as query`
  (or `preview`, `write`). Exit code 0 is a pass.
- A compile proves neither run-time behaviour nor geometry, and is no permission to write.

### Known API pitfalls

Checked against the Civil 3D 2025 assemblies:

| Symptom | Cause | Do this |
| --- | --- | --- |
| `SurfaceStyle` is not found | The type is in `Autodesk.Civil.DatabaseServices.Styles`. | Add the `using` line or write the full name. |
| `foreach` or LINQ does not compile on a surface collection | `SurfaceDefinitionBreaklines`, `SurfaceDefinitionDrawingObjects` and `Surface.Operations` (`SurfaceOperationCollection`) have no enumerator. | Loop with `.Count` and `[i]`. |
| `using var` at the top of a script does not compile | Top-level script code does not allow a `using` declaration. | Use `using (...) { }`, or put the declaration inside a block. |
| The `FINGERPRINTGUID` system variable cannot be read | The fingerprint is a database property. | Use `Database.FingerprintGuid`. |
| A returned Civil object is refused | `DBObject` instances are not returnable. | Return the fields you need. |

Reported from field use, not covered by this repository's tests; treat them as warnings:

- Reading `AppliedSubassembly.Parameters` where a parameter is overridden for a station range has
  crashed Civil 3D. Do not read such values through the API; ask the user or have them read it
  in the user interface.
- After a TIN surface is edited, vertex, edge and triangle objects kept from before are stale.
  Find them again from the new state; an equal index or XY position is not identity.
- Cloning objects from another database and moving the clones to another layer in the same
  transaction has failed with `eNoDatabase`. Use separate calls and read back in between.
- The COM and the .NET interfaces do not expose the same properties as writable; through COM, for
  example, a baseline region's start and end stations and computed point coordinates were
  read-only. Check with `api_lookup` that the setter exists before planning a write around it.
- A command queued with `SendStringToExecute` runs after the call, outside its checks. Loading a
  LISP file that way from an untrusted folder opened a security prompt that stopped every call
  until the user answered. Queue no load the user has not agreed to; `TRUSTEDPATHS` is theirs.

<!-- topic: civil -->
## Civil 3D behaviour that affects calls

Seen in live Civil 3D 2025 work. A point not proven by this repository's own tests says so.

### Project conventions

- Query `road_design_readiness` for the needed style families. Copy exact names.
  Use `list_cogo_points` with `view: "codes"` for raw survey descriptions.
  Verify units and local plot devices before checking a sheet.

### The modified flag

- `DBMOD` shows that the open drawing differs from its file, not that the user has unsaved work.
  Civil 3D raises it by itself: some time after a save while section views and other dynamic
  objects regenerate (about 30 seconds was seen), when opening a drawing synchronises data
  references, and after a layout switch, a plot or a screen capture.
- So after a saved write the plugin waits a second, reads `DBMOD` and saves again while it is 1,
  at most three times; `dbmodAfter` is the state after that. The receipt's `saveSettle` tells how
  it went: `clean`, `checks`, `extraSaves`, `dbmodAfterFirstSave`, and `stopped` when it gave up
  (`extraSaveLimitReached`, `extraSaveFailed`, `activeDrawingChanged`, `stepDidNotRun`). Only the
  written drawing is saved again. Re-marking that comes later (the 30 seconds above) is not covered.
- An IFC export (`IFCInfraExport`) writes into the drawing: property sets and a base point at
  first, some label blocks each time; `DBMOD` is 5 after it. The next write with `requireClean`
  is rightly refused. Export from a copy, or, if the drawing was clean before the export, save
  it with a call that changes nothing and has no `requireClean`.
- Compare `dbmodBefore` and `dbmodAfter` on the source. After switching back, a destination
  showed 0 in `status` and 1 by the first script statement. A 1 alone cannot identify the cause.
  Investigate with the user before saving, discarding changes or relaxing `requireClean`.

### Reads that can end Civil 3D

- `SampleLineGroup.GetSectionSources()` needs the group opened for write. On a group opened for
  read Civil 3D 2025 has closed with a fatal `eNotOpenForWrite`. `civil3d_query` refuses a script
  that calls it. Read the list in `civil3d_execute` with the group opened `ForWrite` and
  `preview: true`. Check `changes.rolledBack` and `dbmodAfter`.
- `IsHidden` of a point of a subassembly (`Subassembly.Points`) ended Civil 3D the same way and is
  refused the same way. `IsEditable` of a profile and `Feature.IsEditableFeature(id)` ended it with an
  access violation, also with the profile open for write, and are refused in every call;
  `IsReferenceObject` tells whether the profile is a data reference. Do not read all
  properties of a Civil object in a loop through reflection: the refusals cannot see that.
- Not refused, but each ended Civil 3D with an old drawing: a property of
  `GetDisplayStylePlan(ProfileViewDisplayStyleType.GridAtHGP)` of a profile view style, and
  `Block.BlockName.Value` of a label style's block component. Leave them out of a loop over all styles.
- A loop over the triangles of a TIN surface that has none ends it too. A script that takes
  `GetTriangles()` must read their `Count` first, or it is refused.
- `QTOUtility.GenerateXMLReport` ends it every time and is refused; use `material_quantity_report`.

### Data shortcuts

- The .NET API creates and repairs references (`DataShortcuts.CreateReference`,
  `RepairBrokenDRef`) but cannot synchronise an existing reference with its source. The user
  synchronises in the user interface, or opening the drawing does it. Ask the user.
- A reference that stayed out of date across synchronising and reopening was fixed in field use
  only by deleting it and creating it again, in small steps with a save in between. The cause
  is not known.
- Another Civil 3D instance refreshing a data shortcut can block a save of its source drawing.
  `eFileAccessErr` can also occur on a generated local drawing without a known external writer.
  For `CIVIL3D.SAVE_FAILED`, check `receipt.committed`, `receipt.saved` and `dbmodAfter`.
  Keep the drawing open and do not replay the write. Inspect the Civil command history for
  object errors as well as file access. Arrange a separate save of the existing change
  with the user and verify the resulting DWG independently.
- After a published object is renamed, the shortcut file of the old name can stay in the
  project's shortcuts folder and point to another object, and two files with the same key make
  creating a reference fail. Check the folder before creating references in such a project.

### Long operations

- Deleting and recreating data references, rebuilding a large corridor and resampling every
  sample line group take long. Several of them in one call froze Civil 3D twice in field use
  (not reproduced); one per call with a save in between did not. Send them as separate calls,
  set `timeoutSeconds` in advance and read the state back between them.

### Section views and profiles

- Section views created through the API (a view group or single views) do not show the labels
  that the code set style draws on a corridor section (for example point labels set to land in
  the bottom bands), while a view placed with the Civil 3D dialog does. Seen live in Civil 3D
  2025: both create the same objects with the same readable properties, and re-applying the
  code set style, REGENALL or updating the layout does not add them. `SectionCorridorPointLabelGroup`
  adds separate labels, not these. When such labels matter, the user places those views with
  the dialog.
- The .NET API has no call that projects objects into section views; `SectionView` only lists
  existing projection labels. The user runs the Civil 3D command for projecting objects to
  multiple section views, or the script draws static objects.
- A parabolic vertical curve set by its length keeps the length when a tangent moves, so its
  radius changes. For a fixed radius use a K-value method of `ProfileEntityCollection`, such as
  `AddFreeSymmetricParabolaByPVIAndK` (radius in metres = 100 x K with grades in percent).
  Rounding K can make a short curve shorter than a required minimum; check the length.

<!-- topic: corridors -->
## Corridor work

Seen in live Civil 3D 2025 work. "Reported" marks a point seen in project work and not reproduced
by this repository's own tests.

### Reading

- Discover project labels with `corridor_code_inventory`. Point, link and shape
  codes can share a name. Check surface inputs and built geometry by region,
  side and part. Keep `exactCodes: true` for follow-up measurements. Supply
  `overlapLinkCodes` to check overlaps. `code_set_style_inventory` shows display
  rules, which do not prove use.
- One code can sit on several links of a section, for example a top surface in pieces. Take an
  edge from every point carrying the code in that section, not from the end of the first link
  (reported: a wrong pavement edge). `road_section` collects every coded point and link.
- Read region targets (`GetTargets()`) in the open drawing. With `drawingFile` Civil 3D answers
  empty lists, also for regions that have targets; the recipes then say that the targets are
  unknown. A disk copy still serves to compare built points and surfaces.
- Reported: a corridor surface read in the same call as `Corridor.Rebuild()` still showed the
  old state. Read surfaces in the next call.

### Targets and subassemblies

- Before a change after which a corridor is built again, check that Civil 3D finds the files of its
  subassemblies: `missingSubassemblyFiles` in `corridor_summary`, in own code `Subassembly.Status`
  (`FileNotFound`). Subassembly Composer packages can lie on a network drive. Without its file a
  subassembly has no points along the whole baseline after such a rebuild, without an error, and
  the corridor is marked up to date; its targets are not listed at all. A profile edit does it too
  when the corridor is rebuilt automatically. The recipes refuse; do not get around that with own
  code. The user makes the files reachable and opens the drawing again.
- `corridor_section_check` finds sections built so earlier (`subassembliesWithoutGeometry`);
  `rebuild_corridors` with `buildAnew` repairs them once the file is found.
- After a profile was swapped and the corridor rebuilt, target mappings have come back empty,
  and 3D polylines are not taken as targets by themselves. After such a change
  run `corridor_target_audit` and compare the targets with the state before. Assign them with
  `set_corridor_region_targets`; it reads every other slot of the region back.
- A moved target line changes the corridor only after a rebuild, and a rebuild can skip it: after
  a script moved a 3D polyline the corridor stayed marked up to date and kept its old heights.
  `rebuild_corridors` with `rereadTargets` builds such regions anew. `corridor_elevation_check`
  and `corridor_offset_check` compare the built edge with the target as it is now.
- Reported: `Assembly.AddSubassembly` does not re-attach an existing subassembly. After copying,
  check the new object, its attachment point and the rebuilt result separately.
- Find a subassembly parameter by `KeyName`, not by `DisplayName`, which follows the language of
  the installation. Check `ValueType` and that the parameter is an `AppliedSubassemblyParam<T>` of
  that type before setting `Value`.

### Changing baselines and regions

- Remove baselines one at a time, each found by name in the collection as it is now. Reported:
  removing the items of a list made beforehand removed the wrong one. Read back the names.
- New regions go to the end of the baseline's region list. Reported: a region added between
  existing ones by station, or a boundary overlapping its neighbour by about 1e-11, made the
  region dialog report an error, and Civil 3D later crashed. Removing the later regions and
  adding them again in order fixed it. Add regions in station order and copy a shared
  boundary from the neighbour's exact value (`startRaw`, `endRaw`). Then run
  `corridor_region_inventory` and check its findings: `REGION_ORDER`, `INEXACT_BOUNDARY`,
  `ZERO_LENGTH_REGION` (a leftover of 0.0005 is accepted) and `DUPLICATE_BASELINE`.
- A new corridor has no sections until `Rebuild()`; call it in the script that creates it.
- `saveWarning` in a receipt, or a save that "was not tried", names a corridor that nobody can read
  any more; no save works. Do not erase it: after a failed save that took its alignment, profile
  and sample lines too. Let the user close without saving and open again. The same goes for a save
  that stopped at an "error writing/closing file" window.
- A script that changes a profile and then calls `Rebuild()` built a corridor made in the same
  session with the old heights, without an error. Rebuild it in the next call.
- After a write that builds a corridor or edits its profile, Civil 3D itself rebuilds corridors
  with `RebuildAutomatic`; in a large model .NET's garbage collection crashed it there. A plugin
  with the feature `collectionHold` holds that off. With an older one, or after a receipt with
  `garbageCollectionHeld: false`, tell the user before writing to one.
- Reported: editing regions or targets, rebuilding and saving in one call came before fatal
  errors; one step and one corridor per call, each saved, stopped them.
- After undoing a corridor write read `isOutOfDate` in `corridor_summary` and rebuild when true:
  after a changed region end the last sections stayed missing.
- Set the section spacing with `set_corridor_region_frequency`. Do not preview a script that sets
  a mid-ordinate distance (`MODAlongCurves`): the value stayed in the open drawing afterwards. A
  corridor made in this session can show another curve rule than its file holds; set it once.
- Edit or rewrite a design profile with `edit_design_profile_pvis`: one transaction, and the
  profile object, its labels and corridors stay. Reported: changing it point by point in separate
  transactions left many open readers (`eAtMaxReaders`).

### Add-ins and crashes

- Reported: with the Grading Optimization add-in loaded, writes touching several hundred corridor
  objects led to `eAtMaxReaders`, a failed save and a fatal error; without it similar writes ran.
  Before such a write run `loaded_addins` and tell the user what it flags.

<!-- topic: results -->
## Reading a snapshot without another drawing call

Use `civil3d_skills` with `action: "result"` and the exact `resultRef` returned by
`SaveTable` or `fullResult`. No file path or drawing command is needed. The reference
names the original Civil session. For example, to get two columns at selected stations:

```json
{
  "action": "result",
  "resultRef": "<from the original reply>",
  "slice": {
    "offset": 0,
    "select": ["stationKey", "elevation"],
    "where": { "stationKey": { "min": 100, "max": 150 }, "side": "right" }
  },
  "limit": 20
}
```

- Omit `slice` for the first page. For an object with lists, `slice.collection` is the
  exact top-level list name (default `rows`). Omit it for a table or root array.
- `select` returns positional rows with column names. Use dotted fields, a zero-based
  array index, a named table column or `$` for the row. For a literal dotted key,
  use the advertised `[a.b]` form instead of the nested path `a.b`. Missing fields are null and
  counted in `missingSelectedValues`.
- `where` combines exact case-sensitive values or inclusive numeric ranges. For list
  fields, any matching member counts. A range can match an invariant numeric string
  such as a station key. Missing fields do not match, including a test for null.
- `limit` is 1..200. Pass `nextOffset` as `slice.offset` with the same filters. It is
  an original row position. `indices` are the original positions of filtered rows.
  `totalRows` counts stored rows before filtering. The size limit can shorten a page.
- Read `snapshot` for the source drawing, storage, call type and time. `truncated`
  reports cuts in the stored data, `nonFinite` counts non-finite values. Recipe limits
  and missing observations in the original reply still apply.
- A snapshot can precede commit, save, rollback or rebuild. Verify later changes by a
  fresh query. The original process keeps at most 128 references for up to one hour.
  A changed or missing file, or an expired reference, returns `CIVIL3D.RESULT_UNAVAILABLE`.
  Never repeat a write to recover a missing result.

To check a changed lane and adjacent controls, run `road_section` with
`view: "archive"` twice with the same inputs, before and after the edit and
rebuild. Use the later `archive.resultRef` as `resultRef` and the earlier
one as `slice.compareTo`. Use the same drawing and Civil session. Optional
`slice.distanceTolerance` (drawing units) and `slice.slopeTolerancePoints`
(percentage points) default to zero. Read `snapshot.comparison` for coverage,
changes, missing evidence and crossings of the requested design tolerance.
Distance includes each endpoint's XY shift, offset, elevation and strip width.
`movedInPlan` counts sides where an endpoint moved in XY beyond tolerance.
Inspect `delta.innerShift` and `delta.outerShift`. Invalid or missing corridor
references leave changes unresolved. Check `road_context` for `corridor.outOfDate`
and whether both the baseline and region participate in rebuilds. Excluded
regions yield `rebuildDisabled` rather than a verified comparison. Re-capture
both measurements after upgrading from the earlier v2 archive format.
By default the comparison shows changed, unresolved and still-outside rows.
Supply `where` to replace this filter, e.g. `{"changed":false}` for controls.
Offsets refer to the union of both observation pages. Inspect `beforeIndex`
and `afterIndex` for original request numbers. This checks only the observed
section geometry. Recheck target assignments separately with `road_context`.
