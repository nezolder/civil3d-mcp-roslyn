# Setting-out points and moves in a preview: live check (be07ea8, 2026-12-18)

Tested commit: `be07ea8` (branch of PR #61). Server and plugin built from that commit; the plugin
was installed for the test only and the previous one restored afterwards. Civil 3D 2025 on a
Windows development PC, with the generated drawing of the [live smoke test](../LIVE_SMOKE.md);
no work drawing was opened.

## Live smoke test

`npm run smoke:live -- --start-civil` with the candidate plugin: 60 cases passed, 1 warning,
0 failed; the generated-road checks 23 of 23. The warning is the known `X4` (after switching back
to the fixture drawing its `DBMOD` was 1; no save was asked for). The smoke test's preview cases
(among them the 3D polylines that once left a false count) passed with the new owner check, so the
check gave no false alarm there.

## `scripts/live-checks/stakeout-and-preview-move.mjs`

Run on the smoke drawing on port 8080. The first two runs stopped in the check script itself, not
in the recipe:

- `S4` asked the profile for an elevation at the alignment's end station, which lies 0.5 mm beyond
  the design profile's end (370.3925 against 370.392; the profile was drawn to a rounded end). The
  recipe returned no elevation there, as written at that commit.
- `S5` took the key point at the middle of the curve for an interval point.

With these two checks corrected in a local copy of the script (the corrections are in the commit
after `be07ea8`), the third run passed `S1` to `S10`:

| Case | Result |
| --- | --- |
| S4 centreline with design profile | 35 points; names `BegOfAlign`, `PVI`, `TanTan`, `BVC`, `EVC`, `EndOfAlign`; X, Y and Z equal to `Alignment.PointLocation` and `Profile.ElevationAt` read separately |
| S5 test alignment with one curve (R 50) | 22 points; tangent points on the expected line, chord lengths between neighbouring points on the arc as computed from the radius, both within 1 mm; the curve's PI as its own row (`CPI`, X 1100, Y 1650, station 100.00) |
| S6 corridor feature line `ETW` | 44 points in 2 pieces (left and right); at 14 built stations offset and elevation equal to `corridor_points_by_code`; `side: "left"` gave the 22 left points only |
| S7 CSV view | header and one line per point, decimal points |
| S9-S10 preview moving a line to paper space with `AssumeOwnershipOf` | during the script the line was in paper space; after the preview it was back in model space, listed there, and `DBMOD` was 0; the receipt said `rolledBack: true`, which agrees |

**Found:** at the middle of the circular curve Civil 3D reports a geometry point whose type has no
name in the 2025 API (`AlignmentGeometryPointStationType` value 285), so the recipe named it
`285`. The recipe now names such a point `MidCurve` when it lies at the middle of a circular curve
and `GeometryPoint<number>` otherwise; and within 1 mm outside the profile it uses the profile's
end elevation. Both changes came after this run and are checked offline only.

## Not proven

- The move that a field report described (objects moved between model space and a layout with
  `AssumeOwnershipOf` staying in the open drawing after a preview) did not happen here with a
  single line. The owner check was therefore not seen to raise an alarm live; only that it raises
  none when the move is taken back. What made the move stay in the field case is not known.
- Superelevation critical stations: the smoke drawing has no superelevation.
- Spirals and feature lines with real gaps (break marks, regions apart).
- Whether reading another drawing with `drawingFile` changes the `DBMOD` of other open drawings.
