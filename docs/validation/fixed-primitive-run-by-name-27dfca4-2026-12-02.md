# Fixed-primitive alignment replacement run by name: live check (27dfca4, 2026-12-02)

The live test of `replace_alignment_with_fixed_primitives` in its row input form, run by name
through the server built from this branch.

## Setup

- Civil 3D 2025, Hungarian metric profile, Windows with regional format hu-HU, home test PC.
- Server built at 964ed9a (smoke run) and 27dfca4 (check run). The installed plugin was 30d4b55
  (main); this branch changes no plugin code, so nothing was installed. The binding of the rows
  happens in the server.
- `npm run smoke:live -- --start-civil` made the throwaway drawing `mcp_smoke.dwg` in a Civil 3D
  of its own. Each start of that Civil 3D asked once about the unsigned plugin DLL ("load once").
- `node scripts/live-checks/fixed-primitive-replacement.mjs --port <port> --drawing <mcp_smoke.dwg>`
  then ran in that Civil 3D.

## Smoke run (964ed9a)

42 cases: **40 passed, 2 warnings, 0 failed**. Warnings: `S1b` (plugin and server from different
builds, expected) and `X4` (`DBMOD` 1 after switching back to the test drawing, seen before).

## Check run

First run at 964ed9a: C1 to C9 passed; C10 stopped the run because the script read `rolledBack`
from the receipt instead of its `changes` block (fixed in 27dfca4). The recipe's preview itself
had succeeded and left `DBMOD` 0. That run left one test alignment with a single line and two
design speeds in the drawing.

Second run at 27dfca4, sent once:

| Case | What it showed |
| --- | --- |
| C1, C2 | The instance on the pinned port had the smoke drawing active; identity read. |
| C3 | Styles taken from the drawing; no alignment of that name yet. |
| C5 | `create_alignment_from_pis` by name: one siteless alignment, one line from (0, 0) to (549.7711705, 173.6291643), 576.537446 long, saved. |
| C6 | Two design speeds added and saved: station 0 value 80 "first", station 200 value 60 "approach". |
| C8 | `alignment_geometry_audit` by name: one connected line, siteless, start station 0, `useDesignSpeed` false, both speeds. The script mapped the audit to the recipe's rows. |
| C9 | The recipe by name with a stale `expectedName` (preview): `success` false, "Alignment metadata, endpoint, or design-speed baseline no longer matches the fresh audit.", no change, rolled back. |
| C10 | The recipe by name with the audited rows and the eight-primitive reverse-clothoid plan of `tests/skills/fixtures/fixed-primitive-params.json` (preview): `success` true, 8 primitives, 1 direct spiral pair, endpoints preserved, 2 speeds restored, end station 592.3426497; rolled back, `DBMOD` 0 afterwards. |
| C11 | The same call with `requireClean`, `backup` and `saveDrawing`: `success` true; receipt `committed` and `saved` true, `DBMOD` 0 before and after (save settle: clean, one extra save), a new backup copy, changes complete: 1 alignment modified, nothing added or erased. |
| C12 | `civil3d_query` with `drawingFile` on the saved drawing (read from disk, not from the editor): line, in-spiral, arc, out-spiral, in-spiral, arc, out-spiral, line, start and end points and lengths equal to the plan (largest difference 5e-8, the reply's rounding), spiral types as planned, both design speeds with their comments, name, layer and style unchanged, start station 0. |

The script marked C12 as failed and stopped before C13: it compared the readback fields under
the C# property names (`Name`, `Layer`, ...), while the reply carries them in camel case
(`name`, `layer`, ...). The values in the reply match; the comparison above was made from the
recorded output against the fixture. The script is fixed after this run. C13 (a separate `DBMOD`
read) did not run; the C11 receipt reports `DBMOD` 0 after the save.

## Evidence boundaries

- **Proven live:** the row form binds by name and the recipe refuses a stale audit, previews
  without leaving a change, replaces a single-line siteless alignment with the eight-primitive
  L-S-C-S-S-C-S-L chain with backup and save, and the saved file holds the planned geometry,
  spiral types and both design speeds with comments.
- **Not covered:** an existing alignment with spirals or arcs as the baseline, `UseDesignSpeed`
  true, dependents (profiles, corridors), non-zero start stations (refused by design), a reopen
  in a new Civil 3D session.

## Left on the test PC

The test Civil 3D with `mcp_smoke.dwg` (two test alignments: the single line of the first run and
the replaced one), the smoke and check output folders under `%TEMP%\c3dmcp-pr47`, the worktree
`%TEMP%\c3dmcp-pr47\src` (registered in the checkout) and the backup copy in the plugin's backup
folder. All can be deleted by hand.
