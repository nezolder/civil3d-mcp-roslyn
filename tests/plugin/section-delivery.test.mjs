import assert from "node:assert/strict";
import test from "node:test";
import { deliverSections } from "../../build/tools/sectionDelivery.js";

const page = (result, ...paths) => ({
  result,
  truncated: paths.map((path) => ({ path, reason: "size", returned: 1, total: 3 })),
  fullResult: { file: "full.json" },
});

test("sample group and line pages survive independent and simultaneous cuts", () => {
  const data = { total: 102, groupTotal: 51, returned: 2, groupsReturned: 2,
    groups: [{}, {}], sampleLines: [{}, {}], groupOffset: 3, lineOffset: 6, nextGroupOffset: 5, nextLineOffset: 8 };
  const read = (...paths) => deliverSections("section_inventory", page(data, ...paths)).result;
  const cut = read("$.sampleLines[1].name");
  assert.equal(cut.returned, 1);
  assert.equal(cut.sampleLines.length, 1);
  assert.equal(cut.total, 102);
  assert.equal(cut.retryLineOffset, 6);
  assert.equal(cut.nextLineOffset, null);
  assert.equal(cut.nextGroupOffset, 5);
  const both = read("$.groups[0]", "$.sampleLines");
  assert.equal(both.groupsReturned, 0);
  assert.equal(both.nextGroupOffset, null);
  assert.equal(both.retryGroupOffset, 3);
  assert.equal(both.nextLineOffset, null);
  assert.equal(both.groupsTruncated && both.truncated, true);
});

test("a transport cut removes a partial station and preserves scan totals, cut paths and the full file", () => {
  for (const table of [false, true]) {
    const row = (key) => table ? [key, null, [], "1", 8, ["left", "right"], ["area"]] : {
      stationKey: key, points: ["left", "right"], shapes: ["area"],
    };
    const reply = page({ rows: [row("90"), row("95"), row("100")], itemsListed: 9, stationsRead: 3,
      stationOffset: 4, nextStationOffset: 7 }, table ? "$.rows[1][5][1][0]" : "$.rows[1].points", "$.rows[2]");
    const visible = deliverSections("CORRIDOR_POINTS_BY_CODE", reply);
    assert.deepEqual(visible.result.rows, [row("90")]);
    assert.equal(visible.result.itemsListed, 3);
    assert.equal(visible.result.stationsRead, 3);
    assert.equal(visible.result.rowsComplete, false);
    assert.equal(visible.result.nextStationOffset, null);
    assert.equal(visible.result.retryStationOffset, 4);
    assert.deepEqual(visible.fullResult, reply.fullResult);
    assert.deepEqual(visible.truncated, reply.truncated);
    assert.equal(reply.result.rows.length, 3);
  }
});

test("a short table retains complete rows only with usable columns", () => {
  const rows = [{ points: [1, 2] }];
  const view = (path) => deliverSections("corridor_points_by_code", page({ rows }, path)).result;
  assert.deepEqual(view("$.rows").rows, rows);
  assert.deepEqual(view("$.columns.points").rows, []);
  assert.deepEqual(view("$").rows, []);
  const section = deliverSections("road_section", page({ rows: [{ sides: ["left"] }] }, "$.rows[0].sides"));
  assert.deepEqual(section.result.rows, []);
  assert.equal("itemsListed" in section.result, false);
  const samples = deliverSections("road_samples", page({ rows: [[0, 90], [1]], rowOffset: 4, nextRowOffset: 6,
    totalRows: 100 }, "$.rows[1][1]")).result;
  assert.deepEqual(samples.rows, [[0, 90]]);
  assert.equal(samples.totalRows, 100);
  assert.equal(samples.rowsComplete, false);
  assert.equal(samples.nextRowOffset, null);
  assert.equal(samples.retryRowOffset, 4);
});

test("quantity totals survive delivery cuts without advancing past an incomplete record", () => {
  const report = deliverSections("material_quantity_report", page({ rows: [1, 2, 3], rowOffset: 3,
    returned: 3, nextRowOffset: 6, window: { totals: { fill: 12 } } }, "$.rows[1].sampleLineName")).result;
  assert.equal(report.window.totals.fill, 12);
  assert.deepEqual(report.rows, [1]);
  assert.equal(report.returned, 1);
  assert.equal(report.retryRowOffset, 3);
  assert.equal(report.nextRowOffset, null);
  const lists = deliverSections("material_list_inventory", page({ materialLists: [1, 2], listOffset: 5,
    nextListOffset: 7 }, "$.materialLists[0]")).result;
  assert.equal(lists.returned, 0);
  assert.equal(lists.nextListOffset, null);
  assert.equal(lists.retryListOffset, 5);
  const candidates = deliverSections("road_locator", page({ candidates: [1, 2], candidateOffset: 3,
    nextCandidateOffset: 5 }, "$.candidates[1].regions")).result;
  assert.deepEqual(candidates.candidates, [1]);
  assert.equal(candidates.nextCandidateOffset, null);
  assert.equal(candidates.retryCandidateOffset, 3);
});

