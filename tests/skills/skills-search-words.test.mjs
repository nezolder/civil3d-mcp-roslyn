import assert from "node:assert/strict";
import test from "node:test";
import { Client } from "@modelcontextprotocol/client";
import { InMemoryTransport } from "@modelcontextprotocol/server";
import { McpServer } from "@modelcontextprotocol/server";
import { registerSkillsTool } from "../../build/tools/skillsTool.js";

async function search(query) {
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const server = new McpServer({ name: "skills-search-test", version: "1.0.0" });
  registerSkillsTool(server);
  const client = new Client({ name: "skills-search-test-client", version: "1.0.0" });
  try {
    await server.connect(serverTransport);
    await client.connect(clientTransport);
    const result = await client.callTool({
      name: "civil3d_skills",
      arguments: { action: "search", query, limit: 50 },
    });
    assert.notEqual(result.isError, true);
    return { text: result.content[0].text, body: JSON.parse(result.content[0].text) };
  } finally {
    await client.close();
    await server.close();
  }
}

test("multi-word search matches every word in any order and across underscores", async () => {
  const names = async (query) => (await search(query)).body.results.map((s) => s.name);

  assert.ok((await names("surface volume")).includes("surface_volume"));
  assert.ok((await names("volume surface")).includes("surface_volume"));
  assert.ok((await names("create profile")).includes("create_design_profile_from_pvis"));
  assert.ok((await names("  SECTION   views ")).includes("create_section_views"));
  assert.deepEqual(await names("zzzqqq xyzzyq"), []);
});

test("an unknown extra word returns the closest skills flagged as partial", async () => {
  const exact = (await search("térfogat")).body;
  assert.equal(Object.hasOwn(exact, "partial"), false);
  assert.ok(exact.results.some((skill) => skill.name === "surface_volume"));

  // No skill has all three words; before the fallback this returned nothing.
  const partial = (await search("felület térfogat számítás")).body;
  assert.equal(partial.partial, true);
  assert.equal(partial.queryWords, 3);
  assert.equal(partial.matchedWords, 2);
  assert.ok(partial.results.some((skill) => skill.name === "surface_volume"));
  assert.equal(partial.total, partial.results.length);

  // Short filler words must not outrank the real domain words.
  const filler = (await search("hossz-szelvény no_such_word")).body;
  assert.equal(filler.partial, true);
  assert.ok(filler.results.some((skill) => skill.name === "create_design_profile_from_pvis"));
  assert.deepEqual(
    filler.results.map((skill) => skill.name),
    (await search("hossz-szelvény")).body.results.map((skill) => skill.name)
  );
});

test("a recipe name survives incidental extra words in other recipes' parameter help", async () => {
  const { searchSkills } = await import("../../build/tools/skillSearch.js");
  const fixture = (name, description) => ({ metadata: {
    name, description: "", aliases: [], requires_write: false, category: "other", workflow_tags: [],
    parameters: [{ name: "option", type: "string", description }],
  } });
  const named = fixture("survey_boundary", "");
  const incidental = fixture("another", "Use a survey boundary in the current drawing");
  const results = searchSkills([incidental, named], "survey boundary drawing copy");
  assert.deepEqual(results.skills, [named, incidental]);
  assert.equal(results.partial.matchedWords, 3);
  assert.equal(results.partial.matches.get(named), 2);
  assert.deepEqual(searchSkills([incidental, named], "survey boundary drawing").skills, [incidental]);
});

test("skill listings are returned as compact single-line JSON", async () => {
  const { text } = await search("surface");
  assert.equal(text.includes("\n"), false);
});

test("search can find a recipe through parameter metadata", async () => {
  const { body } = await search("samplePoints");
  assert.ok(body.results.some((skill) => skill.name === "compare_surface_elevations"));
});

test("search without a normalized word does not return the whole catalog", async () => {
  for (const query of ["   ", "___", " _ \t _ "]) {
    const { body } = await search(query);
    assert.equal(body.total, 0);
    assert.deepEqual(body.results, []);
    assert.equal(body.nextCursor, null);
  }
});

