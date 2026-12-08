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

1. Before the first drawing call, call `civil3d_skills` with `action: "status"`. It runs no command
   in Civil 3D and lists every running instance: `instanceId`, plugin build, the full path and
   `fingerprintGuid` of its active drawing, and whether an operation is running. Do not send a
   drawing call behind a running operation.
2. Identify the target drawing by full path and fingerprint and pass both as `expectedDrawing` on
   every later call. A window title or "the one I opened" is not an identification.
3. Read with `civil3d_query`. Reading needs no save and no backup. Keep queries bounded and say so
   when a result was truncated.
4. Prefer a catalog skill: `civil3d_skills` `search`, then `get` with `view: "card"`; first read
   the task guide its `guides` names. When `run_by_name` is true, run it with `skill` and `params`
   instead of sending code.
5. Write with one `civil3d_execute` call that carries its own checks: `expectedDrawing`,
   `requireClean: true`, `backup: true`, `saveDrawing: true` when the change should reach the file,
   and a one-line `description`. The script must not save by itself (`Database.SaveAs`, `QSAVE`).
   Send a large or unfamiliar change with `preview: true` first.
6. Read the `receipt` in the reply (`committed`, `saved`, `dbmodAfter`, `backupPath`, `changes`),
   then read the changed objects back with a separate query.
7. On an error read `outcome`: `not_started` means nothing ran, `reported_error` means the
   operation ended and the receipt says whether the change went in, `unknown` means stop. Never
   resend a write whose outcome is unknown.

Details: `civil3d_skills` with `action: "guide"` and a `topic`:

- `drawing`: identifying the target drawing, and reading.
- `writing`: read before the first write. Switches, receipt, several drawings.
- `errors`: read after any error, timeout or crash.
- `csharp`: read before sending new C#. Compile check and known API pitfalls.
- `civil`: Civil 3D behaviour: modified flag, data shortcuts, sections, profiles.

<!-- topic: drawing -->
## Target drawing and reading

### Identifying the target drawing

- `civil3d_skills` with `action: "status"` gives, for each running instance, `activeDrawing` with
  `databaseFilename` (full path) and `fingerprintGuid`, `buildMatchesServer` (`pluginBuild` when
  it does not match), `operationInProgress` and `queueDepth`. It runs no command in Civil 3D, so
  it does not disturb an instance somebody else is working in.
- `activeDrawing` also carries `dbmod` (0 means no unsaved change, so `requireClean` will pass) and
  `activeCommand` (the command or prompt holding the command line, `null` when none). Both are as
  of `observedAtUtc`, not live, and `null` when the plugin does not report them (older build).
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
- When the work needs another drawing active, switch with the skill `switch_drawing`, a
  `civil3d_execute` call. It changes what the person at the computer sees, so say so first. After
  the call it brings an open drawing to the front or opens the file, read-only unless
  `openReadOnly: false`; it never closes one. The receipt's `drawingSwitch` says what happened
  (`done`, `opened`, `error`, `activeDrawing`). Identify again before the next call. A script must
  not open, close or activate a document itself (`DocumentManager.Open`, `MdiActiveDocument`).

### Reading

- A read needs no saved state, no `DBMOD` check and no backup. The query transaction is never
  committed. `civil3d_query` still runs the code it is given, so send only code meant to read.
- Bound each query: name the objects or the area, the fields, and a maximum count; page through
  long lists. Process large geometry inside the script and return the summary. Count and
  summarize first, then list what the task needs, rounded, without text drawings: a
  40000-character reply costs 25000 to 35000 tokens and stays in the conversation.
- A result is kept below 40000 characters. A collection keeps at most 1000 items, and a result
  that is still too long loses the end of its largest lists, then of long texts. The reply is
  then wrapped as `{result, truncated: [{path, returned, total}]}`, with `reason: "size"` on a
  cut made for size. NaN and Infinity come back as `null` with
  `{result, nonFinite: {count, paths}}`. Say so when you report such a result; a capped list was
  not fully checked. When the reply names `fullResult.file`, read the rest there (topic
  `csharp`); otherwise ask with a narrower query: a name, a station range, `Skip` and `Take`.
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
| `description` | One line about the change. Shown on the Civil 3D command line and kept in the write journal. |
| `timeoutSeconds` | Script time limit, 1 to 1800 seconds, default 120. Set it in advance for a known long operation. |
| `idempotencyKey` | Optional. See the `errors` topic. |

Rules for the script:

- It must not save: no `Database.SaveAs`, no queued `QSAVE`. Use `saveDrawing: true`.
- `WBLOCK`, `-WBLOCK` and `Database.Wblock()` are not backups.
- It runs on the main thread inside the provided `Transaction`, which the call commits. Do not
  start parallel work or send two writes at once.
