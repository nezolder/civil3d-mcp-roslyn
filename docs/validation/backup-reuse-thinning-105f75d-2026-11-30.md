# Backup reuse and thinning, extents, busy command name — live check (105f75d, 2026-11-30)

Civil 3D 2025 (`acad.exe` R25.0.171.0), Windows with regional format hu-HU, plugin and server both
built from a worktree at 105f75d (`status`: plugin commit 105f75d, not dirty, `buildMatchesServer`
true, feature `backupThinning` listed). The candidate plugin was installed for the test with no
Civil 3D running and the previous bundle was put back afterwards (DLL hash equal to the one before).

Drawing: the generated drawing of the live smoke test (`mcp_smoke.dwg`, about 1.1 MB). The Civil 3D
instance was started with its own folders and a rule that shows thinning within one session:

| Setting | Value |
| --- | --- |
| `CIVIL3D_MCP_BACKUP_DIR` | `<test>\own` |
| `CIVIL3D_MCP_BACKUP_INDEX` | `<test>\backup-index.jsonl` |
| `CIVIL3D_MCP_JOURNAL_DIR` | `<test>\journal` |
| `CIVIL3D_MCP_BACKUP_KEEP_LATEST` | `1` |
| `CIVIL3D_MCP_BACKUP_KEEP_ALL_DAYS` | `0` |

With these, what stays is the newest copy and the first copy of each day. Every call used
`expectedDrawing` and `requireClean: false`; "save" below is a write that adds one short line and
sets `saveDrawing`. No call was sent twice.

## Smoke run before the cases

`npm run smoke:live -- --start-civil` stopped at fixture step `F4` (profile view): 6 passed
(`S1`, `S1b`, `S2`, `F1`, `F2`, `F3`), 1 failed, 25 not run. The write was committed and saved, but
the receipt had `dbmodAfter` 16 and `saveSettle` gave up after 3 extra saves (`settledClean`
false). `DBMOD` 16 is the view-changed bit alone. The next saved write (`B1` below, `dbmodBefore`
16) ended with `dbmodAfter` 0 and no extra save. This build does not change the save or the settle
step; the cause was not looked into here. The remaining smoke cases (preview, rollback,
`requireClean`, idempotency, guards, corridor) were therefore **not run** on this build.

## Backup copies in the plugin's own folder

| Case | Call | Result |
| --- | --- | --- |
| B1 | save | file rewritten |
| B2 | backup only | new copy `…004620.dwg` while Civil 3D had the drawing open; `backupReused` false; same size as the drawing file; listed in the index; the call did not save |
| B3 | backup only, file unchanged | same `backupPath`, `backupReused` true, no new file, no `backupThinning` |
| B4, B5 | save, then backup | new copy `…004626.dwg`; 2 copies, nothing to thin |
| B6, B7 | save, then backup | new copy `…004630.dwg`; `backupThinning` `{kept: 2, removedCount: 1, removed: [`…004626.dwg`]}`; on disk the day's first copy and the newest remain, the middle one is gone |

## Backup copies in a requested folder (`backupDirectory`)

| Case | Call | Result |
| --- | --- | --- |
| R1 | backup into `<test>\requested` | new copy `…004632.dwg`; then a file was copied there by hand under the plugin's name pattern (`mcp_smoke.20200101-000000.dwg`) |
| R2 | backup, file unchanged | same `backupPath`, `backupReused` true |
| R3 | save, then backup | second copy `…004638.dwg` |
| R4 | save, then backup | third copy `…004642.dwg`; `backupThinning` `{kept: 2, removedCount: 1, removed: [`…004638.dwg`]}`; the hand-made file is still there; the plugin's own folder is unchanged |
| U1 | backup twice into a folder given as a UNC path (`\\localhost\C$\…`) | first call a new copy, second call `backupReused` true with the same path |
| J1 | journal and index | journal lines with `backupReused: true` and `backupsRemoved: 1`; the index holds exactly the 5 copies that exist (2 own, 2 requested, 1 UNC), not the hand-made file and not the removed ones |

## Extents and the busy command

| Case | Result |
| --- | --- |
| X1 | `return line.GeometricExtents;` of a real line: `{min: {x: 900, y: 1700, z: 0}, max: {x: 905, y: 1700, z: 0}}` |
| X2 | an `Extents2d` and an `Extents3d` inside a returned object: `{min: {x, y}, max: {x, y}}` and `{min: {x, y, z}, max: {x, y, z}}` with the given values |
| K1 | a script queued `_.LINE 0,0 ` with `SendStringToExecute`; the command then waited for its next point |
| K2 | the next query was refused: `CIVIL3D.COMMAND_CONTEXT_TIMEOUT`, outcome `not_started`, message "The modal command did not start within 15 seconds; the script did not run. A command or prompt was waiting for input in Civil 3D (active command: LINE): finish it there, then try again." |

All 18 cases passed.

## Not covered

- The default rule (every copy of the last 3 days, then the first of each day): the rule was run
  with other numbers; its day arithmetic is covered by the plugin core tests only.
- Thinning in a folder on a real network drive (the UNC case reached a local disk and only showed a
  new copy and its reuse), and the size limit of the default folder.
- Two Civil 3D instances thinning at the same moment.
- The smoke cases after `F4` on this build (see above), and why `DBMOD` stayed 16 there.
