# .NET objects left behind after a write: cause and live checks (24d675b, 2026-12-25)

On a Windows PC with Civil 3D 2025.2.6 in Hungarian. Four faults had been reported from corridor work with Subassembly
Composer parts: a rebuild with old heights, a write refused after an IFC export, a save that stopped at an error window,
and a crash in a quantity report. They were repeated with server and plugin `54d790d`, then checked with plugin and server
`24d675b`. An earlier candidate, `3f3237c`, passed the main cases and failed one, see below.

The drawings were local copies of drawings from that work and the generated drawing of the
[live smoke test](../LIVE_SMOKE.md). The originals were not changed. Names and geometry are not in this repository. Each case
ran in a newly started Civil 3D unless the table says otherwise.

## One cause for two faults

To list what a write changed, the plugin went through `TransactionManager.GetAllObjects()`. Read in the running program:
every item is a new .NET object beside the one the script has, for the same object of the drawing, with `AutoDelete` true.
Nothing let them go, so .NET finalized them at a time of its own.

| What was played, step by step | Result |
| --- | --- |
| Corridor created in a call of `54d790d`, not rebuilt, then read or saved | unreadable (`eAtMaxReaders`), 29 of 29 |
| The same outside the plugin, from an idle handler | good, 10 of 10 |
| The same with a walk over `GetAllObjects()` before the commit, in a function of its own | unreadable, 3 of 3 |
| The same with `GC.SuppressFinalize` on every item | good, 3 of 3 |
| Civil 3D closed after a write that had opened an object, collection still held | access violation (`DBObject.DeleteUnmanagedObject` in the finalizer), 8 of 8 |
| Closed after a query that walked over `GetAllObjects()`, with a hold | access violation, 1 of 1 |
| The same with `GC.SuppressFinalize`, and without the walk | clean, 1 of 1 each |

- The unreadable corridor stops every save of the drawing at the window "Error writing/closing file", also a save by hand.
  The file on disk stayed as it was each time.
- The commit during which this happens took 850 to 870 MB, more than the 512 MB of the hold, so .NET collected 27 to 28
  times within it.
- It was not possible to bring the fault about in the generated drawing. There is no repeat without project data.

## The fixed build

| Case (`24d675b`; with `3f3237c` where said) | Result |
| --- | --- |
| Corridor created without `Rebuild()` and saved in the same call, read back from the file | 6 of 6 (5 of them with `3f3237c`) |
| Civil 3D closed within 5 seconds after a write | 2 of 2 clean; 6 of 6 with `3f3237c` |
| Closed 60 seconds after a write, and after a preview | clean, 1 of 1 each |
| Corridor damaged on purpose outside the plugin, then a write without a save | `saveWarning` names the corridor |
| The same, a write with `saveDrawing` | `SAVE_FAILED`, "it was not tried", after 88 ms, no window, file unchanged |
| The same drawing closed without saving and opened again | whole; a corridor created with `Rebuild()` in one script was saved |
| A script that calls `SaveAs` itself in such a drawing, with a query behind it | the query is refused after 35 seconds with the window's title |
| That Civil 3D ended and started again | the journal has `CIVIL3D.PROCESS_ENDED` with the stage; no marker left |
| `QTOUtility.GenerateXMLReport` in a query and in a write | refused, Civil 3D goes on |
| Server `3f3237c` with plugin `54d790d`: a save that a window holds | the call ends after 90 seconds, outcome unknown, with the window's text |
| Smoke test | 60 passed, 1 known warning (X4) |
| `automatic-corridors`, all parts, with the new `H3` (the hold ends by itself) | 14 passed, none failed |

No crash of Civil 3D was logged by Windows during the checks of `24d675b`.

`3f3237c` missed the damaged corridor before the save: an ordinary transaction still opens it, only an open/close
transaction reports `eAtMaxReaders`.

A review then changed the trace of a running write (`WriteTrace.cs` only: a file for each write). Plugin `da3a04f`, on
generated drawings: smoke test 60 passed, 1 known warning (X4), folder `running` empty after it; Civil 3D ended while a
script ran and started again: one trace file while it ran, afterwards one journal line `CIVIL3D.PROCESS_ENDED` with
`RunningScript` and no trace; closed without saving 2 of 2 clean. That a trace stays when the journal cannot be written
was tested offline only.

## Erasing a damaged corridor loses more than the corridor

After a save had failed, erasing the unreadable corridor also took one alignment, one profile, one assembly with its six
subassemblies and all nine sample lines, and the next save wrote that to the file (2 of 2, with both builds). The receipt
named them in `changes.erased`. Erased before any save had failed, only the corridor went (1 of 1). The texts therefore
say to close without saving and to open the drawing again.

## The other two faults are Civil 3D's own

- **Old heights.** A script that moves a profile's PVIs and calls `Corridor.Rebuild()` built a corridor of the same session
  with the old heights; a rebuild in the next call was right every time. It is the same outside the plugin, with and
  without the walk over the open objects (1 run each), and with `3f3237c` (1 run). A corridor loaded from the file was
  built right (6 of 6).
- **After an IFC export.** The first `IFCInfraExport` wrote property sets and a base point into the drawing (138 new
  objects), later ones about 17; DBMOD goes from 0 to 5. `requireClean` refuses the next write rightly.
- **Quantity report.** `QTOUtility.GenerateXMLReport` ended Civil 3D with an access violation in 7 of 7 calls, also in the
  generated drawing without pay items.

## Not proven

- Whether the crashes of the large model that led to the hold came from the same objects. Its copy was gone.
- Automatic corridors in a large model when one commit uses more than the hold.
- What the automatic save does in a drawing with a damaged corridor.
- Other computers, Civil 3D 2025.2.7, long sessions.