- Check the postcondition inside the script and throw when it does not hold. The transaction is
  then rolled back, so a successful reply never hides a half-made change.
- Split a risky change with several steps (clone, move to another layer, delete) into small
  separate calls and read the state back between them.

In a series of writes to one drawing, request the backup on the first call only. After a new
copy the plugin removes its older copies of that drawing in that folder, except the last days'
and each older day's first (`backupThinning`); an earlier `backupPath` can be gone. Do not add
copies by hand. `requireClean` can stay on a later call only when the previous call also saved.
Civil 3D can mark a saved drawing modified by itself (topic `civil`).

### Several drawings

A call acts on the drawing that is active in the selected Civil 3D instance. The switches, the
save and the receipt cover that drawing only. To change several drawings, identify all of them
first, then send one call per drawing, one after another, each with its own `expectedDrawing`,
backup and save inputs. Stop the series when one call fails or its outcome is unknown, and report
per drawing which ones were changed and saved.

### Receipt and readback

Every write that reached the drawing returns a receipt as a second text block,
`{"receipt": {...}}`, failed and refused ones too, also in `structuredContent.receipt`.
Fields: `dbmodBefore`, `dbmodAfter`, `preview`, `committed`, `saved`, `fileLastWriteUtc`,
`backupPath`, `changes`, `saveSettle`. Fields that do not apply are left out (`preview` only when
true, `saveSettle` only after an extra save or stop), and `drawing` (`databaseFilename`,
`fingerprintGuid`) when it is the `expectedDrawing`.

- `committed` says whether the change is in the open drawing, `saved` whether this call wrote the
  file. Take the save state (`saved: true`, `dbmodAfter: 0`) and the backup location from the
  receipt, not from a separate `DBMOD` query.
- After a failed save the receipt shows `committed: true`, `saved: false`: the change is in the
  open drawing and not in the file.
- `changes` is what the write did, read back from the drawing and not taken from the script:
  `added`, `modified` and `erased`, each with `count`, `byType` and the first `items`
  (`type`, `handle`, `name`, `layer`; `more` counts the rest). `containers` counts tables,
  dictionaries, layout blocks and draw order lists apart. `complete: false` comes with a `note`
  on what can be missing. An unexpected type or count is a reason to stop, also after a script
  that reported success. After a failed script `changes` has no list, only `rolledBack`.
- A preview has `preview: true`, `committed: false` and `rolledBack` in `changes`. On
  `rolledBack: false` objects stayed behind: stop and tell the user. A preview shows what the
  script does, not what Civil 3D updates by itself once a change is kept. A clean drawing stays
  clean after it (`dbmodAfter: 0`), so the real call can keep `requireClean` and `backup`.
- Each write and each preview is one Undo step in Civil 3D; a query adds none.
- The receipt and a clean state do not prove that the geometry is right. Read the result back
  with a targeted query: the requested objects, their values and extents. If not possible,
  report the check as missing.
- To check the saved file itself rather than the open drawing, run the skill
  `saved_drawing_readback` with the handles from the receipt.
- Do not automatically repeat a readback method that hung before.

### Older plugin

`CIVIL3D.PLUGIN_UPDATE_REQUIRED` (`not_started`) means the running plugin predates an input of
the call; the message names it. Tell the user; do not drop the input. Until the plugin
is updated, replace `requireClean` and `backup` by hand: a read-only query of
`Application.GetSystemVariable("DBMOD")` before the write, a file copy checked by size before
the first write, and a `DBMOD` check after the save. Do not write when the file is locked or
the copy is unverified. Nothing replaces `preview`: never send the write as a trial.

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

- `CIVIL3D.TIMEOUT` is the plugin's own script limit (120 s, or `timeoutSeconds`). It is raised
  before any commit, so it is `reported_error` and the drawing is unchanged. The same call may be
  sent again with a larger `timeoutSeconds`, unless the user asked for a single attempt.
- `CIVIL3D.COMMAND_TIMEOUT` (the server stopped waiting), a connection lost after sending
  (`CIVIL3D.TRANSPORT_ERROR`), a reply too large to return (`CIVIL3D.RESPONSE_TOO_LARGE`) and
  `CIVIL3D.CANCELLED` after sending are `unknown`: the operation may still be running or may have
  committed. The MCP client's own tool-call timeout gives no error object at all; treat it the
  same way.
- `CIVIL3D.COMMAND_CONTEXT_TIMEOUT`: Civil 3D did not start the command within 15 seconds and
  nothing ran. It was busy: a command, a dialog, a data shortcut sync, or just after a save. Ask
  the user to press Esc or click into the drawing, then send it again.

### Uncertain outcome

