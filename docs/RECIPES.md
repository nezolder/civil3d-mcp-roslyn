# Recipe list

Every recipe in the catalogue, by category. A recipe is a reviewed C# template in
`skills/<category>/<name>.skill.md`; an assistant finds it with `civil3d_skills` (`search`, `list`,
`get`) and runs it by name through `civil3d_query` (**read**) or `civil3d_execute` (**write**) with
bound parameters, or fetches the code and adapts it. How search, the parameter card and running by
name work is in [SKILL_CATALOG.md](SKILL_CATALOG.md).

A **read** recipe runs in a transaction that is never committed. A **write** recipe changes the
drawing and goes through the write inputs described in [WRITE_SAFETY.md](WRITE_SAFETY.md). What each recipe was
tested on is in its own file (`validation_summary` and notes) and in
[PROJECT_STATUS.md](../PROJECT_STATUS.md); a recipe that compiles is not thereby proven in Civil 3D.

`tests/skills/documented-counts.test.mjs` compares this list with the `skills/` folder, so a recipe
cannot be added or removed without its row.

See [template conventions](TEMPLATES.md) before choosing styles, codes,
survey keys or sheet dimensions for a different drawing.

## Drawing, pictures and files

Folder `skills/drawing/`.

| Recipe | Access | What it does |
| --- | --- | --- |
| `compare_with_template` | read | Compare the drawing's layers, text, dimension and line styles, Civil 3D styles, label styles, object layers and units with a template or reference DWG read from disk, and list what differs, what the template does not know and what is missing from the drawing |
| `drawing_info` | read | Get comprehensive information about the active Civil 3D drawing, or about a saved DWG read with drawingFile |
| `hatch_inventory` | read | List the hatches of model space by layer with their areas, name the ones Civil 3D gives no area for and the ones drawn twice, and optionally save their outlines, also from a saved DWG with drawingFile |
| `loaded_addins` | read | List the add-ins loaded into this Civil 3D session (.NET assemblies and ObjectARX modules outside the installation and runtime folders) and flag those whose name or path matches given terms, before a large corridor write |
| `plot_layouts_to_pdf` | read | Checks the page setup of sheets (device, paper size, plot style table, scale) and plots each one to its own PDF file with exactly that setup, reporting the files written |
| `plot_view_image` | read | Returns a picture of the model space or of a sheet as it would be plotted (extents or a window), so the assistant can look at the drawing |
| `saved_drawing_readback` | read | Read the saved DWG file itself in a separate database, without opening it in the editor, and compare chosen objects and counts with the open drawing; the independent readback after a save |
| `selected_objects_summary` | read | Summarize the currently preselected objects by type and layer with a bounded sample |
| `switch_drawing` | write | Open a DWG or bring an already open drawing to the front, once the call has ended; opens read-only unless asked otherwise, never closes a drawing, and the receipt names the drawing that is active afterwards |

## Surfaces and volumes

Folder `skills/surfaces/`.

| Recipe | Access | What it does |
| --- | --- | --- |
| `as_built_check` | read | Compare as-built survey points (AutoCAD points, survey blocks, also inside xrefs or in a separate DWG, and COGO points) with a design surface, list the height deviations against tolerances with statistics by code, layer or station range, and optionally check the offset of an edge from its alignment |
| `bounded_volumes` | read | Read cut, fill and net volumes of an existing TIN volume surface inside labelled closed polyline boundaries, such as one per structure |
| `compare_surface_elevations` | read | Compare two existing TIN surfaces at explicit bounded XY control points with coverage and signed elevation statistics |
| `create_breaklines_from_survey_strings` | write | Join surveyed points that run along the road (kerb, edge, ditch lines) into 3D polylines, grouped by layer or by a point code, skipping ties that are too long or jump sideways, and optionally add them to a TIN surface as one separate breakline group |
| `create_tin_surface` | write | Create a new TIN surface and optionally add 3D points to it |
| `create_tin_volume_surface` | write | Create a persistent TIN volume surface between an existing base and comparison surface with cut and fill factors |
| `delete_tin_surface_points` | write | Delete chosen TIN surface points in one definition operation, by XY position or inside a boundary with an optional elevation filter; can list the matches first |
| `list_surfaces` | read | List all surfaces in the active Civil 3D drawing with name, type, layer, and basic statistics |
| `surface_definition_summary` | read | Summarize TIN surface source-definition counts and rebuild state without returning source file paths |
| `surface_elevation` | read | Get the elevation of a surface at a specific X,Y coordinate |
| `surface_volume` | read | Read cut/fill volumes from an existing TIN volume surface |

