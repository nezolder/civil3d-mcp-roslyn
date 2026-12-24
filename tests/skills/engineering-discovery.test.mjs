import assert from "node:assert/strict";
import test from "node:test";
import { Client } from "@modelcontextprotocol/client";
import { InMemoryTransport } from "@modelcontextprotocol/server";
import { McpServer } from "@modelcontextprotocol/server";
import { registerSkillsTool } from "../../build/tools/skillsTool.js";

test("engineering recipes are discoverable with complete arguments and correct write classification", async () => {
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const server = new McpServer({ name: "engineering-discovery", version: "1" });
  registerSkillsTool(server);
  const client = new Client({ name: "engineering-discovery-client", version: "1" });
  const expected = {
    create_design_profile_from_pvis: [true, "profiles", ["alignmentHandle", "profileName", "profileStyleName", "profileLabelSetName", "pviData", "curveMode", "minCurveLength"]],
    profile_design_check: [false, "profiles", ["profileHandle", "expectedAlignmentHandle", "pviData", "curveMode", "stations", "tolerance", "expectedGeometryKey", "detailOffset", "limit"]],
    road_locator: [false, "corridors", ["x", "y", "radius", "corridorHandle", "alignmentHandle", "candidateOffset", "limit"]],
    road_samples: [false, "alignments", ["alignmentHandle", "profileHandle", "surfaceHandles", "stations", "reportedStations", "samplePoints", "startStation", "endStation", "step", "offsets", "view", "rowOffset", "limit"]],
    create_section_views: [true, "sections", ["groupHandle", "startStation", "endStation", "viewNamePrefix", "styleName", "bandSetStyleName", "originX", "originY", "columns", "gapX", "gapY", "viewLimit"]],
    material_list_inventory: [false, "sections", ["groupHandle", "listOffset", "limit"]],
    material_quantity_report: [false, "sections", ["groupHandle", "materialListGuid", "startStation", "endStation", "limit", "view", "rowOffset", "scanLimit"]],
    compare_surface_elevations: [false, "surfaces", ["surfaceAHandle", "surfaceBHandle", "samplePoints", "tolerance", "detailLimit"]],
    code_set_style_inventory: [false, "corridors", ["styleHandle", "kind", "codes", "rowOffset", "limit"]],
    corridor_code_inventory: [false, "corridors", ["corridorHandle", "assemblyHandle", "view", "baselineGuid", "stations", "startStation", "endStation", "kind", "codes", "subassemblyHandle", "stationOffset", "maxStations", "rowOffset", "limit"]],
    corridor_target_audit: [false, "corridors", ["corridorHandle", "baselineNameFilter", "regionNameFilter", "baselineGuid", "regionGuid", "targetLimit", "targetObjectLimit", "targetOffset", "targetObjectOffset", "projectTargets"]],
    edit_design_profile_pvis: [true, "profiles", ["profileHandle", "expectedAlignmentHandle", "raiseBy", "raiseFrom", "raiseTo", "movePvis", "addPvis", "removeStations", "setCurves", "pviData", "curveMode", "minCurveLength", "stationTolerance", "allowMissingSubassemblyFiles"]],
    compare_profile_to_surface: [false, "profiles", ["profileHandle", "surfaceHandle", "groundProfileHandle", "offsets", "designShift", "startStation", "endStation", "step", "levelTolerance", "view", "rowOffset", "limit"]],
    set_corridor_region_targets: [true, "corridors", ["corridorHandle", "logicalName", "targetHandles", "mode", "regionGuids", "regionNamePattern", "baselineName", "targetType", "subassemblyName", "assemblyGroupName", "targetToOption", "useSameSideTarget", "expectedMappings", "rebuild"]],
    hatch_inventory: [false, "drawing", ["layerFilter", "patternFilter", "xMin", "yMin", "xMax", "yMax", "view", "saveLoops", "offset", "limit", "scanLimit"]],
    corridor_surface_boundaries: [false, "corridors", ["corridorHandle", "surfaceName", "view", "smallPartArea", "outlines", "savePoints", "offset", "limit"]],
    set_corridor_transitions: [true, "corridors", ["corridorHandle", "regionGuid", "setName", "mode", "subassembly", "side", "parameter", "transitions", "interpolation", "comment", "checkOnly", "allowMissingSubassemblyFiles"]],
    set_corridor_region_frequency: [true, "corridors", ["corridorHandle", "regionGuids", "regionNamePattern", "baselineName", "alongTangents", "alongCurves", "alongSpirals", "alongProfileCurves", "alongTargetCurves", "curveRule", "midOrdinate", "targetCurveRule", "targetMidOrdinate", "atPoints", "checkOnly", "rebuild", "allowMissingSubassemblyFiles"]],
    corridor_elevation_check: [false, "corridors", ["corridorHandle", "regionGuid", "regionSlot", "edgeCode", "expectedLogicalName", "exactCodes", "tolerance", "startStation", "endStation", "stationOffset", "maxStations", "view", "limit"]],
    superelevation_audit: [false, "alignments", ["alignmentHandle", "profileHandle", "stations", "startStation", "endStation", "maxCrossSlopePercent", "flatCrossSlopePercent", "rotatedWidth", "minEdgeSlopePercent", "maxEdgeSlopePercent", "minResultantSlopePercent", "sampleStep", "detailOffset", "limit"]],
    compare_with_template: [false, "drawing", ["templatePath", "parts", "families", "nameFilter", "excludeNames", "kinds", "compareContents", "compareLayerState", "countObjects", "scanLimit", "rowOffset", "limit"]],
    as_built_check: [false, "surfaces", ["designSurfaceHandle", "designShift", "surveyDrawingPath", "includePoints", "includeBlocks", "includeXrefs", "includeCogoPoints", "pointGroupNames", "layerFilter", "blockNames", "codeAttributeTag", "codes", "nameAttributeTag", "elevationAttributeTag", "lowerTolerance", "upperTolerance", "outlierLimit", "alignmentHandle", "startStation", "endStation", "minOffset", "maxOffset", "expectedOffset", "offsetTolerance", "groupBy", "stationInterval", "view", "sortBy", "saveRows", "scanLimit", "rowOffset", "limit"]],
    export_landxml: [false, "gis", ["outputPath", "alignmentHandles", "profiles", "surfaceHandles", "pointGroupNames", "epsg", "surfaceDecimals", "maxFaces", "overwrite"]],
    data_reference_audit: [false, "references", ["categoryFilter", "onlyReferences", "limit", "scanLimit"]],
  };
  try {
    await server.connect(serverTransport);
    await client.connect(clientTransport);
    // One page holds at most 50 recipes, so the catalogue is read page by page.
    const inventory = { skills: [], total: 0 };
    let cursor;
    do {
      const list = await client.callTool({ name: "civil3d_skills", arguments: { action: "list", limit: 50, ...(cursor ? { cursor } : {}) } });
      assert.notEqual(list.isError, true);
      const page = JSON.parse(list.content[0].text);
      inventory.skills.push(...page.skills);
      inventory.total = page.total;
      cursor = page.nextCursor;
    } while (cursor);
    const entries = new Map(inventory.skills.map(s => [s.name, s]));
    assert.equal(entries.size, inventory.total);
    for (const [name, [writes, category, parameters]] of Object.entries(expected)) {
      assert.ok(entries.has(name), `missing recipe ${name}`);
      const result = await client.callTool({ name: "civil3d_skills", arguments: { action: "get", skillName: name } });
      assert.notEqual(result.isError, true);
      const recipe = JSON.parse(result.content[0].text);
      assert.equal(recipe.requires_write, writes);
      assert.equal(recipe.category, category);
      if (parameters) assert.deepEqual(recipe.parameters.map(p => p.name), parameters);
      assert.match(recipe.content, /```csharp/);
      assert.match(recipe.content, /Host access starts here/);
      if (writes) {
        assert.match(recipe.content, /saveDrawing: true/);
        assert.match(recipe.content, /FingerprintGuid/);
      }
      const search = await client.callTool({ name: "civil3d_skills", arguments: { action: "search", query: name, category, limit: 50 } });
      assert.notEqual(search.isError, true);
      assert.ok(JSON.parse(search.content[0].text).results.some(s => s.name === name));
    }
  } finally {
    await client.close();
    await server.close();
  }
});
