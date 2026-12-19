# Corridor lessons: region findings and loaded add-ins, live check (1046bf9, 2026-12-19)

Tested commits: `3fb6dc1` for the live smoke test and the first run of the check script, `1046bf9`
(branch of PR #63) for the second run. Only the server, recipes and guide changed, so the
installed plugin (`9fb6108`) was used and nothing was installed. Civil 3D 2025 on a Windows
development PC, with the generated drawing of the [live smoke test](../LIVE_SMOKE.md); no work
drawing was opened. Every call of the check script was a query.

## Live smoke test

`node scripts/live-smoke.mjs --start-civil` from the `3fb6dc1` checkout: 59 cases passed,
2 warnings, 0 failed. The warnings: `S1b` (server `3fb6dc1` against plugin `9fb6108`, expected
here) and the known `X4` (after switching back to the fixture drawing its `DBMOD` was 1; no save
was asked for). A first attempt the day before stopped because the start prompt for unsigned
files was not answered within ten minutes; nothing was written.

## `scripts/live-checks/corridor-lessons.mjs`

Run on the smoke drawing on port 8080. `DBMOD` was 1 before and after every call (from the smoke
test's switch back) and did not change.

| Case | `3fb6dc1` | `1046bf9` |
| --- | --- | --- |
| L1 target, L2 identity | pass | pass |
| L3 `corridor_region_inventory` | pass: one region, `listPosition` 0, no `REGION_ORDER` or `INEXACT_BOUNDARY` | pass, same |
| L4 `loaded_addins` defaults | pass, but nothing flagged although Grading Optimization was loaded (see below) | pass: 16 entries (13 from ApplicationPlugins bundles, 3 other), 5 flagged |
| L5 custom flag term | pass: the MCP plugin flagged by `Civil3dMcpPlugin` | pass |
| L6 with the installation folder | fail: about 450 entries, the reply was cut by the server for size and the script did not read the cut reply | pass: total 450, 50 listed, `counts` 112 runtime, 148 installation folder, 13 ApplicationPlugins, 3 other assemblies, 174 native modules |

**Found:** on this installation Grading Optimization was loaded from
`C:\ProgramData\Autodesk\ApplicationPlugins\groundforce2025.bundle`, with the assemblies
`AeccUiMgdTerrainOpt`, `AeccMgdTerrainOptData`, `AeccUiMgdPlatform`, `NLog` and a resource
assembly. The default flag terms of `3fb6dc1` (`GradingOptimization`, `Grading Optimization`,
`GradingOpt`), guessed from the product name, matched none of them. `1046bf9` flags by
`groundforce` and `TerrainOpt`, and all five were flagged. That this bundle is Grading
Optimization is concluded from its names (Likely); no product label was read.

Also changed in `1046bf9`: assemblies of the Windows desktop runtime (`WindowsBase`,
`PresentationCore`) were listed as `other` and are now counted as runtime; the recipe returns
`counts` by kind and origin over every entry; the script reads a reply cut for size and lists 50.

## Not covered

- `REGION_ORDER` and `INEXACT_BOUNDARY` were not provoked: the smoke corridor has one region.
  Building a baseline with regions out of order would be a write test.
- The native modules come back by file name only, so their origin is `unknown`. Among the
  `other` entries are Civil 3D's own stock subassembly library and two ObjectARX helper
  assemblies, which are not add-ins.
- The field report behind the flag (Grading Optimization loaded during large corridor writes,
  then `eAtMaxReaders` and fatal errors) was not reproduced.
