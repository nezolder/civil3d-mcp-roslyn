# Creating a corridor from given baselines and regions: live check (ac8ffc0, 2026-12-28)

On a Windows PC with Civil 3D 2025.2.6 in Hungarian, plugin release `f82fb3a` and the server of `ac8ffc0` (no plugin code
changed between them). The only drawing was the generated one of the [live smoke test](../LIVE_SMOKE.md), which had made
it right before, from the working copy that became `ac8ffc0`, and passed (59 cases, 2 known warnings: S1b, builds that
differ on purpose, and X4).

`scripts/live-checks/create-corridor.mjs`: 22 passed, none failed. What it measures comes from its own code, not from the
recipe, in the open drawing and, for the first corridor, in the saved file.

| Case | Result |
| --- | --- |
| Three regions on an alignment with two assemblies, spacing 10, 5 and the drawing's default, a gap of 20 | stations to the last digit, widths of every section inside each region, axis heights equal to the design profile, spacing kept |
| Two surfaces, by link code, one with the corridor extents as boundary | codes, overhang and boundary as given; area of the bounded one 2608.7, worked out from lengths and widths 2623.1 |
| An alignment and a feature line as baselines of one corridor | both built; the feature line baseline runs from 0 to the length of the line |
| Code set style and surface style by name, lanes with targets | styles set; the four empty target slots listed |
| Preview | nothing stayed, drawing not marked modified |
| Undo | the corridor was gone |
| Eight wrong inputs: name in use, overlap, past the profile, station not a number, assembly without a part, feature line with a profile, code that is not built, far too many sections | refused, the number of corridors and surfaces unchanged |

Seen on the way:

- The region left at the drawing's default spacing showed the curve rule `CurveByCurvature` in the open drawing and
  `CurveAtIncrement` in the saved file. Regions with a spacing given read the same in both. It is the behaviour already
  known from `set_corridor_region_frequency`.
- At a station that two regions share, `AppliedAssemblies.GetItemAt` of the second region answered with the section of the
  first one. A check of a region has to look inside it.
- Codes of stock subassemblies follow the language of the installation. The first run of the check asked for `Top` and was
  refused.

**Not verified:** assemblies with Subassembly Composer parts or an offset assembly, a missing part file, referenced
alignments, feature line codes in a surface, a layer other than `0`, a large model, and other languages of Civil 3D.