test("one section is withheld as a unit and a plan keeps its twin lists aligned", () => {
  const cut = page({ geometryComplete: true, subassemblies: [{ links: [1] }], itemsListed: 2 }, "$.subassemblies[0].links");
  const result = deliverSections("corridor_applied_section", cut).result;
  assert.deepEqual(result.subassemblies, []);
  assert.equal(result.geometryComplete, false);
  assert.equal(result.itemsListed, 0);
  const plan = page({ stationPlan: ["a", "b"], sampleLineHandlesByRow: [["1"], ["2"]], stationsAdded: 2 },
    "$.sampleLineHandlesByRow[1]");
  const write = deliverSections("add_sample_line_stations_to_corridor", plan).result;
  assert.deepEqual(write.stationPlan, ["a"]);
  assert.deepEqual(write.sampleLineHandlesByRow, [["1"]]);
  assert.equal(write.stationsAdded, 2);
  assert.equal(write.stationPlanComplete, false);
  assert.match(write.hint, /planOnly/);
  const additions = page({ planned: [{ id: 1 }, { id: 2 }], nextAdditionOffset: 2, stationPlanComplete: true,
    plannedComplete: true, stationPlan: ["a"], sampleLineHandlesByRow: [["1"]] }, "$.planned[1].region");
  const held = deliverSections("add_sample_line_stations_to_corridor", additions).result;
  assert.deepEqual(held.planned, [{ id: 1 }]);
  assert.equal(held.plannedComplete, false);
  assert.equal(held.nextAdditionOffset, null);
  assert.equal(held.stationPlanComplete, true);
  assert.deepEqual(held.stationPlan, ["a"]);
  assert.match(held.hint, /Do not repeat/);
});

test("free scripts, uncut pages, unrelated recipes and independent fields keep their replies", () => {
  const fields = page({ rows: ["a"] }, "$.other");
  const raw = page({ rows: ["a"] }, "$.rows[0]");
  const normal = { rows: ["a"] };
  assert.equal(deliverSections(undefined, raw), raw);
  assert.equal(deliverSections("custom_recipe", raw), raw);
  assert.equal(deliverSections("corridor_points_by_code", normal), normal);
  assert.equal(deliverSections("corridor_points_by_code", fields), fields);
});

test("code labels and their local reference tables survive only as whole rows", () => {
  const skill = "corridor_code_inventory";
  const data = { total: 14, rowOffset: 3, stationOffset: 50, contexts: [{}, {}], nextStationOffset: 100,
    nextRowOffset: 5, columns: ["kind", "codes", "context"], rows: [["point", ["f"], 0], ["link", ["f", "F"], 1]] };
  for (const field of ["contexts", "parts", "surfaces", "columns"]) {
    const reply = page({ ...data, [field]: [{}, {}] }, "$." + field + "[1]");
    const result = deliverSections(skill, reply).result;
    assert.deepEqual(result.rows, []);
    assert.deepEqual(result[field], []);
    assert.equal(result.rowsComplete, false);
    assert.equal(result.retryRowOffset, 3);
    assert.equal(result.retryStationOffset, 50);
    assert.equal(result.nextRowOffset, null);
    assert.equal(result.nextStationOffset, null);
  }
  const visible = deliverSections(skill, page(data, "$.rows[1][1][1]")).result;
  assert.deepEqual(visible.rows, [data.rows[0]]);
  assert.equal(visible.total, 14);
  assert.equal(visible.rowsComplete, false);
  assert.deepEqual(deliverSections(skill, page(data, "$")).result.rows, []);
});

test("a truncated style row cannot invent a shorter project code", () => {
  const data = { total: 4, rowOffset: 1, nextRowOffset: 3, rows: [["point", "道"], ["link", "same"]] };
  const pageData = deliverSections("code_set_style_inventory", page(data, "$.rows[1][1]")).result;
  assert.deepEqual(pageData.rows, [data.rows[0]]);
  assert.equal(pageData.rowsComplete, false);
  assert.equal(pageData.retryRowOffset, 1);
  assert.equal(pageData.nextRowOffset, null);
});

