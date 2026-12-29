# Live test records

Each file here records one test in a running Civil 3D 2025: what was run, on which commit, what
was proven and what stayed unverified. They are the evidence behind the statements in
[PROJECT_STATUS.md](../../PROJECT_STATUS.md), [CHANGELOG.md](../../CHANGELOG.md) and the
`validation_summary` of the recipes. A record is not rewritten later: it describes the build of its
date, and a newer record replaces its conclusions where the code changed.

- Files are named `<topic>-<commit>-<date>.md`; the commit is the tested one (a few early records
  name it only in their text).
- Every test ran on a throwaway copy of a drawing or on the generated drawing of the
  [live smoke test](../LIVE_SMOKE.md), never on a work drawing. The rules are in
  [CONTRIBUTING.md](../../CONTRIBUTING.md).
- The records name no client or project and hold no personal path. Branch names in the early
  records are those of the development branches of the time.
- The three generated-road records of 2026-12-12 and 2026-12-13 name the build id that the tested
  server and plugin reported. Those builds came from local commits whose author identities were
  replaced before publication, so the ids are not in this repository's history. According to the
  author of that work, each has a public commit with the same Git tree (the local commits are not
  public, so this was not checked here). The server and plugin source and the C# of every recipe
  at `c8a890d` are identical to `70e342b`, the last commit of that work; only documentation and
  tests changed in between.

  | Build id in the record | Public commit with the same tree |
  | --- | --- |
  | `d67e5bc` | `c70fd76` |
  | `174834f` | `2caeed7` |
  | `20428f9` | `c8a890d` |