## Alignments

Folder `skills/alignments/`.

| Recipe | Access | What it does |
| --- | --- | --- |
| `alignment_geometry_audit` | read | Audit one existing alignment's horizontal geometry and configured design-criteria state without editing it |
| `create_alignment_from_pis` | write | Create a siteless alignment from ordered PI coordinates with an optional circular curve or clothoid-curve-clothoid group at each interior PI |
| `create_alignment_from_polyline` | write | Create a siteless alignment from one open non-degenerate 2D polyline while preserving its source |
| `create_offset_alignments` | write | Create one or more dynamic offset alignments at fixed horizontal offsets from an existing parent alignment |
| `list_alignments` | read | List all alignments in the drawing with name, length, start/end stations |
| `replace_alignment_with_fixed_primitives` | write | Replace a pre-audited plain siteless alignment with a bounded, pre-planned chain of native fixed lines, arcs, and clothoids while preserving identity and design-speed records |
| `station_offset` | read | Convert between station+offset and X,Y coordinates along an alignment |
| `stakeout_points` | read | List setting-out points along an alignment, or along a corridor feature line of its baseline - points at set intervals per tangent, curve, spiral and vertical curve, plus horizontal, vertical and superelevation key points, with number, station, key point name, X, Y and elevation |
| `road_samples` | read | Sample a batch of alignment stations, offsets or XY points together with profile heights and TIN surfaces, resolving repeated station numbers and reporting per-source coverage |
| `superelevation_audit` | read | Read an alignment's superelevation - curves, critical stations and the cross slope of every lane and shoulder - and check transitions against given limits - largest cross slope, flat zones, pavement edge slope relative to the axis, and the resultant slope with a profile |

## Profiles

Folder `skills/profiles/`.

| Recipe | Access | What it does |
| --- | --- | --- |
| `compare_profile_to_surface` | read | Compare a design profile with a TIN surface or a ground profile along its alignment and report the fill and cut stretches, where they change, the largest height differences and the parts without ground data |
| `create_design_profile_from_pvis` | write | Create one local design profile from explicit ordered PVIs and optional symmetric parabolic curves, each set by its length or by a K-value that keeps its radius when a tangent moves |
| `create_surface_profile_view` | write | Create one full-length dynamic TIN surface profile and one ordinary profile view from explicitly identified local sources |
| `edit_design_profile_pvis` | write | Edit the PVIs and vertical curves of an existing design profile in place - raise, move, add or remove PVIs, set curves by length or K, or replace the whole PVI list - keeping its handle, labels and corridor links |
| `list_profiles` | read | List existing profiles with alignment, station range, elevation range, and reference state |
| `profile_design_check` | read | Verify a design profile against expected PVI stations, elevations and symmetric curves, comparing actual profile heights with independent design calculations at controls and extrema |
| `profile_elevation_at_station` | read | Read the elevation of an existing profile at one station |

## Sample lines, sections and section views

Folder `skills/sections/`.

