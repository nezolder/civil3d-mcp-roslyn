# Recipes that daily work asked for, and corridors rebuilt after a write: live checks (6563254, 2026-12-25)

One night on a Windows PC with Civil 3D 2025.2.6 in Hungarian and plugin release `7e9dab7`; only the server
side changed. The drawings:

- the generated drawing of the [live smoke test](../LIVE_SMOKE.md);
- local copies of designed drawings, among them a street model with ten corridors. The originals were
  neither opened in Civil 3D nor changed. Names, geometry and quantities are not in this repository.

The checks ran on the working copy that became `6563254`. After them only comments, descriptions and test
files changed. The smoke test ran on the same code after that.

| Script | Drawing | Result |
| --- | --- | --- |
| `field-log-gaps` | generated | 31 passed, none failed |
| `automatic-corridors` | generated | 11 passed, none failed |
| Own script, hatches compared with a second way of counting | copies of four designed drawings | counts and areas the same, up to several thousand hatches in a drawing; the areas of the outlines within 1e-5 |
| Own script, corridor surface boundaries | model copy | more than a hundred boundaries, none unreadable |
| Own script, `set_corridor_transitions` | model copy, a small corridor | 8 of 8 passed |
| Own scripts, series of writes | model copy, its largest corridor | see "Corridors that Civil 3D rebuilds after a write" |
| Whole smoke test | generated | 59 passed, 2 known warnings (S1b, server and plugin from different builds on purpose; X4) |

## Recipes

- `hatch_inventory`: islands, arcs, a circle, an ellipse, a hatch seen from below, one on a layer that is off and
  a copy, with areas known beforehand; outlines, a window, the saved file. A hatch inside a block is named,
  not counted. For an outline that crosses itself Civil 3D gives no area; the recipe names such hatches.
- `corridor_surface_boundaries`: the corridor extents, a polygon with a mask, one with an inside boundary and a
  surface without any, compared with the areas of the built surfaces. A mask does not make the area of a corridor
  surface smaller, an inside boundary does. Asking for the extents outline of a large corridor took about 34
  seconds, so outlines are read only on request.
- `set_corridor_transitions`: the first set, both sides, six kinds of curves, an overlap, replace, remove, refusals,
  a preview and an Undo, each width measured on the built sections in the drawing and the file. Civil 3D ignores an
  empty list, so the last set of a baseline cannot be removed; the recipe refuses that. On the model copy only
  the edited set and the sections at its stations changed, and setting the rows of `before` brought all of them back.
- `rebuild_corridors` with `buildAnew` stopped on the largest corridor. Civil 3D checks the end of a region against
  the next one in its list, and the lists of some baselines are not in station order; it then refuses every end
  station, also the present one. The start station can be set there. Now its more than a hundred regions are built
  anew in 10 seconds, with the same number of stations before and after. The generated drawing has the same case.
- `saved_drawing_readback` and `pipe_network_qc` had broken off in daily work on a property that Civil 3D could not
  give. That could not be repeated here: the guarded reads are tested offline. Both recipes ran
  without an unreadable property on copies of designed drawings, one with its own pipe networks and one with
  referenced ones. The findings of `pipe_network_qc` there were not compared with a second source.

## Corridors that Civil 3D rebuilds after a write

After a script that builds one corridor has ended, Civil 3D itself rebuilds other corridors that are set to rebuild
automatically, also one that does not depend on the change. In the model this is a corridor on feature lines with more
than a hundred baselines. Civil 3D ended there with an access violation while it read a parameter of `LinkWidthAndSlope`
(`AeccDotNetUtils.MgdExecute`), stopped answering, or left that corridor out of date.

| Series on the model copy | Calls | Crashed or hung |
| --- | --- | --- |
| Own code that writes a transition or edits a profile and rebuilds, nothing held | 26 | 7 |
| The same with the garbage collection held at the end of the script | 39, in several sessions | 0 |
| `set_corridor_transitions`, then `buildAnew`, held | 13, in a new session | 0 |
| `edit_design_profile_pvis` and `rebuild_corridors` in turn, held | 12, in a new session | 0 |

- "Held" is `GC.TryStartNoGCRegion`: .NET does not collect garbage until the given amount has been used (1000 MB in
  19 of the 39 calls, 512 MB in all others). That the crash comes from a collection in the middle of that rebuild
  is concluded from this difference; it was not traced inside Civil 3D.
- Switching `RebuildAutomatic` off on the other corridors during the script and on again at its end was tried
  first. It passed 53 calls, but the automatic corridor could stay out of date, and in a new session Civil 3D
  crashed within eight calls. It is not used.
- On the generated drawing three automatic corridors stood next to the changed one: one along a dynamic feature line
  of its lane edge, one that hits its surface, and one with no link to it. With the collection held the first two
  followed each write (transitions, profile, spacing) and an Undo, the third stayed as it was, and none was left out
  of date.

## Not proven

- Other subassemblies, other models and longer sessions; a machine with little free memory, where Civil 3D goes on
  without the hold (`garbageCollectionHeld: false`).
- Own code: it is protected only when it ends with the lines that the guide topic `corridors` gives.
- Transitions on offset baselines.
- The plugin's part of `6563254` (the longer hints for members that do not exist, `Scale2d` and `Scale3d` as results, the
  API note for `Corridor.Rebuild`) is tested offline. It needs a new plugin on the machine.
- Whether the line that names a recipe next to an own script makes assistants use recipes more often.
