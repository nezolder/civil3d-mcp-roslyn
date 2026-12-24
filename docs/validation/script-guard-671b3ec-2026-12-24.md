# Reads that end Civil 3D are refused: live checks (8b13b4d and 671b3ec, 2026-12-24)

Tested on the branch of PR #77, on a Windows development PC with Civil 3D 2025.2.6 (13.7.1458.0) on
.NET 8.0.34, with the generated drawing of the [live smoke test](../LIVE_SMOKE.md). No work drawing was
opened. Each plugin was built from the named commit and installed with Civil 3D closed. How the two
reads were found is in the [check on `222cbb4`](crashing-reads-222cbb4-2026-12-24.md).

## Live smoke test (`8b13b4d`, `npm run smoke:live -- --start-civil`)

60 passed, 1 warning (`X4`, known: `DBMOD` 1 after switching back), 0 failed. It was not repeated on
`671b3ec`, which adds one refused member and the use of a member in a pattern.

## The refusals (`scripts/live-checks/write-guard-and-plot.mjs --sheets 2 --rounds 1`)

29 of 29 cases passed on `8b13b4d`, 30 of 30 on `671b3ec`. New since `1da4411`:

| Case | Script | Result |
| --- | --- | --- |
| G9 | query, `Points[0].IsHidden` of a subassembly | refused before it runs |
| G9p | preview, the same through a subassembly open for read | refused before it runs |
| G9w | preview, the same through a subassembly open for write | runs, `false`, nothing left |
| G10 | query, `IsEditable` of a layout profile | refused before it runs |
| G10i (`671b3ec`) | query, `Feature.IsEditableFeature` with the profile's id | refused before it runs |
| G10w | query, `IsEditable` of an alignment | runs, `true` |

In the refused scripts the read stands behind a condition that is never met.

## Which reads end Civil 3D (`preview-survivors.mjs --reads yes --member ...`)

These reads go through reflection, which the script guard does not see.

| Read | Opened for | Result |
| --- | --- | --- |
| `Points[0].IsHidden` of a subassembly | write, in a preview | `false`, no error |
| `IsEditable` of a ground profile | read | ends Civil 3D |
| `IsEditable` of a layout profile | write, in a preview | ends Civil 3D |
| `Feature.IsEditableFeature`, id of a layout profile | - | ends Civil 3D |
| `IsEditable` of a feature line | read | `true`, no error |
| `Feature.IsEditableFeature`, id of a feature line | - | `true`, no error |

"Ends" is each time the same: `AccessViolationException` in `AeccFeatureUtils.isEditableDbFeature` (event
1026), and a process that hangs without a window until it is stopped.

## Not covered

- `IsEditable` of a parcel segment, a survey figure and the automatic feature lines. It is allowed there.
- A pattern (`part.Points[0] is { IsHidden: true }`) live; it is refused in the offline tests.
- Reads through reflection or `dynamic`: they are not refused.