1. Stop: no write, no save, no retry. A timeout, a responsive Civil 3D window or the Esc key
   proves neither a rollback nor a completion.
2. Call `civil3d_skills` with `action: "status"`. It works outside the drawing execution queue
   and shows whether an operation is still running (`operationInProgress`, `queueDepth`). Do not
   queue drawing calls behind it. If the action is unavailable, say so; do not replace it with a
   new C# call. If it keeps showing a running operation while Civil 3D is idle, the user can
   type `C3DMCPRESET` there. It releases an operation whose script has ended, never a running
   one; that call ends with `CIVIL3D.COMMAND_FAILED` (`reported_error`).
3. Once the operation has ended, the write journal on the computer that runs Civil 3D
   (`%LOCALAPPDATA%\Civil3dMcpRoslyn\journal\<year>-<month>.jsonl`) has one line per write
   request with `timeUtc`, `description`, `ok`, `errorCode`, `committed`, `saved` and
   `backupPath`. Reading it is not a drawing call. Ask the user for it if you cannot read files
   on that computer.
4. Identify the drawing again and compare the real objects and the saved state with what the
   write intended. Only then decide whether anything has to be sent again.
5. An `idempotencyKey` (1 to 128 letters, digits, `.`, `_`, `:`, `-`) makes the plugin refuse the
   same write twice within one Civil 3D session: `CIVIL3D.IDEMPOTENCY_COMPLETED`,
   `CIVIL3D.IDEMPOTENCY_IN_PROGRESS` or `CIVIL3D.IDEMPOTENCY_CONFLICT`, all `not_started`. It
   keeps no result and does not survive a restart, so it does not replace step 4.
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
| `CIVIL3D.TRANSACTION_FAILED` | `reported_error` | The script threw or the commit failed; the change was rolled back (`committed: false` in the receipt). |
| `CIVIL3D.RESULT_SERIALIZATION_FAILED` | `reported_error` | The return value could not be turned into JSON, before the commit (`committed: false`); return simpler values. |
| `CIVIL3D.SAVE_FAILED` | `reported_error` | Committed in the open drawing, not saved. Do not repeat the change or close the drawing; resolve the save with the user. |

For a fix, change one thing with a stated reason and a checkable result. Do not send the same
failed idea again in another wrapping without new evidence.

<!-- topic: csharp -->
## Writing C# for the scripts

### What a script is

A script is a method body. It has the variables `Document`, `CivilDoc`, `Database`, `Transaction`
and `Editor`, and returns its result with `return`. The common AutoCAD and Civil 3D namespaces
are imported. Keep it synchronous: a script that uses `await` is rejected.

- Returnable: primitives, strings, `Guid`, dates and times, anonymous objects and classes or
  records declared in the script, arrays, lists and other sequences (LINQ included), tuples,
  `Dictionary<string, ...>`, `ObjectId`, `Handle`, `Point2d/3d`, `Vector2d/3d`, `Extents2d/3d`.
  Enums come back as their names.
- Not returnable: `DBObject` instances (entities, Civil objects). Return their fields.
- A picture: return `ImageFile(path)` for a PNG or JPEG file the script wrote, for example a
  plot to `NewImagePath()`. It arrives as an image next to the result; at most 4 per result,
  2 MB each. The skill `plot_view_image` does this for a view or a sheet.
- Limits: 1000 items per collection, depth 8, 40000 characters and about 10000 values in total.
  Past them lists are cut and reported under `truncated`. Do not work around them; summarize or
  page instead.
- More than 50 rows: `return SaveTable("name", rows);` writes them to a JSON Lines file on the
  Civil 3D computer, one row per line, and returns `{file, rows, columns, sample, summary}`
  (count, empty, min, max, distinct per column). Search or read only the lines you need from
  `file`. A result cut for size names a file with all of it: `fullResult: {file, characters}`.
  With `resultFiles: false` in `status`, or if you cannot read local files, filter in the script.
- Refused before the script runs (`CIVIL3D.SANDBOX_VIOLATION`): starting processes, deleting
  files or folders, HTTP and sockets, loading assemblies, native calls, the registry, ending the
  process. The check reads what the compiler resolved, so a comment or a similar name is not
  refused. It is a guard rail against accidents, not a security boundary.
- Refused in `civil3d_query` only: `SampleLineGroup.GetSectionSources()`, which needs write
  access (topic `civil`).
- A reply can carry `{"apiNotes": [...]}`: notes on members the script uses that crashed or
  misled earlier work (`source` `live`, `field` or `api`). They refuse nothing; read them before
  trusting the result or sending the call again.
