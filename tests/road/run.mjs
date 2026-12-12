// One synthetic road read through the MCP server, loopback transport, real
// binder, Roslyn executor, result serializer and page reader. No Civil process.
import assert from "node:assert/strict";
import { inspectBuiltLanes } from "../../scripts/live-smoke/road-checks.mjs";
import { samePath } from "../../scripts/live-smoke/lib.mjs";
import { spawn } from "node:child_process";
import { once } from "node:events";
import net from "node:net";
import { createInterface } from "node:readline";
import { Client } from "@modelcontextprotocol/client";
import { InMemoryTransport, McpServer } from "@modelcontextprotocol/server";
process.env.LOG_LEVEL = "error";
const { resolveScriptCode } = await import("../../build/tools/scriptSource.js");
const { registerSkillsTool } = await import("../../build/tools/skillsTool.js");
const { registerQueryTool } = await import("../../build/tools/queryTool.js");

const instanceId = "abcdef01020304050607080901020304";
const features = ["drawingFile", "roadMath", "resultFiles", "resultPages", "queryParameters", "sectionComparison", "compactTables", "corridorCodes"];

async function fixture() {
  const child = spawn("dotnet", ["tests/road/bin/Release/net8.0/RoadWorkflow.dll"], { stdio: ["pipe", "pipe", "inherit"] });
  const exit = once(child, "exit");
  const lines = createInterface({ input: child.stdout })[Symbol.asyncIterator]();
  let active;
  const trace = [];
  async function reply(request) {
    if (request.method === "getCivil3DHealth") return { connected: true, instanceId, features };
    // Only the known read assembled for this test can reach the child.
    const expected = active;
    assert.ok(expected && !expected.handled, "unexpected call to the fixture");
    assert.equal(request.method, expected.method);
    const params = request.params;
    if (expected.method === "executeCode") {
      assert.equal(params.readOnly, true);
      assert.equal(params.resultFiles, true);
      assert.ok(params.code === expected.code, "changed bound source on the wire");
      assert.deepEqual(params.queryParameters?.sort(), expected.names);
    } else assert.equal(params.resultRef, expected.ref);
    expected.handled = true;
    child.stdin.write(JSON.stringify({ request, phase: expected.phase }) + "\n");
    const { done, value } = await lines.next();
    assert.equal(done, false, "the offline reader stopped responding");
    const response = JSON.parse(value);
    if (response.failure) throw new Error(response.failure);
    trace.push({ name: expected.label, hits: response.cacheHits ?? 0, attempts: response.compilationAttempts ?? 0 });
    return response.result;
  }
  const listener = net.createServer(socket => {
    const input = createInterface({ input: socket });
    input.on("line", async line => {
      const request = JSON.parse(line);
      const envelope = { jsonrpc: "2.0", id: request.id };
      try {
        envelope.result = await reply(request);
      } catch (error) {
        envelope.error = { code: "CIVIL3D.SCRIPT_ERROR", message: error.message };
      }
      socket.write(JSON.stringify(envelope) + "\n");
    });
  });
  listener.listen(0, "127.0.0.1");
  await once(listener, "listening");
  process.env.CIVIL3D_HOST = "127.0.0.1";
  process.env.CIVIL3D_PORT = String(listener.address().port);
  process.env.CIVIL3D_MCP_RESULT_FILES = "on";
  delete process.env.CIVIL3D_MCP_QUERY_CACHE;
  const [a, b] = InMemoryTransport.createLinkedPair();
  const server = new McpServer({ name: "road-fixture", version: "1.0" });
  registerQueryTool(server);
  registerSkillsTool(server);
  const client = new Client({ name: "road-check", version: "1.0" });
  await server.connect(b);
  await client.connect(a);
  return {
    trace,
    async call(label, phase, args) {
      const name = args.skill ? "civil3d_query" : "civil3d_skills";
      const names = args.params && Object.keys(args.params).sort();
      active = args.skill
        ? { label, phase, method: "executeCode", code: resolveScriptCode(args, name),
          names: !names?.length || process.env.CIVIL3D_MCP_QUERY_CACHE === "literal" ? undefined : names }
        : { label, phase, method: "readResultPage", ref: args.resultRef };
      const response = await client.callTool({ name, arguments: args });
      const text = response.content[0].text;
      assert.notEqual(response.isError, true, label + " " + text.slice(0, 1700));
      assert.ok(active.handled, "fixture read did not reach Roslyn or the page reader");
      active = undefined;
      const data = JSON.parse(text);
      trace.at(-1).chars = text.length;
      assert.notEqual(data.success, false, label + " " + text.slice(0, 600));
      if (process.argv.includes("--json")) console.log(JSON.stringify({ label, phase, args, data }));
      return data;
    },
    async close() {
      child.stdin.end();
      await client.close();
      await server.close();
      await new Promise(resolve => listener.close(resolve));
      assert.equal((await exit)[0], 0);
    },
  };
}

