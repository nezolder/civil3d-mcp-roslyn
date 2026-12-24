# Write guard, last builds of PR #70: live checks (bbe6760 and 97ef1c4, 2026-12-24)

Tested on the branch of PR #70, server and plugin built from `bbe6760` and later from `97ef1c4`, on a Windows development PC
with Civil 3D 2025.2.6 (13.7.1458.0) on .NET 8.0.34, with the generated drawing of the
[live smoke test](../LIVE_SMOKE.md). No work drawing was opened. The plugin was installed with
Civil 3D closed. It follows the [check on `1226934`](write-guard-1226934-2026-12-23.md), where
the cases are described.

## Live smoke test (`npm run smoke:live -- --start-civil`)

60 passed, 1 warning (`X4`, known: `DBMOD` 1 after switching back), 0 failed; the road checks passed
23 of 23. `S1b` confirmed that server and plugin came from the same build.

## What a query and a preview leave behind (`scripts/live-checks/write-guard-and-plot.mjs`)

All 21 cases of the script passed, and no reply carried a note.

- Refused (`CIVIL3D.SANDBOX_VIOLATION`), nothing left in the drawing, `DBMOD` 0: G1, G2, G2c, G2d,
  G3, G5, G6.
- Ran and were taken back: G4, G4c, G4d. The script now also requires that these carry no
  `preview-open-mode` note.
- G7, a real write that is read back and removed again: 3, 4, 3 grade points.
- L1, three scripts of 200 million steps with the right sums: 1456, 1716 and 1491 ms.
- P1 to P4, ten new sheets plotted to PDF in one call, twice: 10 and 10 files, 3 s each. The files
  of this run were not looked at.

## Again on `97ef1c4`

The review of the pull request found one more pattern that passed without a note (a called function
that sets the variable it was called with) and one right script that was refused (the source of
`Array.Copy`). Both are fixed in `97ef1c4`, the last commit that changes code, and proven offline.
The live checks were repeated on it in full:

- Smoke test: 60 passed, 1 warning (`X4`), 0 failed; road checks 23 of 23. The first try stopped at
  `S2` with "the modal command did not start within 15 seconds; the script did not run": Civil 3D
  was still loading after its second start. Nothing had been written; the whole test was run again
  on the same, still empty drawing once Civil 3D was idle.
- Write guard: 21 of 21, the refused and the allowed cases as above, again without a note. G7: 3, 4,
  3 grade points. L1: 2148, 1534 and 1473 ms. Plots: 10 and 10 files, not looked at.

## A build in between failed

`acd2cfe`, two commits after `1226934`, passed the smoke test but failed G2d. The preview ran with
the note `preview-open-mode` only, and the grade point it added stayed in the drawing, while the
receipt said rolled back and `DBMOD` was 0. The guard took every function named `Add` for one that
runs without being named, as the `Add` of a collection initializer does; the function in G2d has
that name. All offline checks had passed, because none of their scripts used the name.

`bbe6760` counts only extension functions and methods of an object that way. The scripts of the live
check are now judged in `npm run test:skills` too, so a build like that fails before it is installed.

## Without a person at the PC

The start question about the unsigned plugin ("load once", asked at both starts) and the question
whether to save the throwaway drawing were answered by the assistant through desktop control, after
it had checked the file name, folder and date in the dialog. No click into the drawing window was
needed.

## Not covered

- Civil 3D 2025.2.7 and .NET 10: not installed on the test PC.
- Civil objects other than a profile and its grade points; the other refusals, among them tuple
  parts, an argument or a called function that sets the upgraded variable, and classes a script
  declares, rest on the offline script shapes.
