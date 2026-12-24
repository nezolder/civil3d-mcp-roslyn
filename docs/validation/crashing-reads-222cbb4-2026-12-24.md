# Reads that end Civil 3D: live check (222cbb4, 2026-12-24)

Run on a Windows development PC with Civil 3D 2025.2.6 (13.7.1458.0) on .NET 8.0.34 with the plugin of
`e1417e9`, in a drawing that the [live smoke test](../LIVE_SMOKE.md) had generated. No work drawing was
opened. `scripts/live-checks/preview-survivors.mjs --reads yes` read every property that Civil 3D
declares, in a query of its own, through an object opened for read; its name was printed first.

## Two properties end Civil 3D

| Read | What happened |
| --- | --- |
| `Point.IsHidden`, of the first point of a subassembly (`Subassembly.Points`) | A window "INTERNAL ERROR: !dbobji.cpp@8703: eNotOpenForWrite", then Civil 3D closes. No entry in the Windows event log. It is what had ended the [scan](preview-leftovers-55a73fb-2026-12-24.md) twice. |
| `Feature.IsEditable`, of a layout profile | `AccessViolationException` in `AeccFeatureUtils.isEditableDbFeature` (event 1026). The process does not end: it hangs without a window until it is stopped, and the call runs into its time limit. |

`IsHidden` of a link and of a shape, and the other properties of the point, read without trouble. So did
`IsEditable` of an alignment.

*Corrected on 2026-12-24:* this record first said the same of an assembly and a subassembly, and listed
five other kinds as read "without `IsEditable`". Only `Feature` and the types derived from it have the property
(alignment, profile, feature line, parcel segment, survey figure); none of those kinds does. The ground
profile was tried [later](script-guard-671b3ec-2026-12-24.md) and ends Civil 3D as well.

## All other properties could be read

| Object | Properties | Answered with an ordinary error |
| --- | --- | --- |
| Assembly | 29 | 1 |
| Subassembly, without `IsHidden` of the points | 135 | 2 |
| Alignment | 118 | 7 |
| Layout profile, without `IsEditable` | 76 | 15 |
| Ground profile, without `IsEditable` | 76 | 13 |
| Profile view | 59 | 1 |
| Sample line group | 37 | 2 |
| Sample line | 28 | 1 |
| Corridor | 113 | 3 |
| Surface | 564 | 1 |

The errors are ones a script can catch ("It is not a reference entity", "No support for this ProfileType
of profile" and the like). Of a list only the first item was read.