async function inspect(host) {
  const query = (label, skill, params, phase = "before") => host.call(label, phase, { skill, params });
  const page = (label, resultRef, slice, limit = 20) => host.call(label, "stored", { action: "result", resultRef, slice, limit });

  const location = await query("location", "road_locator", { x: 580, y: -3.5, radius: 5 });
  assert.equal(location.status, "complete");
  assert.equal(location.total, 1);
  const [{ corridorHandle, stationKey, baselineGuid: branch, offset, beforeKey, afterKey }] = location.candidates;
  assert.deepEqual([corridorHandle, stationKey, offset, beforeKey, afterKey], ["10", "580", 3.5, "570", "590"]);
  const window = { corridorHandle, startStation: Number(stationKey) - 20, endStation: Number(stationKey) + 20 };
  const context = await query("context", "road_context", window);
  assert.equal(context.status, "complete");
  const { baselineGuid, alignment, profile } = context.baselines[0];
  assert.equal(baselineGuid, branch);
  const { regionGuid, mapping } = context.regions[0];
  assert.equal(alignment, "20");
  assert.equal(profile, "21");
  assert.equal(context.assignments.assigned, 1);
  assert.equal(context.regions[0].built.count, 5);
  const impact = await query("dependencies", "change_impact", { sourceHandles: [profile] });
  assert.equal(impact.errors, 0);
  assert.deepEqual(impact.affectedCorridors, [corridorHandle]);
  const targets = await query("assignments", "corridor_target_audit", { corridorHandle, baselineGuid, regionGuid });
  assert.equal(targets.status, "complete");
  const { regionSlot, parameterLogicalName } = targets.targetMappings[0];
  const edges = await query("offsets", "corridor_offset_check",
    { ...window, regionGuid, regionSlot, expectedLogicalName: parameterLogicalName, edgeCode: "ETW" });
  assert.equal(edges.status, "complete");
  assert.equal(edges.edgeCounts.agrees, 5);
  const transitions = await query("transitions", "corridor_transition_audit", { ...window, baselineGuid });
  assert.equal(transitions.status, "read");
  assert.equal(transitions.matching, 2);
  assert.equal(transitions.candidateOverlaps, 0);
  const controls = [...new Set(transitions.entries.flatMap(row => row.controlKeys))];
  assert.ok(["560", "570", "590", "600"].every(key => controls.includes(key)));
  const check = await query("links", "corridor_section_check",
    { corridorHandle, stationPlan: controls.map(stationKey => ({ baselineGuid, stationKey })) });
  assert.equal(check.coverage, "complete");
  assert.equal(check.stationsChecked, controls.length);
  assert.equal(check.findingCount, 0);

  const points = { corridorHandle, baselineGuid, startStation: 500, endStation: 700, pointCodes: ["Crown", "ETW"] };
  const readPoints = view => query("points-" + view, "corridor_points_by_code", { ...points, view });
  const full = await readPoints("rows");
  const table = await readPoints("table");
  const totals = await readPoints("summary");
  assert.equal(full.rows.length, 21);
  assert.equal(full.itemsListed, 84);
  assert.equal(table.itemsListed, full.itemsListed);
  assert.deepEqual(totals.rows, []);
  for (const result of [full, table, totals]) {
    assert.equal(result.coverage, "complete");
    assert.deepEqual(result.stationsByPointCode, { Crown: 21, ETW: 21 });
  }
  const encode = (obj, columns) => columns.map(key => obj[key]);
  assert.deepEqual(table.rows, full.rows.map(row => encode({
    ...row, points: row.points.map(point => encode(point, table.columns.points)),
  }, table.columns.rows)));
  assert.ok(JSON.stringify(table).length < JSON.stringify(full).length);
  const coded = await readPoints("archive");
  assert.equal(coded.archive.rows, 105);
  const edgeSlice = await page("right-edge", coded.archive.resultRef, {
    where: { kind: "point", side: "right", stationKey: { min: 570, max: 590 } },
    select: ["stationKey", "elevationToBaseline", "offset"],
  });
  assert.deepEqual(edgeSlice.rows, [["570", -0.028, 3.5], ["580", -0.028, 3.5], ["590", -0.028, 3.5]]);

  const section = { corridorHandle, baselineGuid, innerCode: "Crown", outerCode: "ETW",
    leftTargetPercent: -2.5, rightTargetPercent: -2.5, tolerancePoints: 0.2 };
  const summary = await query("exceptions", "road_section", section);
  assert.equal(summary.coverage, "complete");
  assert.equal(summary.measured, 202);
  assert.equal(summary.runCount, 1);
  const { first, last, side, count } = summary.deviations[0];
  assert.deepEqual({ first, last, side, count }, { first: "570", last: "590", side: "right", count: 3 });

  // An alternative brief explicitly *requires* the flatter section.
  // Supply its reference independently of the transition inventory.
  const design = { ...section, slopeSpans: [
    ["right", 560, 570, -2.5, -0.8, "Linear"],
    ["right", 570, 590, -0.8, -0.8, "Linear"],
    ["right", 590, 600, -0.8, -2.5, "Linear"],
  ] };
  const intentional = await query("intentional", "road_section", design);
  assert.equal(intentional.runCount, 0);
  assert.equal(intentional.statistics[1].schedule.compared, 101);
  assert.equal(intentional.statistics[1].schedule.coverage, "complete");
  const unplanned = await query("unexpected-repair", "road_section", design, "after");
  assert.equal(unplanned.runCount, 1);
  assert.equal(unplanned.deviations[0].count, 3);
  assert.ok(Math.abs(unplanned.deviations[0].deltaPoints + 1.7) < 1e-10);
  assert.equal(host.trace.at(-1).hits, 1);

  const expanded = await query("detail", "road_section", { ...section, view: "detail", limit: 150 });
  assert.ok(expanded.truncated.length && expanded.fullResult.resultRef);
  assert.equal(expanded.result.rowsComplete, false);
  assert.ok(expanded.result.rows.length < 101);
  assert.ok(expanded.result.rows.every(row => row.sides.length === 2));
  const tail = await page("last-detail", expanded.fullResult.resultRef, {
    offset: 100, select: ["stationKey", "sides.0.width", "sides.1.width"],
  });
  assert.deepEqual(tail.rows, [["1000", 3.5, 3.5]]);
  assert.equal(tail.snapshot.truncated, false);

  const capture = async phase => {
    const { archive } = await query("archive-" + phase, "road_section", { ...section, view: "archive" }, phase);
    assert.ok(archive.complete && archive.resultRef && archive.rows === 202);
    return archive.resultRef;
  };
  const before = await capture("before");
  const after = await capture("after");
  const moved = await capture("moved");
  const stale = await capture("stale");
  for (const name of ["archive-after", "archive-moved", "archive-stale"]) {
    const event = host.trace.find(row => row.name === name);
    assert.equal(event.hits, 1, name);
    assert.equal(event.attempts, 0, name);
  }
  const diff = await page("difference", after, {
    compareTo: before, select: ["stationKey", "side", "delta.slopePoints"],
  });
  assert.equal(diff.snapshot.comparison.unchanged, 199);
  assert.equal(diff.snapshot.comparison.movedInPlan, 0);
  assert.equal(diff.snapshot.comparison.nowWithin, 3);
  assert.deepEqual(diff.rows.map(r => [r[0], r[1]]), [["570", "right"], ["580", "right"], ["590", "right"]]);
  assert.ok(diff.rows.every(r => Math.abs(r[2] + 1.7) < 1e-10));
  const shift = await page("plan-shift", moved, {
    compareTo: after, distanceTolerance: 0.0045, select: ["stationKey", "side", "delta.outerShift", "delta.slopePoints"],
  });
  assert.equal(shift.snapshot.comparison.unchanged, 201);
  assert.equal(shift.snapshot.comparison.movedInPlan, 1);
  assert.ok(Math.abs(shift.snapshot.comparison.maxPlanShift - 0.005) < 1e-10);
  assert.deepEqual(shift.rows.map(r => [r[0], r[1], r[3]]), [["600", "left", 0]]);
  assert.ok(Math.abs(shift.rows[0][2] - 0.005) < 1e-10);
  const pending = await page("stale", stale, { compareTo: after }, 1);
  assert.equal(pending.snapshot.comparison.coverage, "unknown");
  assert.equal(pending.snapshot.comparison.reasons.stale, 202);
  const verify = { ...window, expectedTargetKeys: [{ regionGuid, targetKey: mapping.targetKey }] };
  const checked = await query("verify-mapping", "road_context", verify, "after");
  assert.equal(checked.verification.unchanged, 1);
  const replaced = await query("retargeted", "road_context", verify, "retargeted");
  assert.equal(replaced.assignments.assigned, 1);
  assert.equal(replaced.verification.changed, 1);
  const axis = { alignmentHandle: alignment, profileHandle: profile };
  const grid = await query("grid", "road_samples", { ...axis, startStation: 0, endStation: 1000,
    step: 10, offsets: [-3.5, 0, 3.5], view: "archive" });
  assert.equal(grid.archive.rows, 303);
  assert.equal(grid.completeRows, grid.archive.rows);
  const windowSlice = await page("grid-window", grid.archive.resultRef, {
    where: { stationKey: { min: 570, max: 590 }, offset: 3.5 }, select: ["x", "y", "axisProfileZ"],
  });
  assert.deepEqual(windowSlice.rows, [[570, -3.5, 90], [580, -3.5, 90], [590, -3.5, 90]]);
  const projection = await query("project-xy", "road_samples", {
    ...axis, samplePoints: windowSlice.rows.map(([x, y]) => ({ x, y })),
  });
  assert.equal(projection.mode, "nativeProjection");
  assert.deepEqual(projection.rows.map(row => [row[1], row[3]]), [["570", 3.5], ["580", 3.5], ["590", 3.5]]);
  const groups = await query("groups", "section_inventory", { alignmentHandle: alignment, limit: 0 });
  assert.equal(groups.total, 101);
  assert.deepEqual(groups.sampleLines, []);
  const [{ handle: groupHandle }] = groups.groups;
  assert.equal(groupHandle, "30");
  const lines = await query("lines", "section_inventory", { groupHandle, lineOffset: 56, limit: 5, groupLimit: 0 });
  assert.equal(lines.nextLineOffset, 61);
  assert.deepEqual(lines.sampleLines.map(l => l.stationKey), ["560", "570", "580", "590", "600"]);
  const lists = await query("quantities", "material_list_inventory", { groupHandle });
  assert.equal(lists.sampleLines, 101);
  assert.equal(lists.alignmentHandle, alignment);
  const selection = { groupHandle: lists.groupHandle, materialListGuid: lists.materialLists[0].guid };
  const volumes = await query("window", "material_quantity_report", {
    ...selection, startStation: lines.sampleLines[0].stationKey, endStation: lines.sampleLines.at(-1).stationKey, view: "summary",
  });
  assert.equal(volumes.coverage, "complete");
  assert.equal(volumes.incrementalTotalsForSelectedEndingStations.fill, 500);
  assert.equal(volumes.window.totals.fill, 400);
  assert.equal(volumes.window.intervals, 4);
  const report = await query("all-quantities", "material_quantity_report", {
    ...selection, startStation: 0, endStation: 1000, limit: 1, view: "archive",
  });
  assert.equal(report.archive.complete, true);
  assert.equal(report.archive.rows, 101);
  assert.equal(report.window.totals.fill, 10000);
  const increments = await page("quantity-rows", report.archive.resultRef, {
    where: { stationKey: { min: 560, max: 600 } }, select: ["previousStationKey", "stationKey", "incrementalFill"],
  });
  assert.deepEqual(increments.rows[0], ["550", "560", 100]);
  assert.equal(increments.rows.slice(1).reduce((sum, row) => sum + row[2], 0), volumes.window.totals.fill);
  const samples = { ...axis, stations: [1.234e-5, 570.0000000000001, 600.0123456789012], offsets: [-3.5, 3.5] };
  const typed = await query("samples-typed", "road_samples", samples);
  const stationKeys = typed.rows.filter((_, i) => i % 2 === 0).map(row => row[1]);
  assert.deepEqual(stationKeys.map(Number), samples.stations);
  assert.equal(stationKeys[0], "1.234E-05");
  // Reuse the live runner itself through the actual query binder and result
  // reader. Both labels on the same Hungarian surface link must be verified
  // even with a lower layer and reversed endpoint order.
  const steps = [];
  await inspectBuiltLanes({
    state: { baseline: baselineGuid, alignment: { startStation: 0 }, expectedDrawing: context.drawing,
      target: [regionGuid], handles: { corridor: corridorHandle, assembly: context.regions[0].assembly }, compareSections: true },
    samePath,
    step: async (id, _title, run) => {
      const details = {};
      await run({ details });
      steps.push(id);
      if (id === "R15") {
        assert.equal(details.stationKey, "25");
        assert.deepEqual([details.innerCode, details.outerCode], ["Tető", "FSSz"]);
        assert.deepEqual(details.linkCodes, ["Burkolat", "Tető"]);
        assert.deepEqual(details.shapeCodes, ["Tető", "層-α"]);
        assert.equal(details.codeInventory.built.items, 14);
      }
      if (id === "R16") assert.equal(details.linkOnly.measured, 2);
      if (id === "R18") assert.equal(details.stillOutside, 1);
      if (id === "R19") assert.deepEqual(details.visibleKinds, ["link"]);
    },
    read: (skill, params) => query("stock-" + skill + (params.view ? "-" + params.view : "") +
      (skill === "road_section" && !params.innerCode ? "-link" : params.styleHandle ? "-items" : ""), skill, params, "hungarian"),
    page: (ref, slice, limit) => page("stock-comparison", ref, slice, limit),
  });
  assert.deepEqual(steps, ["R15", "R16", "R16a", "R17", "R18", "R19"]);
  // Identify two different label systems from one surface definition. An
  // English stock label belongs to the lower layer of this custom fixture.
  const custom = (label, skill, params) => query("custom-" + label, skill, params, "custom");
  const survey = (label, params) => query("survey-" + label, "list_cogo_points", params, "survey");
  const codes = await survey("codes", { view: "codes", limit: 20 });
  assert.equal(codes.total, 2100);
  assert.equal(codes.withoutCode, 350);
  assert.equal(codes.unique, 4);
  assert.deepEqual(codes.rows.map(r => [r.code, r.count]), [["K|?", 700], [" K|? ", 350], ["k|?", 350], ["天 30", 350]]);
  const sampleSurvey = await survey("point", { codes: [codes.rows[1].code], limit: 1 });
  assert.equal(sampleSurvey.points[0].handle, codes.rows[1].exampleHandle);
  assert.equal(sampleSurvey.points[0].rawDescription, " K|? ");
  assert.equal(sampleSurvey.nextOffset, 1);
  const template = (label, params) => query("template-" + label, "road_design_readiness", params, "custom");
  const listFamilies = await template("first", { families: ["alignment", "profileViewBandSet"], limit: 3 });
  assert.equal(listFamilies.mode, "inventory");
  assert.equal(listFamilies.overallReady, null);
  assert.equal(listFamilies.dbmod, 4);
  assert.deepEqual(Object.keys(listFamilies.groups).sort(), ["alignment", "profileViewBandSet"]);
  assert.deepEqual(listFamilies.groups.alignment.sample, ["I", "i", "İ"]);
  assert.equal(listFamilies.groups.alignment.total, 4);
  assert.equal(listFamilies.groups.alignment.nextOffset, 3);
  const next = await template("last", { families: ["alignment"], rowOffset: listFamilies.groups.alignment.nextOffset });
  assert.deepEqual(next.groups.alignment.sample, ['軸 "A" / α']);
  assert.equal(next.groups.alignment.nextOffset, null);
  const requiredStyles = [
    ["alignment", next.groups.alignment.sample[0]], ["alignmentLabelSet", "Út, szelvény"],
    ["profile", "I\u0301v"], ["profileLabelSet", "平面"], ["profileView", "مقطع"],
    ["profileViewBandSet", listFamilies.groups.profileViewBandSet.sample[0]],
  ];
  const matched = await template("check", { requiredStyles, limit: 1 });
  assert.equal(matched.mode, "project");
  assert.equal(matched.complete, true);
  assert.equal(matched.overallReady, true);
  for (const [family] of requiredStyles) assert.equal(matched.groups[family].ready, true);
  const mismatched = await template("missing", { requiredStyles: [["profile", "Ív"], ["profileViewBandSet", "band (β)"]] });
  assert.equal(mismatched.overallReady, false);
  assert.deepEqual(mismatched.groups.profile.missing, ["Ív"]);
  assert.deepEqual(mismatched.groups.profileViewBandSet.missing, ["band (β)"]);
  const inventory = (label, params) => custom(label, "corridor_code_inventory", params);
  const styles = await custom("styles", "code_set_style_inventory", {});
  assert.deepEqual(styles.rows, [["71", "記号 / θ"]]);
  const entries = await custom("style", "code_set_style_inventory", { styleHandle: styles.rows[0][0] });
  assert.equal(entries.coverage, "visibleOnly");
  assert.deepEqual(entries.rows.slice(0, 3).map(r => r.slice(0, 2)), [["point", "R"], ["link", "R"], ["shape", "R"]]);
  assert.deepEqual(entries.rows[1].slice(3), ["right", "design"]);
  assert.deepEqual(entries.rows.slice(4).map(r => r[1]), [null, null]);
  const declared = await inventory("catalog", { corridorHandle });
  assert.equal(declared.rows.some(r => r[1] === "unused"), false);
  const targetsByCode = declared.rows.filter(([kind, , , refs]) => kind === "link" && refs.includes(0)).map(r => r[1]);
  assert.deepEqual(targetsByCode, ["R", "左/0"]);
  const layout = await inventory("layout", { assemblyHandle: context.regions[0].assembly });
  assert.equal(layout.partsRead, 2);
  assert.equal(layout.rows.length, 8);
  const scope = { corridorHandle, baselineGuid, startStation: "500", endStation: "700" };
  const observations = await inventory("built", scope);
  assert.equal(observations.coverage, "complete");
  assert.equal(observations.stationsRead, 21);
  assert.equal(observations.items, 378);
  assert.equal(observations.uncoded, 84);
  assert.equal(observations.rows.length, 18);
  assert.equal(observations.rowsComplete, true);
  // Check the grouped inventory against separate complete section reads.
  // Never rely on label order, and count a multi-coded object only once.
  const keyOf = (handle, kind, codes) => JSON.stringify([handle, kind, [...codes].sort()]);
  const independent = new Map(), grouped = new Map();
  function add(map, key, n) { map.set(key, (map.get(key) ?? 0) + n); }
  for (const [kind, codes, index, , stations, items] of observations.rows) {
    assert.equal(stations, 21);
    add(grouped, keyOf(observations.contexts[index].subassemblyHandle, kind, codes), items);
  }
  for (let station = 500; station <= 700; station += 10) {
    const full = await custom("section-" + station, "corridor_applied_section", {
      corridorHandle, baselineGuid, station: String(station), stationSnapTolerance: 0, includeUncoded: true, exactCodes: true,
    });
    assert.equal(full.geometryComplete, true);
    assert.equal(full.stationKey, String(station));
    assert.deepEqual(full.sharedCodes.map(row => [row.code, row.points, row.links, row.shapes]),
      [["R", 1, 1, 1], ["左/0", 1, 1, 1]]);
    for (const part of full.subassemblies) for (const kind of ["point", "link", "shape"]) {
      for (const item of part[kind + "s"]) add(independent, keyOf(part.handle, kind, item.codes), 1);
    }
  }
  assert.deepEqual(independent, grouped);
  const lower = await custom("misleading-name", "road_section", { ...scope, linkCode: "Top", exactCodes: true });
  assert.equal(lower.measured, 42);
  assert.deepEqual(lower.statistics.map(row => row.minSlope.percent), [0.5, 0.5]);
  const edgesBySide = observations.rows.filter(([kind, codes]) => kind === "link" && codes.some(c => targetsByCode.includes(c)));
  assert.equal(edgesBySide.length, 2);
  for (const [, codes, index, side, n, items, peak, first, last, , geometry] of edgesBySide) {
    const { subassemblyHandle } = observations.contexts[index];
    const innerCode = geometry.firstPointCodes[0], outerCode = geometry.lastPointCodes[0];
    const linkCode = codes.find(c => targetsByCode.includes(c));
    assert.deepEqual([n, items, peak, first, last], [21, 21, 1, "500", "700"]);
    assert.equal(outerCode, side === "left" ? " B-ή,左 " : "r");
    const measured = await custom("grade-" + side, "road_section", {
      ...scope, innerCode, outerCode, linkCode, side, subassemblyHandle, exactCodes: true,
    });
    assert.equal(measured.coverage, "complete");
    assert.equal(measured.measured, 21);
    assert.equal(measured.statistics[0].minSlope.percent, -2);
    const byLink = await custom("link-" + side, "road_section", { ...scope, linkCode, side, subassemblyHandle, exactCodes: true });
    assert.equal(byLink.linkOnly, true);
    assert.deepEqual(byLink.statistics, measured.statistics);
  }
  const shapes = await inventory("shape", { ...scope, kind: "shape", codes: ["層-α"] });
  assert.equal(shapes.items, 42);
  assert.ok(shapes.rows.every(row => row[10].uncodedLinks === 2 && row[10].area[1] === 0.558 &&
    row[10].boundaryCodes.some(set => set.includes("Top")) && row[10].boundaryCodes.some(set => set.includes("∑ P"))));
  const exact = await custom("shape-items", "corridor_points_by_code", {
    ...scope, exactCodes: true, pointCodes: [" B-ή,左 "], shapeCodes: ["層-α"], view: "table",
  });
  assert.equal(exact.itemsListed, 63);
  assert.equal(exact.stationsByShapeCode["層-α"], 21);
  assert.equal(exact.stationsByPointCode[" B-ή,左 "], 21);
  const checkCustom = await custom("audit", "corridor_section_check", {
    corridorHandle, startStation: 500, endStation: 700, exactCodes: true,
    overlapLinkCodes: targetsByCode, requiredShapeCodes: ["層-α"], minLinkLength: 0,
  });
  assert.equal(checkCustom.coverage, "complete");
  assert.ok(checkCustom.ruleCoverage.every(r => r.stationsEvaluated === 21));
  assert.equal(checkCustom.findingCount, 0);
  process.env.CIVIL3D_MCP_QUERY_CACHE = "literal";
  assert.deepEqual(await template("literal", { requiredStyles, limit: 1 }), matched);
  const literalEdge = await inventory("quoted", { ...scope, kind: "point", codes: ['层边 "A,B"\\1'] });
  assert.equal(literalEdge.items, 42);
  assert.deepEqual(literalEdge.rows[0][1], ['层边 "A,B"\\1']);
  const codeLiteral = await inventory("verbatim", { ...scope, kind: "point", codes: [" B-ή,左 "] });
  assert.equal(codeLiteral.items, 21);
  assert.deepEqual(codeLiteral.rows[0][1], [" B-ή,左 "]);
  const literal = await query("samples-literal", "road_samples", { ...samples, stations: stationKeys });
  assert.deepEqual(typed, literal, "binding must preserve the complete reply");
  assert.equal(typed.totalRows, 6);
}

const host = await fixture();
try {
  await inspect(host);
  if (!process.argv.includes("--json")) {
    console.table(host.trace);
    console.log("PASS offline MCP road workflow with 202 measurements, type binding, paging, a repair and a stale read");
  }
} finally {
  await host.close();
}