| Recipe | Access | What it does |
| --- | --- | --- |
| `create_sample_lines` | write | Create perpendicular sample lines on an alignment at explicit stations, a regular interval and optionally geometry points, with set left and right widths, sampled sources and station-based names |
| `material_list_inventory` | read | List existing quantity takeoff material lists of a sample line group with GUIDs, counts and volume method |
| `create_section_view_group` | write | Create one native section view group for a sample line group, in draft grid or template-based production placement, with view style, band set, band data sources and station-based view names |
| `create_section_views` | write | Create bounded individual section views from an existing local sample-line group with explicit styles and measured grid placement |
| `material_quantity_report` | read | Read bounded station-based cut/fill/usable quantities from one explicitly selected existing Civil material list |
| `plan_section_sheet_fit` | read | Read-only sheet fit plan for cross sections; for each template layout, the view width and elevation height that fit its viewport, and which sample lines fit |
| `rename_sample_lines_by_station` | write | Rename the sample lines of a group after their actual station with a name format parameter, after checking each station against the line's own vertices; previews the new names unless apply is true |
| `section_inventory` | read | Inventory sample-line groups and return a bounded list of sample lines with section and view counts |
| `set_sample_line_group_sources` | write | Switch section sources of an existing sample line group on or off - surfaces, corridors, corridor surfaces - with an optional style for each, and list every source of the group with its sampled state |
| `shift_section_view_elevations` | write | Move the elevation window of the section views in one section view group, by a fixed amount or to a clearance below a section's lowest point, keeping each view's height or setting a sheet height |
| `survey_row_station_candidates` | read | Read-only list of candidate stations along an alignment from survey point rows measured across the road, read from AutoCAD points, survey blocks (also inside xrefs, filtered by their attribute codes) or COGO points, also in dense junctions, with review hints, ready for create_sample_lines; optionally with each point's elevation and the slope between neighbouring points of a row |

## Corridors and assemblies

Folder `skills/corridors/`. See the [project code workflow](CORRIDOR_CODES.md).

| Recipe | Access | What it does |
| --- | --- | --- |
| `add_sample_line_stations_to_corridor` | write | Add the stations where the sample lines of one group cross each corridor baseline as extra corridor stations, in every baseline region they fall into, so that corridor sections are built exactly at the sample lines |
| `assembly_inventory` | read | List assemblies with their groups and subassemblies (class or Composer package, side, attachment, input parameters by key) and the corridor regions that use each one |
| `change_impact` | read | Trace affected corridors from drawing handles through baselines, profiles, assembly uses, targets and output surfaces, with suggested rebuild order, cycles and manual checks |
| `code_set_style_inventory` | read | List code set styles and inspect visible entries in a template, including descriptions and display rules |
| `corridor_applied_section` | read | Read the built corridor section at one station of a baseline - region, assembly, and per applied subassembly its coded points, links with slope and length, and shapes with area, by offset and elevation |
| `corridor_code_inventory` | read | Discover a corridor's point, link and shape codes, surface inputs, assembly layout and actual built geometry by region and subassembly |
| `corridor_elevation_check` | read | Compare the built height of one coded edge with its elevation target (profile, 3D polyline or feature line) at every built station of a region, and find sections still built on an old target height |
| `corridor_offset_check` | read | Check width or offset targets against built cross-sections, the applied attachment point, subassembly side and an optional edge code |
| `corridor_points_by_code` | read | Read the coded points of the built corridor sections along one baseline, over a station range or at listed stations - per station the offset and elevation of each point with the given codes, the baseline profile elevation, and optionally shape areas by code |
| `corridor_region_inventory` | read | List the regions of one or all corridors with station range, assembly, applied frequency settings, built and added stations, targets and offset baselines, and report gaps, overlaps, inexact shared boundaries and regions listed out of station order on a baseline |
| `corridor_section_check` | read | Check the built corridor sections of one corridor at its own or at sample line stations for repeated link codes, overlap on explicitly selected link codes, required shape codes and short links |
| `corridor_summary` | read | Summarize corridors, baselines, regions, surfaces, targets, and rebuild state with bounded details |
| `corridor_surface_boundaries` | read | Read the boundaries and masks of corridor surfaces - what each one is made from, inside or outside, and its outline in parts with points, area and extents - and name the surfaces that have no boundary |
| `corridor_target_audit` | read | Audit target mappings for one corridor handle with optional baseline and region name filters |
| `corridor_transition_audit` | read | Inspect configured corridor transitions on a baseline, including raw ranges, parameter and side, candidate overlaps, sampling gaps and nearby built section keys |
| `create_corridor` | write | Create a corridor from any number of baselines (alignment with profile, or feature line) and regions with existing assemblies, with section spacing and corridor surfaces when asked, build it and list its regions and empty target slots |
| `rebuild_corridors` | write | Rebuild corridors of the drawing - those that are out of date, or the listed ones - and optionally out-of-date surfaces, and report for each whether it was out of date before and after |
| `road_context` | read | Map a corridor station range to baseline sources, regions, assemblies, target assignments, offset bases, surfaces and other drawing uses of the same assembly |
| `road_locator` | read | Find possible corridor baselines and raw stations near one XY point, including several branches at a crossing or along a returning alignment |
| `road_section` | read | Measure outward crossfall and width on a coded point pair or one two-vertex link per side, with optional design context and grouped slope deviations |
| `set_corridor_region_frequency` | write | Set the assembly frequency of chosen corridor regions - spacing along tangents, curves, spirals, profile curves and target curves, the curve rule, and sections at geometry points - leaving every other setting as it was |
| `set_corridor_region_targets` | write | Assign, add, remove or clear the target objects of one subassembly parameter (width or offset, elevation, surface) in chosen corridor regions, leaving every other target mapping as it was |
| `set_corridor_transitions` | write | Add, replace or remove one corridor transition set - a subassembly parameter such as a width, slope or kerb height that changes along the stations of one region - leaving every other set as it was |

