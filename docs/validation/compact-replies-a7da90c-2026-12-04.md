# Compact server replies: live check (a7da90c, 2026-12-04)

The live test of the shorter replies of PR #48 (status, write receipt, `api_lookup`, recipe list
and search), through the server built from this branch.

## Setup

- Civil 3D 2025, Hungarian metric profile, Windows with regional format hu-HU, home test PC. No
  other Civil 3D was running.
- Server built at a7da90c in a separate worktree. The installed plugin was 30d4b55 (main); this
  branch changes no plugin code, so nothing was installed.
- `npm run smoke:live -- --start-civil` made the throwaway drawing `mcp_smoke.dwg` in a Civil 3D
  of its own (template `_Autodesk Civil 3D (Metric) NCS.dwt`). Each start asked once about the
  unsigned plugin DLL ("load once").
- `node scripts/live-checks/compact-replies.mjs --port <port> --drawing <mcp_smoke.dwg>` then ran
  once in that Civil 3D.

## Smoke run

42 cases: **40 passed, 2 warnings, 0 failed** (58.7 s). Warnings: `S1b` (plugin and server from
different builds, expected) and `X4` (`DBMOD` 1 after switching back to the test drawing, seen
before). Every write of the run went through the compact receipt, including `X1`, whose receipt
no longer names the drawing it ran in.

## Compact reply check

Each reply was read compact (the default) and with `view: "full"`.

| Case | What it showed | Compact / full characters |
| --- | --- | --- |
| K1 status | The instance on the pinned port: active drawing the smoke drawing, the backup copy opened by the switch cases listed under `otherOpenDrawings` with `isReadOnly: true`, `buildMatchesServer` false with `pluginBuild` kept, `features` and warnings equal to the full reply, no port, process id, start time or `openDrawings` left. | 1350 / 1896 |
| K2 identity | `Database.Filename` and `FingerprintGuid` of the smoke drawing. | |
| K3 receipt | A preview guarded with that identity: `preview` true, `committed` and `saved` false, rolled back, no change, without `drawing` and `fileBytes`; `DBMOD` the same before and after (1, left by `X4`). The receipt came in the text reply; `structuredContent` carries it only on errors. | |
| K4 api_lookup | "Alignment StartingStation": the same types and members as the flat list. With one match the grouped reply is one character longer. | 174 / 173 |
| K5 list | The same 50 recipes, without the evidence fields. | 15023 / 33835 |
| K6 search | "alignment": the same 20 recipes. | 6595 / 12130 |

## Not covered

- The server of this branch with a newer plugin build.
- A receipt that names another drawing, a reused backup or a stopped save settle in live Civil 3D
  (offline tests only).
- Whether assistants work as well with the shorter replies, and the token saving in real sessions.
