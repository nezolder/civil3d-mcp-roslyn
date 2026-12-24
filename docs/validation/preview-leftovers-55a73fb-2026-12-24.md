# What a preview and a file read leave behind: live checks (55a73fb, 2026-12-24)

Run from the branch of PR #75 on a Windows development PC with Civil 3D 2025.2.6 (13.7.1458.0) on .NET
8.0.34, in drawings that the [live smoke test](../LIVE_SMOKE.md) had generated. No work drawing was
opened and nothing of these checks was saved.

## What stays after a preview (`scripts/live-checks/preview-survivors.mjs`)

Each simple property of an object open for write was changed in a preview; what differed afterwards
was changed again alone. These stayed in the open drawing although the preview was taken back:

| Object | Properties | Changed | Stay after a preview of their own |
| --- | --- | --- | --- |
| Corridor, with its regions | 40 | 38 | `AppliedAssemblySetting.MODAlongCurves`, `AppliedAssemblySetting.MODAlongTargetCurves` |
| Sample line | 5 | 5 | `SampleLine.LockToStation` |
| Alignment, with two entities | 18 | 13 | `CurveGroupIndex`, `CurveGroupSubEntityIndex` of the entities |
| Ground profile | 27 | 19 | none |
| Profile view | 19 | 17 | none |
| Sample line group | 3 | 3 | none |
| Assembly | 7 | 6 | none |
| Surface | 18 | 17 | none |
| Alignment style | 16 | 11 | none |
| Profile view style | 154 | 139 | none |
| Layout profile, without its stations | 32 | 15 | none |

- `MODAlongCurves` was first seen in the live check of the region recipes the same night.
  `LockToStation` was seen on [2026-11-02](sample-line-rename-6950723-2026-11-02.md), after a script that threw.
- `CorridorAlongCurvesOption` differed after the common preview and not after one of its own.

The last four rows are of a second run, `c62f724`. Two things came up on the way:

- **Layout profile:** at first a changed station made Civil 3D open a warning ("station outside the limits of the
  baseline, or in a gap of a station equation") during the preview, and the call ran out of time after
  150 s. The journal shows nothing committed or saved. The scan leaves stations out since then.
- **Subassembly:** Civil 3D ended with "INTERNAL ERROR: !dbobji.cpp@8703: eNotOpenForWrite", in both
  runs. In the second one nothing had been changed yet: the journal holds no preview of the subassembly,
  only the query before it had been sent. So **reading** the properties of a subassembly opened for read,
  one after another through reflection, ends Civil 3D, and the scan says nothing about what stays there.
  Which property it is was found [later that night](crashing-reads-222cbb4-2026-12-24.md). The Windows
  event log has no entry for such an end.

## What a file read leaves behind (`scripts/live-checks/file-read-leftovers.mjs`)

All 11 steps passed: five kinds of read, five times each, of the open drawing and of the saved file,
each followed by a clean-up that .NET was asked for. So these reads are not shown to be the cause of
the [end with an access violation](write-guard-e7e2940-2026-12-24.md#seen-afterwards) seen once that
night. Its cause is still not known.

## The smoke test's new waiting

Two starts with `--start-civil` through the new runner (`5df8ecd`) passed at the first try, 60 cases, the
known X4 warning, without having to wait. In a third one (`3fd0c47`, on the release `e1417e9`) Civil 3D
showed its drawing recovery note after the end above: the runner said that it was waiting, the note was
closed, and the run went on by itself to the same result.