## Data shortcuts and references

Folder `skills/references/`.

| Recipe | Access | What it does |
| --- | --- | --- |
| `data_reference_audit` | read | Audit bounded data-reference state for selected Civil 3D object categories in the active drawing |
| `data_shortcut_folder_audit` | read | Audit a data shortcuts folder (_Shortcuts) for duplicate keys, keys left behind after a rename, two keys on one object and missing sources, optionally checking each key against its source drawing read in a side database |

## Pipe networks

Folder `skills/pipe_networks/`.

| Recipe | Access | What it does |
| --- | --- | --- |
| `pipe_network_qc` | read | Check gravity pipe networks for basic connectivity and invalid-length warnings with bounded examples |

## COGO points

Folder `skills/points/`.

| Recipe | Access | What it does |
| --- | --- | --- |
| `create_cogo_points` | write | Create COGO points from coordinates with optional descriptions |
| `list_cogo_points` | read | List COGO points in the drawing with a configurable result limit |

## Plain geometry

Folder `skills/geometry/`.

| Recipe | Access | What it does |
| --- | --- | --- |
| `create_polyline` | write | Create a 2D or 3D polyline from a list of vertices |

## GIS exchange

Folder `skills/gis/`. The Civil 3D side of the exchange with a separate GIS tool, through files:
the axis goes out as a JSON file; images with world files and GeoJSON files in the drawing's
coordinate system come back in. Downloading, clipping and coordinate transformation are not part of
this repository. The LandXML file is for machine control, survey and other design software.

| Recipe | Access | What it does |
| --- | --- | --- |
| `draw_geojson_features` | write | Draws the features of a GeoJSON file in the drawing's coordinate system as polylines and points on layers named from a template, with every feature's attributes in a property set, the source's attribution on the layers, and a guard against drawing the same file twice |
| `export_alignment_axis` | read | Writes an alignment's centreline as a JSON axis file (raw station, x, y samples, station equations, the drawing's coordinate system) for a separate GIS tool to buffer, clip and report along; changes nothing in the drawing |
| `export_landxml` | read | Write chosen alignments with their profiles, TIN surfaces and COGO point groups to a LandXML 1.2 file for machine control, survey or other design software, and check the written geometry against the drawing; changes nothing in the drawing |
| `insert_georeferenced_images` | write | Attaches images that have world files (.pgw, .jgw, .tfw, .wld) to model space at their real coordinates, on a given layer, with the source's attribution in the layer description and optionally as text; skips images already attached |

## Reports across several objects

Folder `skills/workflows/`.

| Recipe | Access | What it does |
| --- | --- | --- |
| `earthwork_report` | read | Summarize an existing ground surface, alignments, and existing profiles in a read-only report |
| `road_design_readiness` | read | List the actual drawing or template styles and check optional exact project requirements |
