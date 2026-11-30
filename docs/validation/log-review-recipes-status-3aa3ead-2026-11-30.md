# Corridor recipes, out-of-range hint and status fields — live check (3aa3ead, 2026-11-30)

Civil 3D 2025 with its metric profile, Windows with regional format hu-HU, plugin and server both
built from a worktree at 3aa3ead (`status`: plugin commit 3aa3ead, not dirty,
`buildMatchesServer` true). The candidate plugin was installed for the test with no Civil 3D
running and the previous bundle was put back afterwards (DLL hash equal to the one before). The
instance used its own backup folder, backup index and journal under the test folder.

Drawing: the generated drawing of the live smoke test (`mcp_smoke.dwg`) after a full smoke run, so
it held the ground surface, the centerline (370.392 long), the design profile (3 PVIs, a 60 m
curve at the middle one), 20 sample lines and the `BasicLane` corridor (21 built stations).

The cases were run once by a driver written for this pull request (`scripts/pr42-live.mjs` at
3aa3ead, removed before the merge), pinned to the test instance by its port. Every call carried
`expectedDrawing`; writes used `requireClean: false`, and the saved ones `backup: true`. One
comparison of the driver (case R5) was corrected before the run, see there. No call was sent twice.

## Smoke run

The first `npm run smoke:live -- --start-civil` stopped at `S2`: its query went out 3 seconds
after the drawing opened, before the one click a freshly started Civil 3D window needs, and was
refused with "The modal command did not start within 15 seconds; the script did not run". Nothing
was written. After the click `status` showed the drawing active with `dbmod` 0 and
`activeCommand` `null`, and the smoke was run once more against the same instance (`--port`):
**36 passed**, 0 warnings, 0 failed, 0 not run (`S1` to `E1`, including `F1`–`F7`, the preview,
rollback, `requireClean`, idempotency and guard cases). The stop at `F4` seen in the previous live
check (`DBMOD` 16 after three extra saves, `backup-reuse-thinning-105f75d-2026-11-30.md`) did not
occur; its cause is still unknown.

## Status: modified mark and active command

| Case | Result |
| --- | --- |
| S1 | after a saved write (`dbmodAfter` 0): `status` `dbmod` 0, `activeCommand` `null`; `DBMOD` read by a query 0 |
| S2 | after an unsaved write (`dbmodAfter` 1): `status` `dbmod` 1; query 1 |
| S3 | after saving again: `status` `dbmod` 0; query 0; the drawing passed a clean check |
| A1, A2 | a script queued `_.LINE 0,0 `; the next `status` (no command sent to Civil 3D) showed `activeCommand` `LINE`, `dbmod` 0 |

## Hint for out-of-range stations and points

| Case | Script | Result |
| --- | --- | --- |
| H1 | `Alignment.PointLocation` beyond the end | `PointNotOnEntityException`, message carries the hint |
| H2 | `Alignment.StationOffset` for a point before the start | `PointNotOnEntityException`, hint |
| H3 | `Profile.ElevationAt` beyond the end | `ArgumentException` "Value does not fall within the expected range", hint |

## `corridor_points_by_code` (read-only)

| Case | Result |
| --- | --- |
| P1 | every built station, no filter: 21 stations, 168 points, codes `Crown`, `Crown_SubBase`, `ETW`, `ETW_SubBase`, points on both sides, no limit reached. The driver also required a `profileElevation` at every station and failed: see below |
| P2 | the rarest code (`Crown`) and `side: left`: 42 points, all with that code, none right of the baseline (the crown lies on it), as many as in the unfiltered read; `pointCodesFound` not narrowed |
| P3 | stations 25.01 and 37.5: 25.01 read at built station 25 (`requestedStation` kept); 37.5 in `stationsNotBuilt` with built stations 25 and 50 around it |
| P4 | shapes: `Pave1` with area 0.72 on each side |
| P5 | station 180: the same 6 points (codes, offset, elevation) as an independent read through `AppliedAssembly` |
| P6 | `DBMOD` 0 before and after the reads |

P1: the last built station is 370.3925 (the alignment ends at 370.3924935), the design profile ends
at the rounded 370.392 used when the smoke fixture drew it. That station is 0.0005 past the
profile's end, where `Profile.ElevationAt` throws (case H3), so the recipe returns
`profileElevation` `null` there as documented. Every other built station lies within the profile.
The driver's check was too strict; the usage note now mentions this case.

## `rebuild_corridors` (write)

| Case | Result |
| --- | --- |
| R2 | defaults, corridor up to date: `rebuiltCount` 0, named in `skippedUpToDate` |
| R3 | the alignment's handle as a corridor handle: refused, "A corridor handle does not resolve to a corridor in this drawing." |
| R4 | the middle PVI of the design profile raised from 104.2 to 104.45 (unsaved write): the corridor was out of date afterwards, and `corridor_points_by_code` reported `corridorOutOfDate` true |
| R5 | defaults, saved with backup: `rebuiltCount` 1, `wasOutOfDate` true, `outOfDateAfter` false, 21 built stations before and after, `corridorsStillOutOfDate` empty, receipt committed and saved, backup copy on disk, `dbmodAfter` 0; afterwards `corridor_points_by_code` reported `corridorOutOfDate` false and the `Crown` point at station 180 at the profile's elevation 104.2922 (`elevationToBaseline` 0) |
| R6 | `onlyOutOfDate: false` on the up-to-date corridor with `preview: true`: rebuilt in the preview (21 stations), not committed, `DBMOD` 0 before and after |

R5 also compared the highest point at station 180 after the rebuild with the read taken in R4
(after the PVI edit, before the rebuild) and failed: both were 104.2922. The profile at station 180
was 104.0631 before the edit and 104.2922 after it (worked out from the PVIs; the driver's
corrected check, against the read before the edit, passed). So the points of the out-of-date
corridor were already read at the changed profile's elevation, 0.229 above the build. The driver's
expectation was wrong, not the rebuild. With `BasicLane` the shape does not depend on the profile,
so this test cannot tell whether a rebuild changes anything else. The usage notes of the corridor
reading recipes and of `rebuild_corridors` now say this.

## `set_sample_line_group_sources` (write)

| Case | Result |
| --- | --- |
| G1 | preview without changes: both sources listed (ground surface sampled, corridor not), nothing changed, `DBMOD` 0 before and after |
| G2 | a code set style that does not exist: refused before any change |
| G3 | the corridor source switched on, saved with backup: reply shows the switch, receipt added 20 corridor sections, 20 → 40 sections, 0 → 20 corridor sections, a second listing shows it sampled; style unchanged |
| G4 | a section style given for the corridor source: refused (a corridor source takes a code set style) |
| G5 | the corridor source switched off again, saved: back to 20 sections, 0 corridor sections |

## Not covered

- Setting a style that exists on a source (G3 and G5 left the style empty), and the refusal of a
  style for a pipe network or grading source (the drawing has neither).
- `rebuildOutOfDateSurfaces` (no other surface was out of date), several corridors, a corridor
  taking targets from another, a corridor with several baselines or regions.
- Whether a rebuild changes the shape of an out-of-date corridor (see R5).
- `activeCommand` for a transparent command or a nested prompt, the hiding of the plugin's own
  commands (`status` is taken while Civil 3D is idle), and the status fields with several
  instances.
