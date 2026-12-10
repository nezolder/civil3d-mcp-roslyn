# GIS exchange recipes: live check (059e520, 2026-12-10)

The first live run of the three GIS exchange recipes (`export_alignment_axis`,
`insert_georeferenced_images`, `draw_geojson_features`), and a look at Object Data next to
property sets.

## Setup

- Civil 3D 2025, Hungarian metric profile, Windows with regional format hu-HU, home test PC. AutoCAD
  Map 3D and AutoCAD Raster Design were loaded in that Civil 3D (`ManagedMapApi`, `AecPropDataMgd`
  in the process).
- The installed server and plugin were release build ea75e98, which does not hold these recipes.
  The recipe code of this branch was therefore sent as code with the parameters bound, not run by
  name.
- A new, empty throwaway drawing in a test folder, units metres, drawing coordinate system code
  `HD72/7Pa.EOV`. Test files were written into `_gis_cache\test` beside it: a 200 x 100 PNG with a
  world file, a 100 x 100 JPEG with a world file rotated by 30 degrees, a `source.json`, and a
  GeoJSON file in EPSG:23700 with six features (a polygon with a hole, a two-part line, a point with
  Z, a point with a null attribute, a feature without geometry, a GeometryCollection) and its
  `.source.json`.
- A test alignment (line, spiral, arc, spiral, line; stations 1000 to 1213.50) was made with
  `create_alignment_from_pis`, with one station equation added.
- The axis and image cases ran the code of 059e520. The GeoJSON write (G1, G2) ran the code just
  before two parsing changes of 059e520 (a GeometryCollection counted as unsupported instead of
  skipped, the wording of one warning); G3 and G4 ran the 059e520 code up to the point where the
  drawing would change.

## Results

| Case | What it showed |
| --- | --- |
| A1 axis export | 219 samples, the station equation and the drawing code written. Independent read: stations rising, largest gap 1.0, largest distance from `PointLocation` 0.07 mm, all four geometry points present. `DBMOD` stayed 0. |
| A2 end station | The first run wrote the end station rounded to 0.1 mm, 0.02 mm past the alignment's end. Stations are now written in full (`R` format); the second run's last sample is the end station exactly and replaced the first file with a warning. |
| A3 refusal | An `outputPath` naming an existing JSON file that is not an axis file was refused before anything was written. |
| G1 GeoJSON preview | Six objects, four layers, one property set definition, one MText listed; the drawing showed none of them afterwards. |
| G2 GeoJSON write | Saved with a backup. Read from the saved file: two closed polylines for the polygon (`ring`, `hole 1`), two polylines for the two-part line, two points (Z 101.25 kept), the source's attribution in all four layer descriptions and as MText. Every property set value had the right type and value: Integer, Real, TrueFalse, Text with accents, a name with `/` stored as `név_típus`, missing values empty. |
| G3 duplicate guard | Drawing the same file again on the same layers was refused (6 objects found). |
| G4 parsing | The feature without geometry is counted as skipped and the GeometryCollection as unsupported; one feature without a value for the layer template field gives a warning and the layer `GIS-PROBA-`. |
| I1 image preview | Blocked: Raster Design asked "Erasing Image ... detach the image?" when the preview took the attached images back, and Civil 3D waited until the question was answered at the PC. Two one-image probes showed the same with the image definition loaded before or after it was added to the dictionary, and with or without `AssociateRasterDef`. |
| I2 check only | With `checkOnly` the recipe read both world files, loaded both images outside the drawing and returned the planned corners; nothing changed (`DBMOD` 0, empty change list), no question. |
| I3 image write | Saved with a backup, no question. Read from the saved file: paths stored as `.\_gis_cache\test\...` and resolved to the files, sizes 200 x 100 and 100 x 100, both images at the bottom of the draw order, the attribution in the layer description and as MText. The corners equal the ones computed from the world files by hand, including the rotated image (to 0.1 mm). A plotted picture showed both images the right way up and the polygons on top. |
| P1 Properties palette | On the test pipe line the tester saw both: the property set `GIS_PROBA` with all its values on the Extended Data tab (Property Sets), and the Object Data table `GIS_PROBA_OD` as its own group on the main tab. |
| O1 Object Data | A table and a record made through `HostMapApplicationServices.Application.ActiveProject.ODTables` inside the MCP transaction were read back in the same call; a preview took both back completely (no table, no `IRD` application afterwards). One record was then kept on a test polyline for comparison. |

## Decisions taken from this run

- Attributes stay in property sets: they compile in CI from Autodesk's public package, take
  accented and long names, and were read back from the saved file. Object Data works through the
  transaction as well, but the Map 3D API has no public package, so a recipe using it cannot be
  compile-checked in CI.
- The image recipe loads every image before the drawing changes and offers `checkOnly` instead of
  `preview`.

## Not covered

- Export of these objects with `MAPEXPORT` (property sets are not exported directly according to
  Autodesk forum reports; not tested).
- `pointBlock`, `fields`, `allowRepeat` with a real repeat, large files, TIFF and BMP images,
  `.wld` world files, images outside the drawing folder (full paths).
- The recipes run by name: that needs a release that holds them.
- PCs without Raster Design (no question expected, not tested), and Raster Design's "Never Detach"
  setting.