test("plural queries, inflected engineering terms and read/write intent guide the ranking", async () => {
  for (const [query, expected] of [
    ["kódkészletstílusok listája", "code_set_style_inventory"],
    ["List code set styles in a drawing template", "code_set_style_inventory"],
    ["milyen kódokat használ a nyomterv?", "corridor_code_inventory"],
    ["pontkódok, kapcsolódáskódok és alakkódok", "corridor_code_inventory"],
    ["nyomterv alakzatkódok", "corridor_code_inventory"],
    ["rajzi stílusok listája", "road_design_readiness"],
    ["find alignment and profile styles in a DWT", "road_design_readiness"],
    ["discover custom subassembly codes in a template", "corridor_code_inventory"],
    ["which codes define a corridor surface", "corridor_code_inventory"],
    ["corridor targets", "corridor_target_audit"],
    ["Get the heights of a profile at chainage 432.5", "profile_elevation_at_station"],
    ["Hossz-szelvények listázása végszelvénnyel", "list_profiles"],
    ["Nyomvonal ívei és érintői", "alignment_geometry_audit"],
    ["Melyik adathivatkozás igényel szinkronizálást?", "data_reference_audit"],
    ["Kép a modelltér ablakáról", "plot_view_image"],
    ["Szelvénynézetek száma mintavonalanként", "section_inventory"],
    ["Compare heights on two terrain surfaces", "compare_surface_elevations"],
    ["Count TIN boundary and breakline definitions", "surface_definition_summary"],
    ["Read a material list quantity by sample line", "material_quantity_report"],
    ["Design profile level at 1+850", "profile_elevation_at_station"],
    ["Hol fedik át egymást a nyomtervátmenetek?", "corridor_transition_audit"],
    ["Which corridors would be affected by changing this surface?", "change_impact"],
    ["Egyik alapvonal régióiban hol van átfedés?", "corridor_region_inventory"],
    ["Sávonként hol nagyobb az oldalesés a tervezettnél?", "road_section"],
    ["Report earthwork for each sample line group", "material_quantity_report"],
    ["Show a single built corridor cross-section including shapes", "corridor_applied_section"],
    ["Hol van a szélességcél a rossz oldalon?", "corridor_offset_check"],
    ["offset target coverage along the region", "corridor_offset_check"],
    ["STATION / OFFSET?", "station_offset"],
    ["Mutasd a nyomterv célhozzárendeléseit!", "corridor_target_audit"],
    ["Mennyi a pályaszint a 0+250 szelvényben?", "profile_elevation_at_station"],
    ["Melyik szelvényre esik ez az XY pont?", "station_offset"],
    ["Melyik mintakeresztszelvényt hol használjuk?", "assembly_inventory"],
    ["Melyik nyomterv szorul újraépítésre?", "corridor_summary"],
    ["Építsd újra az elavult nyomterveket", "rebuild_corridors"],
    ["Számold meg a mintavonalakat és a nézeteket", "section_inventory"],
    ["Szükséges a modellben szereplő korridorok frissítése?", "corridor_summary"],
    ["Egy nyomvonal sugarai és klotoidjai", "alignment_geometry_audit"],
    ["Mennyi a töltés és bevágás az egyes zárt határokon belül?", "bounded_volumes"],
    ["hatch", "hatch_inventory"],
    ["Mekkora a sraffok területe fóliánként?", "hatch_inventory"],
    ["Which boundaries and masks does the corridor surface have?", "corridor_surface_boundaries"],
    ["Szélességátmenet megadása a sávra", "set_corridor_transitions"],
    ["Set a lane width taper between two stations", "set_corridor_transitions"],
  ]) {
    const { body } = await search(query);
    assert.equal(body.results[0]?.name, expected, query + " -> " + body.results.map(r => r.name).join(", "));
  }
});

test("exact recipe and alias outrank incidental parameters and never force execution", async () => {
  const { searchSkills } = await import("../../build/tools/skillSearch.js");
  const fixture = (name, aliases, parameter = "") => ({
    metadata: {
      name, aliases, description: "Independent check", requires_write: false,
      category: "other", workflow_tags: [], parameters: [{ name: parameter, type: "string" }],
    },
  });
  const weak = fixture("a_parameter", [], "ovalMarker");
  assert.deepEqual(searchSkills([fixture("pipe_network", [], "existingTarget")], "TIN").skills, []);
  assert.deepEqual(searchSkills([fixture("pipe_network", [], "existingTarget")], "ETW").skills, []);
  assert.deepEqual(searchSkills([fixture("pipe_network", [], "existingTarget")], "get").skills, []);
  assert.deepEqual(searchSkills([weak], "mark").skills, [weak]);
  const direct = fixture("oval_marker", []);
  const alias = fixture("z_test", ["oval marker"]);
  const ranked = searchSkills([weak, alias, direct], "ÓVAL–marker!");
  assert.deepEqual(ranked.skills, [direct, alias, weak]);
  assert.equal(ranked.partial, undefined);
  assert.deepEqual(searchSkills([weak, alias], "oval marker").skills, [alias, weak]);
});
