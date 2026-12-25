# The plugin holds the garbage collection after a write: live checks (3680de4, 2026-12-25)

On a Windows PC with Civil 3D 2025.2.6 in Hungarian, server and plugin both installed from `3680de4`. It continues the
[record of the same night](daily-work-recipes-6563254-2026-12-25.md), where the scripts held the collection themselves.
The drawings:

- the generated drawing of the [live smoke test](../LIVE_SMOKE.md);
- local copies of a designed street model with ten corridors, two of them automatic. The original was neither opened in
  Civil 3D nor changed. Names, geometry and quantities are not in this repository.

| Script | Drawing | Result |
| --- | --- | --- |
| Whole smoke test | generated | 60 passed, 1 known warning (X4) |
| `automatic-corridors`, all parts | generated | 13 passed, none failed |
| Own scripts, series of writes | model copy, its largest corridor | 32 writes in 4 new sessions, no crash and no hang |

## When the plugin holds

Read from the plugin's own process after each call (part `hold` of `automatic-corridors`):

- held after own code that wrote, after its preview and after own code that failed;
- not held after a query, and not after a write in a drawing where no corridor rebuilds automatically.

The automatic corridors still followed each write and an Undo, and none was left out of date.

## Series on the model copy

Each session was a new Civil 3D on a new copy. No script held anything itself.

| Calls | Writes | Crashed or hung |
| --- | --- | --- |
| Own code: transitions, and a profile edited with the corridor rebuilt | 16 | 0 |
| `set_corridor_transitions`, `edit_design_profile_pvis`, `rebuild_corridors` | 16 | 0 |

- The journal has `garbageCollectionHeld: true` for every one of them. The automatic corridors were up to date in every look
  between the writes.
- Without a hold 7 of 26 such writes crashed or hung in the earlier record. That series was not repeated.
- A second corridor on the edited profile, which rebuilds only on request, stayed out of date after the profile edits.
  It did so with the earlier plugin too; `edit_design_profile_pvis` and `rebuild_corridors` report it.

- Own code that edited the profile and called `Corridor.Rebuild()` in the same script left that corridor marked out of
  date, in both sessions. The recipes do it in two calls, and after the second the corridor was up to date. Whether
  the sections built in the one script were the old ones was not looked at.

## Not proven

- A drawing whose corridors all rebuild on request only. The plugin holds nothing there, and that is too narrow: the
  same night another Civil 3D on this computer, with the earlier plugin, ended in the same function and at the same place
  in .NET, while it built a Subassembly Composer part. Reported from that work, not repeated here: the drawing had one
  corridor, not automatic, and the script, which had imported the parts and set their parameters, had already ended and
  the drawing was saved.
- A rebuild that the script itself calls. The hold starts when the script ends, so a collection can still fall into
  such a rebuild. It did in this series, without a crash.
- A computer short of memory, where the plugin holds nothing (`garbageCollectionHeld: false`): offline only.
- Other models and subassemblies, long working sessions, several Civil 3D at once.
- The time after an Undo, which starts no hold of its own.
- The cause inside Civil 3D. That a collection during the rebuild leads to the crash is concluded from the difference
  between the series.
