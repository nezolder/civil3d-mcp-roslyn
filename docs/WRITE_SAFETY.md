# Writes: safety inputs, receipt, backup copies, preview, journal

What `civil3d_execute` does around a write. When to use each input, and what to do with the receipt
and the journal after an error, is in the [usage guide](USAGE.md) (topics `writing` and `errors`).

## Committing and saving

Committing the `civil3d_execute` transaction changes the open drawing but does not by itself write the DWG file to disk. A write must name its target as `expectedDrawing` (full `Database.Filename` and `FingerprintGuid`); the plugin checks that identity immediately before Civil API access. `saveDrawing: true` also saves the completed change. How the target is identified and in which order a write is sent is in the [usage guide](USAGE.md). The plugin saves only after the script transaction and document lock are closed; scripts must not call `Database.SaveAs` or queue `QSAVE` themselves. The save request uses a separate 10-minute default timeout and is never retried automatically. A drawing that is open read-only is refused with `CIVIL3D.DRAWING_READ_ONLY` (`outcome: "not_started"`) before the script runs, instead of committing the change in memory and failing only at the save.

## Safety inputs

`civil3d_execute` can do the checks around a write itself, so the assistant does not need separate calls for them.

| Input | Effect |
|-------|--------|
| `requireClean: true` | Runs only when the drawing has no unsaved content. Otherwise nothing runs: `CIVIL3D.DRAWING_NOT_CLEAN`, `outcome: "not_started"`. A zoom or a pan in model space ([below](#what-counts-as-unsaved)) is not content. |
| `backup: true` | Copies the saved DWG file to a time-stamped copy before the script runs, for example `Plan.20261111-103000.dwg`. The copy is verified by size, and an existing file is never overwritten. If it cannot be made, nothing runs (`CIVIL3D.BACKUP_FAILED`); an unnamed drawing is refused with `CIVIL3D.SAVE_PATH_REQUIRED`. Because the copy shows the last saved state, `backup` also asks for a clean drawing unless `requireClean: false` is set explicitly. |
| `backupDirectory` | Absolute folder for that copy. Default: `CIVIL3D_MCP_BACKUP_DIR` of the Civil 3D process, else `%LOCALAPPDATA%\Civil3dMcpRoslyn\backups`. The plugin thins its own copies, see [backup copies](#backup-copies-reuse-and-thinning). |
| `description` | One line about the change. It is shown on the Civil 3D command line as `[Civil 3D MCP] …` before the script runs, and kept in the journal. |
| `preview: true` | Runs the script with write access and then abandons its transaction: nothing is committed, saved or backed up, and an `idempotencyKey` is not used up. The other inputs stay as the real call will have them, and their checks (target drawing, clean state, a file that can be saved) still run, so a preview also shows that the real call would be refused. The receipt lists what the script would change. Needs a plugin with the feature `preview`; the server never sends a preview to an older plugin, which would commit it. |
| `changeItems` | How many objects the receipt's change list names in each group, 0 to 100, default 10. With 0 only the counts by type remain. |

A plugin from before these inputs would ignore them silently. The server therefore asks the plugin for its feature list first and refuses with `CIVIL3D.PLUGIN_UPDATE_REQUIRED` (`not_started`) when `requireClean`, `backup` or `backupDirectory` cannot be honoured.

### What counts as unsaved

AutoCAD keeps what has changed since the last save in `DBMOD`, a sum of bits: 1 objects, 2 symbol tables, 4 variables kept in the drawing, 8 window, 16 view, 32 fields. A zoom or a pan on the Model tab sets 16 alone: the file then lacks nothing but the way the drawing was looked at, so the plugin lets a write through. Every other value but 0 is refused, also one it does not know or cannot read.

On a sheet 16 is refused too. A zoom or a pan inside an unlocked viewport changes its scale or place, which is content, and `DBMOD` says no more than 16 (24 back on the sheet) about it. A window change (8) is refused on every tab, because a change of the tab sets it, and what was done on the sheet before may be behind it. To go on, save the drawing.

The plugin reads `DBMOD` and the tab itself in the command that runs the write, so an earlier `status` never lets a write through, and `dbmodBefore` in the receipt (with `dbmodBeforeMeaning`, for example `view`) and in the journal shows the value the write started with. The save after such a write keeps the current view in the file.

A plugin build from before 2026-12-29 refuses 16 in model space as well; nothing has to be checked for it.

## Receipt

Every write that reached the drawing returns a **receipt** next to its result. The result stays alone in the first text block; the receipt is a second text block:

```json
{"receipt": {
  "dbmodBefore": 0, "dbmodAfter": 1, "committed": true, "saved": true,
  "fileLastWriteUtc": "2026-11-11T09:30:00.0000000+00:00",
  "backupPath": "C:\\Users\\me\\AppData\\Local\\Civil3dMcpRoslyn\\backups\\Plan.20261111-103000.dwg",
  "changes": {
    "added": {"count": 3, "byType": {"Polyline": 2, "Alignment": 1},
      "items": [{"type": "Alignment", "handle": "2F3A", "name": "Axis-1", "layer": "C-ROAD"}, …]},
    "modified": {"count": 1, "byType": {"Profile": 1}, "items": [{"type": "Profile", "handle": "1C02", "name": "FG"}]},
    "erased": {"count": 0},
    "containers": {"BlockTableRecord": 1, "DBDictionary": 2},
    "complete": true}}}
```

`committed` says whether the change is in the open drawing, `saved` whether this call wrote the file, and `fileLastWriteUtc` describes the file on disk after the call. A refused or failed write that reached the drawing carries the same block (and `structuredContent.receipt`), so a failed save is visibly a committed, unsaved change. Queries have no receipt.

For `switch_drawing` the transaction belongs to the **source drawing**.
Its `dbmodAfter`, change list and save flags are recorded before the
destination becomes active. Match `drawingSwitch.activeDrawing` by path
and fingerprint in the same instance's `status`. Even a new status request
can return a cached observation. In the [live trace](validation/live-smoke-20428f9-2026-12-13.md),
the destination showed `dbmod=0` in status and 1 by the next script's
first statement. For edits that depend on a clean drawing, `requireClean`
checks DBMOD in the write command before locking the document. Resolve
unexpected changes before saving or closing.

Catalogue writes use `return RejectWrite(reason, details)` for a failed precondition. With plugin
feature `rejectWrite` this returns `CIVIL3D.WRITE_REJECTED` and aborts the transaction, including
in a preview. The journal records the error code. Optional diagnostic values travel only in the
reply. A valid operation that has nothing to change can still succeed. The host does not interpret
field names in ordinary return values. See [return values](SCRIPTING.md#return-values).

The server passes the receipt on in a compact form, because every reply stays in the assistant's context for the rest of a session: fields without a value are left out (no `backupPath` without a copy), `preview` and `backupReused` appear only when true, `saveSettle` only when the drawing needed an extra save or the step stopped, and the file size is dropped. The `drawing` block (`databaseFilename`, `fingerprintGuid`) appears only when the written drawing is not the call's `expectedDrawing`, which the plugin has already checked before the script ran. The write journal on the Civil 3D computer keeps the plugin's full record.

### What Civil 3D builds after a write

After a write Civil 3D itself rebuilds the corridors that are set to rebuild automatically. In a large model it
crashed or hung there in 7 of 26 writes, and in none of 64 with the garbage collection of .NET held during that
rebuild ([record](validation/daily-work-recipes-6563254-2026-12-25.md)). The same crash was reported in a drawing
without such a corridor, after a script had imported subassemblies and set their parameters. In a drawing with a
subassembly or an automatic corridor the plugin (feature `collectionHold`) therefore holds the collection at the end
of every script that can write, also of a preview and of one that failed, until Civil 3D has used 512 MB more. Its
memory use can stay that much higher for a while. Nothing is held when less than 2.5 GB of memory, page file included,
are left on the computer: .NET would take the rest without getting enough. The receipt then has
`garbageCollectionHeld: false`. The journal keeps the value for every write (`null` in a drawing with neither). An
Undo starts no hold of its own.

The plugin ends the hold itself and lets .NET clean up while Civil 3D waits: thirty seconds after the last write, once no
command and no call is running, or before a drawing is closed. A commit that itself uses more than the 512 MB is not
covered to its end.

Builds before this left .NET objects behind that each write had made to see what it changed (every item of
`TransactionManager.GetAllObjects()`). Cleaned up at the wrong moment they reached for objects of the drawing that were
not theirs. With the builds `3680de4` and `54d790d`, which hold the collection without an end, this happened while Civil
3D was closing, and it ended with an access violation every time after a write that had opened an object; the saved files
were whole. With one of these builds save every open drawing before closing Civil 3D.

### A corridor that stops the save

The same left-over objects could damage a new corridor while Civil 3D built it for the first time, at the commit of the
script that had created it. After that Civil 3D let nobody read the corridor any more (`eAtMaxReaders`), and every save of
the drawing, also by hand, stopped at the window "Error writing/closing file" and left the file as it was.

The plugin no longer leaves such objects, but a script or an add-in still can. It therefore looks for such a corridor
before every save and then does not start it: `CIVIL3D.SAVE_FAILED` with "it was not tried" and what to do, `committed: true`,
`saved: false`. A write that asked for no save has `saveWarning` in its receipt.

The file on disk is whole then, so the safe way out is to close the drawing without saving, open it again and repeat what
is missing. Erasing the corridor makes the drawing savable, but after a failed save it also took the alignment, the
profile, the assembly with its subassemblies and all sample lines, and the next save wrote that to the file (2 of 2). The
receipt lists them in `changes.erased`.

## Backup copies: reuse and thinning

The plugin keeps a list of the backup copies it made itself (`backup-index.jsonl`) and uses it for two things, so that repeated `backup: true` writes do not fill a folder with full copies:

- **Reuse.** When the drawing file still has the size and the exact time it had at its newest copy in that folder, and that copy is still as it was written, no new copy is made. The receipt names the existing one with `"backupReused": true`.
- **Thinning.** After a new copy, the older copies of the same drawing in the same folder are thinned. What stays: every copy of the last 3 days (today included), of each older day its first copy, without a time limit, and in any case the newest 3. A drawing that is written every day so keeps one copy a day as its history. The receipt then carries `"backupThinning": {"kept": 4, "removedCount": 2, "removedBytes": 34706922, "removed": ["…", "…"]}` (at most 10 paths are named); without a removal the block is left out. The plugin's default folder also has a size limit of 5000 MB over all drawings; over it the oldest copies go first, never the one just made.

Only a file from the plugin's own list is ever removed, wherever it is, and only while it still has the size and time it was written with and a name the plugin gives (`<drawing>.<stamp>.<extension>`). A copy somebody edited, replaced or made by hand is left alone, also when it has such a name. A copy that cannot be removed stays. Copies made before the list existed are not on it and are never removed. An earlier `backupPath` from an older receipt can therefore be gone later; the newest receipt says what exists.

The rule is set per computer with `CIVIL3D_MCP_BACKUP_THINNING` (`all`, `own`, `off`), `CIVIL3D_MCP_BACKUP_KEEP_LATEST`, `CIVIL3D_MCP_BACKUP_KEEP_ALL_DAYS`, `CIVIL3D_MCP_BACKUP_KEEP_DAILY_DAYS` and `CIVIL3D_MCP_BACKUP_MAX_MB` in the Civil 3D process (see [environment](INSTALL.md#environment-variables)). The list and the thinning are best effort: when the list cannot be read or written, the copy is still made and the write goes on. The plugin lists `backupThinning` among its `features`.

## What a write changed

`changes` is the plugin's own account of what the write did to the drawing. It does not come from the script: a script that reports success and a script that reports nothing get the same list.

- **`added`** is every object that exists after the write and did not before. The plugin notes the drawing's next free handle before the script runs and looks at every handle given out since. This also finds objects Civil 3D creates by itself, for example the parts of a new surface.
- **`modified`** and **`erased`** come from two sources: the objects the script opened for write in its transaction whose modified or erased flag is set, and the drawing's own notifications, which arrive when an object is closed. For a committed write the second source also shows what Civil 3D updated by itself during the commit, such as dependent objects.
- Each group has `count`, `byType` (the .NET type name a script would use, most frequent first) and the first `items` with `type`, `handle`, `name` and `layer`; `more` counts the ones not listed.
- **`containers`** counts symbol tables, dictionaries, layout blocks and draw order lists apart. They change whenever something is put into them and would otherwise hide the objects the write was about.
- For a committed write the list is made after the commit, by reading the drawing again in a separate short transaction, so it shows what is in the drawing and not what the script intended.
- **`complete`** is false, with a `note`, when the list can miss something: a preview (see below), more than 2,000,000 new handles, more than 200,000 touched objects, or the notifications switched off with `CIVIL3D_MCP_CHANGE_EVENTS=0`.
- When the list cannot be made, `changes` is `{"available": false, "reason": "…"}`. The write itself is never failed or changed by the list.
- After a failed script the plugin checks for remaining additions and erasures. With `rolledBack: false`, `leftBehind` counts what stayed and `leftTypes` gives its types. If the commit itself threw, `rolledBack` is omitted. Checking additions cannot establish the state of edited objects, except for [the values the plugin sets back itself](#values-civil-3d-does-not-take-back).

The list tells which objects were touched, not whether their geometry is right; reading the result back with a query stays necessary.

## Preview

With `preview: true` the receipt has `preview: true`, `committed: false`, `saved: false`, and `changes` describes what the script would add, modify and erase. After the transaction is abandoned the plugin checks that no added object is still in the drawing, no erased object is still erased and no object that was there before has another owner than when the script first opened it for write, and reports it as `rolledBack`; with `rolledBack: false`, `leftAfterPreview` counts what stayed behind and `leftTypes` gives its types. An object left in another block or space is listed with ` (moved)` after its type: a move made with `BlockTableRecord.AssumeOwnershipOf` (for example from model space to a layout) was reported to stay in the open drawing after a preview whose other checks found nothing. In a live test a single line moved to paper space in a preview came back and nothing was reported; a move that stays has not been reproduced. The owner check needs the database events (`CIVIL3D_MCP_CHANGE_EVENTS` not set to 0). The same checks run after a script that failed before its commit (`leftBehind`). `rolledBack` is false as well when a corridor target or another of [these values](#values-civil-3d-does-not-take-back) could not be set back.

A preview has limits that follow from how it works:

- It shows what the script itself does. What Civil 3D would update when the change is kept (dependent objects, rebuilds on commit) is not in the list, so `complete` is always false.
- Handles of new objects in the script's result do not exist afterwards, and handle numbers are used up: the real call gives other handles.
- What the transaction does not cover cannot be taken back, so a preview refuses it before the script runs: a change through a Civil object opened `ForRead`, a write in a transaction of the script's own, a save, a commit of the call's transaction, and a few settings that Civil 3D keeps after a rollback, such as the mid-ordinate distance of a corridor region ([the list](SECURITY.md#changes-a-call-may-not-make)). The note `preview-open-mode` in the reply says that the check could not tell how a changed object was opened.
- Only the drawing is taken back. A file the script wrote, a system variable it set or a command it queued stays. A queued command also runs after the call, outside its checks; one that loads a file from an untrusted folder opens a security prompt that holds every following call until the user answers it.
- AutoCAD marks the drawing as modified (`DBMOD`) as soon as a script touches it, also when nothing is kept. When the drawing had no unsaved content before the preview and the check found nothing left behind, the plugin sets the mark back to what it was (`dbmodBefore`), so the real call can still ask for `requireClean` or `backup`; `dbmodAfter` shows the outcome. The same is done after a script that failed before its commit. A drawing that already had unsaved changes, a preview with `rolledBack: false` and a failed commit keep the mark.
- It is one Undo step in Civil 3D, like a write, and runs under the same command.

## Undoing the last write

`civil3d_execute` with `undoWriteId` instead of `code` or `skill` takes back one write of this Civil 3D session with Civil 3D's own Undo. The id is `writeId` in the receipt of that write, or `lastWrite.writeId` in `status`. `expectedDrawing` is required. `description`, `saveDrawing`, `requireClean`, `backup` and `backupDirectory` work as for a write; the inputs that belong to a script are refused.

Undo takes back the last step of the drawing, whoever made it. The plugin therefore does it only while it knows that the write is that last step. After a write it follows the drawing's own notifications. The list is closed, and `CIVIL3D.UNDO_REFUSED` says why, as soon as

- a command other than the plugin's own has run (looking around with `ZOOM` or `PAN`, listing, regenerating and saving do not count, nor does a command cancelled with Esc before it changed an object),
- something was edited from a palette, or an object changed in any other way. What Civil 3D updates by itself within three seconds of a write or a save is expected and does not close the list; an update that comes later does. In those three seconds another add-in could have made the change as well, so an object changed then no longer counts as a sign of the write: when that holds for every object of a write that added and erased nothing, the write is refused too,
- a later call left something behind that could not be described, for example an interrupted commit.

A write whose script changed an **existing surface** (its definition, height, style or layer) is never undone, and neither is anything below it. Civil 3D 2025.2.6 does not do this reliably: in one drawing its Undo ended Civil 3D every time, also with Civil 3D's own command and `U` and without this plugin; in another it ran without a message and left some of a script's changes in place. The receipt of such a write says so in `undoWarning`. Pass it on to the user, because Ctrl+Z in Civil 3D has the same risk; change the surface back with a new write or use the backup copy. This holds until the drawing is closed, also after other work: Undo pressed often enough still reaches that write, so later refusals in this drawing warn as well. A preview keeps nothing and is not affected. A new surface, an erased one, and a surface that only follows a change of its corridor or feature line can be undone.

Several writes are undone one by one, the last one first. A query, a preview and a failed script do not stand in the way. The list ends when the drawing is closed. `lastWrite` in `status` shows the newest write, whether it is `undoable`, and otherwise the `reason`.

The Undo is checked afterwards. The step counts as the write when objects the write had added are gone or erased ones are back; for a write that only changed objects, when it changed one that nobody else had touched since. The receipt says in `undo`:

| Field | Meaning |
| --- | --- |
| `removed`, `restored` | Objects the write had added that are gone, and objects it had erased that are back. |
| `reverted` | Objects the write had modified that changed during the Undo. That they changed is seen, not that every value is the old one: read it back. |
| `valuesSetBack` | How many values Civil 3D's Undo had left as the write set them and the plugin then set back. |
| `notRestored` | Values that are still as the write had set them, each with `handle`, `name`, `place` (baseline, region, slot), `setting`, `before` and `now`; at most 20, `notRestoredCount` has them all. See [below](#values-civil-3d-does-not-take-back). |
| `valuesUnread` | True when not all of those values could be read, so they were not all compared. |
| `complete` | False when an added object is still there (`stillPresent`, `stillPresentTypes`), an erased one is still missing (`stillErased`), or `notRestored` or `valuesUnread` is there. |
| `steps` | Undo steps used. Steps that change neither an object nor a setting of the drawing, such as a preview's or a zoom's, are passed over, a few unannounced ones included. |

If the step turns out to be another one, `REDO` puts it back at once and the call ends with `CIVIL3D.UNDO_FAILED`: the write is still there. This also happens above a write that changed only a setting of the drawing, such as `LTSCALE`: it is a step, but no object shows whose it is. If Civil 3D does not report how the Undo ended, the outcome is `CIVIL3D.COMMIT_UNCERTAIN` (`unknown`). The file on disk changes only with `saveDrawing: true`, also when the write itself had been saved. What a write did outside the drawing (files, system variables, other drawings) stays. `REDO` in Civil 3D brings an undone write back as long as nothing else was done.

It needs a plugin with the feature `undoWrite` and the notifications (`CIVIL3D_MCP_CHANGE_EVENTS` not set to 0).

## Values Civil 3D does not take back

Some values stay as a script set them when its transaction is abandoned (a preview, a failed script) and also after Civil 3D's Undo (seen on 2025.2.6). The built corridor, its name and its out-of-date mark are the old ones again, but the **targets of a region** are the new ones: the next rebuild uses them and the next save writes them to the file. With several targets in a slot the choice between them stays as well. A region's two mid-ordinate distances (`MODAlongCurves`, `MODAlongTargetCurves`), a sample line's `LockToStation` and the curve group names of alignment entities behave alike.

When the text of a script names a corridor or one of these, the plugin reads the values of the whole drawing before the script. If nothing of the call is kept, it reads them again, sets the changed ones back and compares once more. The receipt has the outcome in `valuesSetBack`, `notRestored` and `valuesUnread`, after an Undo inside `undo`, and without these fields there was nothing to set back. With `notRestored`, set the values in `before` with a write of their own, for a target with `set_corridor_region_targets`, and rebuild the corridor. Setting back adds no Undo step. After the Undo of a changed spacing or extent the corridor can be marked as out of date and its sections can still be the new ones: rebuild it.

A reading that takes more than five seconds is broken off, and `valuesUnread` says so. A script that reaches a corridor without naming its type, for example through a `dynamic` variable, is not noticed.

## Journal

The plugin appends one line per write request to a local **journal**, `%LOCALAPPDATA%\Civil3dMcpRoslyn\journal\<year>-<month>.jsonl` (override with `CIVIL3D_MCP_JOURNAL_DIR` in the Civil 3D process): time, Civil 3D session, drawing, description, SHA-256 and size of the code, success or error code, preview, committed, saved, backup path (and whether it was reused, and how many older copies were removed), `DBMOD` before and after, the number of objects added, modified and erased, duration and plugin commit. The line of an [undo](#undoing-the-last-write) names the write it took back (`undoOf`). It never contains the code, the result or an object name. A journal that cannot be written does not change the outcome of the write.

The line is written when the write is over. For a write that never ends, because Civil 3D crashed or was ended while it hung, a small file of its own in the folder `running` of the journal folder holds the line to be written in that case; the write removes it at its end. The next Civil 3D that loads the plugin moves what a vanished process left behind into the journal, with `errorCode: "CIVIL3D.PROCESS_ENDED"`, the time and the `stage` in which the write was last seen, and:

| `stage` | `committed` | `saved` |
|---|---|---|
| `RunningScript` | `false` | `false` |
| `CommittingTransaction`, `UndoingWrite` | `null`: not known | `false` |
| `SavingDrawing` | `true` | `null`: look at the file |
| `WaitingForCommandContextCompletion`, `SettlingSave` | as it was | as it was |

What was committed and not saved is lost with the process: the file on disk is what counts.

## Idempotency key

`civil3d_execute` accepts an optional opaque `idempotencyKey` (1–128 ASCII letters, digits, `.`, `_`, `:`, `-`). In one plugin session it binds the key to the UTF-8 C# SHA-256, normalized `expectedDrawing` identity, and `saveDrawing` choice. A preview never consumes a key. A failure before commit releases the reservation.

A successful commit keeps the key even when saving or finishing the host command fails.
An interrupted commit reports `CIVIL3D.COMMIT_UNCERTAIN`, `committed: null` in the journal and
receipt, and `commitUncertain: true` in the receipt. A duplicate cannot enter Civil 3D and returns
`CIVIL3D.IDEMPOTENCY_UNCERTAIN`. Reconcile the drawing and saved state before deciding how to
proceed. The plugin keeps no result and retains only the last 256 completed or uncertain keys.
Restarting Civil 3D clears the registry.

### Looking up a keyed write after losing a reply

Use `civil3d_skills` with `action: "status"`, the original `instanceId` and
`idempotencyKey`. This asks that instance for one reservation, outside the
drawing queue. Ordinary status does not list keys. The random `writeId` connects the
reservation to the receipt and journal without writing the key to disk. The drawing
identity in the lookup is the normalized binding supplied with the original request.

| `writeStatus.state` | Evidence |
|---|---|
| `pending` | Reserved, possibly still waiting for Civil or for command completion. No conclusion about commit yet. |
| `committed` | Commit was observed. Read `saveRequested`, `saved`, `dbmodAfter`, `settledClean` and `hadError` separately. |
| `uncertain` | A commit was attempted. Its outcome is unknown. |
| `notRetained` | No current entry. The key may be unused, released after refusal, or evicted. |
| `unavailable` | The session could not provide this evidence, for example on an older plugin. |

`operationStage` and the elapsed times refer to the current operation in the instance.
It can be another caller's work. A completed entry remains a historical observation.
Compare the actual geometry and saved state before any further write.
