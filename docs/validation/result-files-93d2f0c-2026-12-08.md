# Long tables and results in a file: live check (93d2f0c, 2026-12-08)

The live test of `SaveTable` and `fullResult` (result files) and of the switch that turns them off,
with the plugin and server built from this branch.

## Setup

- Civil 3D 2025, Hungarian metric profile, Windows with regional format hu-HU, home test PC. No
  other Civil 3D was running.
- Server and plugin built at 93d2f0c in a separate worktree. The candidate plugin was installed
  with `scripts/install.mjs --plugin` (the installed release build fac04e7 was backed up first).
  The installed MCP server of the PC was not changed; the test clients started the worktree's server.
- `npm run smoke:live -- --start-civil` made the throwaway drawing `mcp_smoke.dwg` in a Civil 3D
  of its own. Each start asked once about the unsigned plugin DLL ("load once").
- `node scripts/live-checks/result-files.mjs --port <port> --drawing <mcp_smoke.dwg>` then ran in
  that Civil 3D. It sends queries only.

## Smoke run

42 cases: **41 passed, 1 warning, 0 failed**. The warning is `X4` (`DBMOD` 1 after switching back
to the test drawing from its saved copy, seen in earlier records).

## Result file check

| Case | What it showed |
| --- | --- |
| R1 status | The plugin reports the feature `resultFiles`; the server's status does not show `resultFiles: false`. |
| R2 identity | `Database.Filename` and `FingerprintGuid` of the smoke drawing. |
| R3 SaveTable | A synthetic table of 5000 rows: a `.jsonl` file of 5000 lines; the reply (file, rows, columns, 5 sample rows, per-column count, empty, min and max) was 980 characters. |
| R4 text search | One plain text search in that file found exactly the searched row. |
| R5 model space | The drawing's 60 model space objects as a table: a file of 60 lines. |
| R6 fullResult | A result of 3000 items: the reply kept 1000 with `truncated` total 3000, as before, and `fullResult.file` held all 3000 (about 88 000 characters). |
| R7 DBMOD | `DBMOD` the same before and after the queries. |
| R8 switch off | A second server started with `CIVIL3D_MCP_RESULT_FILES=off`: status `resultFiles: false`, `SaveTable` wrote no file and returned the rows inline (453 kept by the inline character limit, the reply then cut them to 447 with `truncated`), and the 3000-item result came back cut without `fullResult`. |

By hand, as an assistant would: one `Select-String` in the 5000-row file found the row "pont 4321
árok" on line 4322. Accented letters were written as they are, numbers with a decimal point, a
missing value as `null`.

## Restore

The backed-up plugin (fac04e7) was copied back: all 61 files equal the state before the test, and
the hash of `Civil3dMcpPlugin.dll` is the same as before.

## Not covered

- A real work-sized table from Civil objects (the large cases were synthetic).
- Pruning by age and by folder size in a live folder (offline tests only).
- A file that cannot be written in live Civil 3D (offline test only).
- Whether assistants call `SaveTable` unprompted, and any saving in tokens: no number until a
  before and after measurement.