test("a cut page of a list goes on where it was cut, not where the recipe's page would have ended", () => {
  const cutAt = (path, returned, total) => ({ path, reason: "size", returned, total });
  const audit = { targetMappingTotal: 192, targetOffset: 0, targetMappingsReturned: 100, nextTargetOffset: 100, targetMappings: ["a", "b", "c"] };
  const first = deliverSections("corridor_target_audit", { result: audit, truncated: [cutAt("$.targetMappings", 3, 100)] }).result;
  assert.deepEqual(first.targetMappings, ["a", "b", "c"]);
  assert.equal(first.nextTargetOffset, 3);
  assert.equal(first.targetMappingsReturned, 3);
  assert.equal(first.targetMappingTotal, 192);
  // The recipe's last page has no next offset; a cut one has.
  const last = deliverSections("corridor_target_audit", { result: { ...audit, targetOffset: 100, nextTargetOffset: null }, truncated: [cutAt("$.targetMappings", 3, 92)] }).result;
  assert.equal(last.nextTargetOffset, 103);
  // An item that was cut itself is withheld, and the next page starts with it.
  const inside = deliverSections("corridor_target_audit", { result: audit, truncated: [cutAt("$.targetMappings[1].targets", 1, 9)] }).result;
  assert.deepEqual(inside.targetMappings, ["a"]);
  assert.equal(inside.nextTargetOffset, 1);
  // Without an offset in the reply it follows from the end of the page.
  const findings = { findingCount: 900, findingsListed: 200, findingsComplete: false, nextFindingOffset: 600, findings: [1, 2] };
  const middle = deliverSections("corridor_section_check", { result: findings, truncated: [cutAt("$.findings", 2, 200)] }).result;
  assert.equal(middle.nextFindingOffset, 402);
  const end = deliverSections("corridor_section_check", { result: { ...findings, nextFindingOffset: null }, truncated: [cutAt("$.findings", 2, 200)] }).result;
  assert.equal(end.nextFindingOffset, 702);
  assert.equal(end.findingsListed, 2);
  // Two lists of one reply, only one of them cut.
  const transitions = deliverSections("corridor_transition_audit", { result: { matching: 9, candidateOverlaps: 4, nextTransitionOffset: 5, nextOverlapOffset: null, entries: [1, 2], overlaps: [1, 2, 3, 4] },
    truncated: [cutAt("$.entries", 2, 5)] }).result;
  assert.equal(transitions.nextTransitionOffset, 2);
  assert.equal(transitions.nextOverlapOffset, null);
  assert.equal(transitions.overlaps.length, 4);
  // Nothing whole is left, so there is no place to go on.
  const none = deliverSections("as_built_check", { result: { rowTotal: 5, rowOffset: 0, nextRowOffset: 3, rowsDelivered: 3, rows: [{}] }, truncated: [cutAt("$.rows[0].layer", 1, 2)] }).result;
  assert.deepEqual([none.rows, none.nextRowOffset, none.rowsDelivered], [[], null, 0]);
  const uncut = { result: audit, truncated: [cutAt("$.warnings", 1, 2)] };
  assert.equal(deliverSections("corridor_target_audit", uncut), uncut);
});

test("every paged recipe of the table has the fields the table names", async () => {
  const { readFile, readdir } = await import("node:fs/promises");
  // A checkout on Windows has CRLF line ends.
  const read = async (path) => (await readFile(new URL(`../../${path}`, import.meta.url), "utf8")).replaceAll("\r\n", "\n");
  const source = await read("src/tools/sectionDelivery.ts");
  const table = source.slice(source.indexOf("const PAGES"), source.indexOf("};", source.indexOf("const PAGES")));
  const folders = await readdir(new URL("../../skills/", import.meta.url));
  const names = [...table.matchAll(/^  (\w+): /gm)].map((match) => match[1]);
  assert.ok(names.length >= 7);
  for (const name of names) {
    const start = table.indexOf(`  ${name}: `);
    const block = table.slice(start, table.indexOf("\n  ", table.indexOf("]", start)));
    const texts = await Promise.all(folders.map((folder) => read(`skills/${folder}/${name}.skill.md`).catch(() => null)));
    const reply = texts.find(Boolean).split("return new\n{").at(-1).split("```")[0];
    for (const [, field] of block.matchAll(/(?:next|total|offset|listed|complete): "(\w+)"/g))
      assert.match(reply, new RegExp(`\\b${field}\\b`), `${name}: ${field}`);
  }
});