- Names that exist twice have a default: `DBObject`, `Entity` and `ErrorStatus` are the AutoCAD
  types, `Surface` and `Section` the Civil 3D ones, `Exception` is `System.Exception`. Write the
  full name for the other one, and for other duplicated names such as `Table`. Write
  `Autodesk.Civil.DatabaseServices.Subassembly` in full: once a drawing with a corridor is open,
  the stock subassembly library adds a namespace `Subassembly` and the short name fails (CS0118).
- Other namespaces need a `using` line or a full name, for example
  `Autodesk.Civil.DatabaseServices.Styles`.

### Before sending new code

- Prefer a catalog skill to new code. An unchanged skill needs no extra check; `get` with
  `view: "card"` lists its parameters with type, default and row fields.
- For an API member you are not sure of, use `civil3d_skills` with `action: "api_lookup"`. It
  searches the public metadata of the loaded Civil 3D assemblies and runs nothing. Do not dump
  whole assemblies or objects.
- A compile error (`CIVIL3D.COMPILATION_ERROR`) is reported before anything runs, for a write
  as well. Fix it from the diagnostics and send again.
- A development checkout of this repository can compile a code body without Civil 3D:
  `dotnet run --project tests/skills/Civil3dMcp.SkillTests.csproj --configuration Release -- --code <file.cs>`.
  It compiles the body as the plugin does (own `using` lines, declared classes, the default names)
  and applies the `await` rule and the script guard. Success is exit code 0 together with the
  line `... compilation passed: <file>`; without `--code` the command checks the catalog skills,
  not your code. It needs the Autodesk reference assemblies and is not part of an installed
  server.
- A successful compile proves neither run-time behaviour nor geometry, and it is not a
  permission to write.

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

<!-- topic: civil -->
## Civil 3D behaviour that affects calls

Seen in live Civil 3D 2025 work. A point not proven by this repository's own tests says so.

### The modified flag

- `DBMOD` shows that the open drawing differs from its file, not that the user has unsaved work.
  Civil 3D raises it by itself: some time after a save while section views and other dynamic
  objects regenerate (about 30 seconds was seen), when opening a drawing synchronises data
  references, and after a layout switch, a plot or a screen capture. Right after a save it can
  still update dependents (profile views, corridors); a second save then clears it.
- So after a saved write the plugin waits a second, reads `DBMOD` and saves again while it is 1,
  at most three times; `dbmodAfter` is the state after that. The receipt's `saveSettle` tells how
  it went: `clean`, `checks`, `extraSaves`, `dbmodAfterFirstSave`, and `stopped` when it gave up
  (`extraSaveLimitReached`, `extraSaveFailed`, `activeDrawingChanged`, `stepDidNotRun`). Only the
  written drawing is saved again. Re-marking that comes later (the 30 seconds above) is not covered.
- Compare `dbmodBefore` and `dbmodAfter` in the receipt; do not infer user edits from a 1 alone.
  When `requireClean` refuses a drawing the user says has no unsaved work, ask the user to save
  it. Do not save it from a script, and do not drop the switch without telling the user.

### Section sources

- `SampleLineGroup.GetSectionSources()` needs the group opened for write. On a group opened for
  read Civil 3D 2025 has closed with a fatal `eNotOpenForWrite`, repeatedly after a corridor was
  added to or removed from the drawing. `civil3d_query` refuses a script that calls it. Read the
  list in `civil3d_execute` with the group opened `ForWrite`; with `preview: true` nothing is
  kept.

### Data shortcuts

- The .NET API creates and repairs references (`DataShortcuts.CreateReference`,
  `RepairBrokenDRef`) but cannot synchronise an existing reference with its source. The user
  synchronises in the user interface, or opening the drawing does it. Ask the user.
- A reference that stayed out of date across synchronising and reopening was fixed in field use
  only by deleting it and creating it again, in small steps with a save in between. The cause
  is not known.
- While another Civil 3D instance refreshes data shortcuts from a source drawing, that drawing
  cannot be saved, not even by the user: the save ends with `eFileAccessErr`
  (`CIVIL3D.SAVE_FAILED`) and the change is only in the open drawing. Do not close the drawing
  and do not repeat the change; ask the user to save once the other instance is done.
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

### Corridors

- After a profile was swapped and the corridor rebuilt, target mappings have come back empty
  (64 at once), and 3D polylines are not taken as targets by themselves. After such a change
  run `corridor_target_audit` and compare the targets with the state before.
- Reported from field use: `Assembly.AddSubassembly` does not re-attach an existing
  subassembly. After copying, check the new object, its attachment point and the rebuilt result
  separately.
- Find a subassembly parameter by `KeyName`, not by `DisplayName`, which follows the language of
  the installation. Check `ValueType` and that the parameter is an `AppliedSubassemblyParam<T>` of
  that type before setting `Value`.