| Date | Record | Tested commit |
| --- | --- | --- |
| 2026-12-29 | [Writes after a zoom: what DBMOD says and what is let through](view-only-changes-08184f8-2026-12-29.md) | `08184f8`, `20c218a` |
| 2026-12-28 | [Creating a corridor from given baselines and regions: live check](create-corridor-ac8ffc0-2026-12-28.md) | `ac8ffc0` |
| 2026-12-25 | [.NET objects left behind after a write: cause and live checks](left-over-objects-24d675b-2026-12-25.md) | `24d675b` |
| 2026-12-25 | [The hold in a drawing without an automatic corridor: live checks](collection-hold-subassemblies-54d790d-2026-12-25.md) | `54d790d` |
| 2026-12-25 | [The plugin holds the garbage collection after a write: live checks](collection-hold-3680de4-2026-12-25.md) | `3680de4` |
| 2026-12-25 | [Recipes that daily work asked for, and corridors rebuilt after a write: live checks](daily-work-recipes-6563254-2026-12-25.md) | `6563254` |
| 2026-12-24 | [Corridors whose subassembly files are missing, and the read recipes on a real model: live checks](missing-subassembly-files-b84a46a-2026-12-24.md) | `f1db6f6` to `9431a05` |
| 2026-12-24 | [Undo of a changed surface, and reads of an empty one: live checks](surface-undo-4ae0818-2026-12-24.md) | `4ae0818`, `e32b9b8`, `b38846e`, `4997043` |
| 2026-12-24 | [Corridor targets and design checks on the cases left out: live checks](corridor-and-design-cases-866794e-2026-12-24.md) | `a968053` to `866794e` |
| 2026-12-24 | [What Civil 3D keeps after an Undo, a preview and a failed script: live checks](kept-values-2e6cdaf-2026-12-24.md) | `2e6cdaf`, `b7ec8d8` |
| 2026-12-24 | [Reads that end Civil 3D are refused: live checks](script-guard-671b3ec-2026-12-24.md) | `671b3ec`, `8b13b4d` |
| 2026-12-24 | [Reads that end Civil 3D: live check](crashing-reads-222cbb4-2026-12-24.md) | `222cbb4` |
| 2026-12-24 | [Superelevation, template, as-built and LandXML recipes: live checks, with three runs before](design-checks-eec4fd4-2026-12-24.md) | `eec4fd4` |
| 2026-12-24 | [Write guard, settings that Civil 3D keeps: live check](write-guard-1da4411-2026-12-24.md) | `1da4411` |
| 2026-12-24 | [What a preview and a file read leave behind: live checks](preview-leftovers-55a73fb-2026-12-24.md) | `55a73fb` |
| 2026-12-24 | [Design profiles, corridor targets and frequency: live checks, with two failed runs before](profile-and-region-edits-310517e-2026-12-24.md) | `310517e` |
| 2026-12-24 | [The window that blocks Civil 3D, undo of the last write](blocking-window-undo-2d12926-2026-12-24.md) | `2d12926` |
| 2026-12-24 | [Write guard, objects a function hands out: live check](write-guard-e7e2940-2026-12-24.md) | `e7e2940` |
| 2026-12-24 | [Write guard, last builds of PR #70: live checks, with a failed build in between](write-guard-bbe6760-2026-12-24.md) | `bbe6760`, `97ef1c4` |
| 2026-12-23 | [Write guard, every call of a function: live check](write-guard-1226934-2026-12-23.md) | `1226934` |
| 2026-12-22 | [Write guard for queries and previews, ten-sheet plot: live check](write-guard-a696440-2026-12-22.md) | `a696440` |
| 2026-12-19 | [Corridor lessons: region findings and loaded add-ins, live check](corridor-lessons-1046bf9-2026-12-19.md) | `1046bf9` |
| 2026-12-18 | [Setting-out points and moves in a preview: live check](stakeout-preview-move-be07ea8-2026-12-18.md) | `be07ea8` |
| 2026-12-13 | [Generated road and first DBMOD reading after switching back](live-smoke-20428f9-2026-12-13.md) | `20428f9` |
| 2026-12-12 | [Generated road and earthwork, three complete runs with X4 warnings](live-smoke-174834f-2026-12-12.md) | `174834f` |
| 2026-12-12 | [Generated road and volume tests, three incomplete runs](live-smoke-d67e5bc-2026-12-12.md) | `d67e5bc` |
| 2026-12-10 | [GIS exchange recipes: live check (059e520, 2026-12-10)](gis-exchange-recipes-059e520-2026-12-10.md) | `059e520` |
| 2026-12-08 | [Long tables and results in a file: live check (93d2f0c, 2026-12-08)](result-files-93d2f0c-2026-12-08.md) | `93d2f0c` |
| 2026-12-05 | [Prebuilt release package: install and live smoke (fac04e7, 2026-12-05)](release-package-fac04e7-2026-12-05.md) | `fac04e7` |
| 2026-12-04 | [Compact server replies: live check (a7da90c, 2026-12-04)](compact-replies-a7da90c-2026-12-04.md) | `a7da90c` |
| 2026-12-02 | [Fixed-primitive alignment replacement run by name: live check (27dfca4, 2026-12-02)](fixed-primitive-run-by-name-27dfca4-2026-12-02.md) | `27dfca4` |
| 2026-11-30 | [Corridor recipes, out-of-range hint and status fields — live check (3aa3ead, 2026-11-30)](log-review-recipes-status-3aa3ead-2026-11-30.md) | `3aa3ead` |
| 2026-11-30 | [Reading a saved drawing and switching drawings: live smoke run (f79c6b6, 2026-11-30)](drawing-targets-f79c6b6-2026-11-30.md) | `f79c6b6` |
| 2026-11-30 | [Reading another drawing and switching drawings: live probe (ee1db63, 2026-11-30)](drawing-probe-ee1db63-2026-11-30.md) | `ee1db63` |
| 2026-11-30 | [Backup reuse and thinning, extents, busy command name — live check (105f75d, 2026-11-30)](backup-reuse-thinning-105f75d-2026-11-30.md) | `105f75d` |
| 2026-11-25 | [Section view group station range — live check (cd55b87, 2026-11-25)](section-view-group-range-cd55b87-2026-11-25.md) | `cd55b87` |
| 2026-11-25 | [Code set labels on section views made through the API (2026-11-25)](section-view-code-set-labels-2026-11-25.md) | in the text |
| 2026-11-25 | [Save until clean, corridor read recipes and API notes: live run (2026-11-25)](save-settle-corridor-recipes-61555b5-2026-11-25.md) | `61555b5` |
| 2026-11-25 | [Preview receipt after 3D polylines, live check (2026-11-25)](preview-receipt-7d6b2d0-2026-11-25.md) | `7d6b2d0` |
| 2026-11-24 | [Recipes from the street renovation findings: live validation](street-recipes-d6eb7e8-2026-11-24.md) | `d6eb7e8` |
| 2026-11-24 | [Saved-file readback and TIN point delete: live validation](readback-and-tin-delete-3f7b8e8-2026-11-24.md) | `3f7b8e8` |
| 2026-11-24 | [Live smoke test, first live runs (2026-11-24)](live-smoke-e0b17ec-2026-11-24.md) | `e0b17ec` |
| 2026-11-24 | [Change list, preview and session token: live validation](change-list-preview-token-7bc79cd-2026-11-24.md) | `7bc79cd` |
| 2026-11-11 | [Operational safety from the architecture review: live validation](operational-safety-3eeec27-2026-11-11.md) | `3eeec27` |
| 2026-11-10 | [Reliability fixes from the architecture review: live validation](reliability-fixes-9ac927e-2026-11-10.md) | `9ac927e` |
| 2026-11-09 | [Survey row station candidates in dense junctions: live validation](survey-row-candidates-06e7387-2026-11-09.md) | `06e7387` |
| 2026-11-09 | [Cross-section sheets from a view template: live validation](section-sheets-template-placement-2026-11-09.md) | in the text |
| 2026-11-03 | [Survey row station candidates live validation](survey-row-candidates-fd147bf-2026-11-03.md) | `fd147bf` |
| 2026-11-02 | [Sample line rename live validation](sample-line-rename-6950723-2026-11-02.md) | `6950723` |
| 2026-10-08 | [Persistent volume surface and bounded volumes: Civil 3D 2025 validation](volume-recipes-b7c09a3-2026-10-08.md) | `b7c09a3` |
| 2026-10-08 | [Offset station locking: Civil 3D 2025 validation](offset-station-lock-a3dc595-2026-10-08.md) | `a3dc595` |
| 2026-10-08 | [Alignment recipes and SDK update: Civil 3D 2025 validation](alignment-recipes-f740b4c-2026-10-08.md) | `f740b4c` |
| 2026-10-06 | [Result serialization: Civil 3D 2025 validation](result-serialization-b75e765-2026-10-06.md) | `b75e765` |
| 2026-10-05 | [Script diagnostics retest — Civil 3D 2025](script-error-diagnostics-retest-2026-10-05.md) | in the text |
| 2026-10-05 | [Civil 3D 2025 script error diagnostics validation](script-error-diagnostics-2026-10-05.md) | in the text |
| 2026-10-05 | [Script cancellation — Civil 3D 2025 live validation](script-cancellation-2026-10-05.md) | in the text |
| 2026-10-05 | [Script cache validation — Civil 3D 2025](script-cache-2026-10-05.md) | in the text |
| 2026-10-05 | [Named write recipe and populated-read live validation](run-by-name-live-write-2026-10-05.md) | in the text |
| 2026-10-05 | [Retest of 9324388 in Civil 3D 2025](run-by-name-9324388-2026-10-05.md) | `9324388` |
| 2026-10-05 | [Await rejection: Civil 3D 2025 validation](await-rejection-91c55ad-2026-10-05.md) | `91c55ad` |
