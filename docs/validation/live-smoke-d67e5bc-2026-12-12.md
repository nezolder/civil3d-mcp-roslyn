# Generated road and earthwork checks on d67e5bc

**Three failed runs.** These are the results of a local test on December 12,
2026. They apply to commit `d67e5bc17709d6f4915f51b57b181323989c8021`. Changes
made in response require a new live check.

## Environment and evidence

- Civil 3D 2025.2.6, Hungarian metric profile, hu-HU, stock metric template,
  Node.js 26.15.0. The portable server and the loaded plugin matched the
  release manifest. Three separate generated drawings were used.
- Each run used `--start-civil --earthwork`. The 28 engineering controls are
  a subset of the full step list. Missing dependent steps have no step row.
  A stopped run can also have explicit skipped rows.
- Reviewed the three machine reports, selected journal rows, command output
  and separate measurements provided by the local tester. Recomputed the
  control counts, six sampled positions and elevations, curve midpoint, lane
  slopes and earthwork from the reported data. No DWG was supplied.
- The tester reported restoring all nine files of the original `78cc257`
  plugin, with the original server unchanged. Live data came exclusively from
  generated drawings.

| Run | Controls passed | Steps passed / warnings / failed / skipped | Failure | Exit |
| --- | ---: | --- | --- | ---: |
| 01 | 2/28 | 6 / 0 / 1 / 33 | V2 failed to create the volume | 1 |
| 02 | 23/28 | 60 / 1 / 1 / 0 | R15 failed. R16, R16a, R17 and R18 were missing. X4 warned. | 1 |
| 03 | 3/28 | 7 / 0 / 1 / 32 | V3 committed a polyline but failed to save | 1 |

## Results from run 02

F4 created one surface profile and one profile view. The runner saw a successful
save. It did not independently verify the reopened view or its bands. R5 checked
the last of 20 sample lines. R11a found no material list. R10 and D2 confirmed
the three-PVI design controls and the geometry key on the active drawing and
the W2 backup. The midpoint on the 60 m vertical curve was 104.1392535 m.
Using the rounded PVI stations and the two tangent grades gives 104.139253548 m.

R11 and D3 sampled stations 25, 50 and 75 at offsets −3 and +3 m. The two
stored pages contained four and two rows. The filtered right offsets kept
indices 1, 3 and 5. At the reported precision all six XY pairs agreed with
independent tangent projection within 0.000001 m. Axis and terrain heights
agreed within 0.00000004 m. These errors measure agreement with the generated
case, not survey accuracy.

R12 and D4 identified one baseline, one region and 21 built stations. The
assignment keys matched. R12a returned raw key `50.000000000000085` at
offset +3 m and the strict predecessor `50`. The exact lookup correctly
reported `notBuilt`. R13 found one profile consumer. R14 found no mappings
or transitions. Populated assignments remain untested here.

V2, V5 and D5 agreed with independent integration over the 160 grid cells.
The difference is `(X − 1220) / 100` over a 400 by 160 m rectangle.
Each square has an area of 100 m². Balances use fill minus cut with cut
factor 1.2 and fill factor 0.9.

| Area | Cut m³ | Fill m³ | Balance m³ | Adjusted balance m³ |
| --- | ---: | ---: | ---: | ---: |
| Full grid | 38,720 | 25,920 | −12,800 | −23,136 |
| West square | 120 | 0 | −120 | −144 |
| East square | 0 | 80 | 80 | 72 |
| Both squares | 120 | 80 | −40 | −72 |

W0a and W0b rejected invalid inputs without commit or save. W0b reported
20 crossings and 13 planned additions. W1, W3 and W10 left no test edits
behind. W6a matched the save receipt, W7 refused a duplicate key and W8
rebuilt the corridor. W9 and E1 observed a clean fixture.

## Corridor observations from run 02

F7 reported a current corridor inside its transaction. R9, R12a and the W2
backup showed an out-of-date corridor. R15 combined several checks in one
error with no individual values. The exact failed condition and the event
that changed freshness remain unknown.

Separate diagnostics after W8 found a current corridor in both the active
and saved drawing. They establish the following facts without changing the
official result of run 02.

- The `Crown` and `ETW` filter matched no points in five sections. The two
  upper links at station 25 joined `Tető` to `FSSz`. Each link carried
  `Tető` and `Burkolat`. The lower layer had separate `_Ágyazat` labels.
- The two sides measured 3.60 m with a drop of 0.072 m, an outward grade of
  −2%. The deliberate right reference of −1% yielded only one deviation of
  −1 percentage point. The varying CubicOut reference at its midpoint was
  −2%. The `Tető` overlap rule evaluated one station, `Top` evaluated zero.
- Four matching tables were reported. Independent XY comparison found zero
  movement. Both old R18 comparisons reviewed zero sides and reported two
  unknown sides with reason `pending`. A null maximum shift cannot certify
  zero movement. Baseline and region `NeedsProcessing` were true at the
  same time as `IsOutOfDate` was false. The [2025 API reference](https://help.autodesk.com/cloudhelp/2025/ENU/Civil3D-API/files/html/bd8fb159-c2ae-f5f8-c0bb-64c08611ec27.htm)
  identifies the two flags as rebuild participation switches. The old
  comparison treated enabled regions as pending.

After X3 switched back to the fixture, X4 and a later read showed DBMOD 1.
The local tester saved the verified fixture separately. Later DBMOD was
zero and the read-only backup hash was unchanged. The cause remains open.
Similar observations predate this build in the [December 5](release-package-fac04e7-2026-12-05.md)
and [December 8](result-files-93d2f0c-2026-12-08.md) records.

## Two different write failures

**01 / V2.** `TinVolumeSurface.Create` threw `System.ArgumentException` with
`Fail to create a surface.` The receipt had `committed=false`, `saved=false`,
DBMOD 0 → 0. Both current TINs had 189 points and 320 triangles. Three
diagnostic differences were −1.2, 0 and +0.8 m. Thirteen diagnostic previews
did not commit. The original code later succeeded in preview. Its recorded
hash was the same in all three official runs. The latter two saved successfully.
Neither a style change nor a retry is an established fix.

**03 / V3.** A write with the same code hash as the successful V3 in run 02
returned `CIVIL3D.SAVE_FAILED` and `eFileAccessErr`. The receipt recorded
`committed=true`, `saved=false`, one added object and DBMOD 0 → 1. Memory
held one closed 100 m² rectangle. The original file held no such boundary.
The tester preserved the rectangle in a separate disposable copy and checked
its vertices, area and volumes. Repeating the edit could create a duplicate.

A separate save and native QSAVE also failed. The local checks did not
identify a separate writer. A later WBLOCK reported `eAtMaxReaders`. That
is a separate observation and does not establish a cause for the original
save failure. The [Autodesk guidance](https://www.autodesk.com/support/technical/article/caas/sfdcarticles/sfdcarticles/one-or-more-objects-in-this-drawing-cannot-be-saved-to-the-specified-format-The-operation-was-not-completed-and-no-file-was-created-Error-when-saving-file-in-Civil-3D.html)
recommends checking command history for object-specific errors. None was
identified here.

## Follow-up

Use the [live smoke instructions](../LIVE_SMOKE.md) with a new matching
build. Test the road controls on their own, then test the full sequence
on a separate fresh fixture. Keep each result distinct. A later passing
run is evidence of that run alone. V2, V3 and X4 still need native checks.
