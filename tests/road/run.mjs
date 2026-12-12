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
const features = ["drawingFile", "roadMath", "resultFiles", "resultPages", "queryParameters", "sectionComparison", "compactTables"];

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
          names: process.env.CIVIL3D_MCP_QUERY_CACHE === "literal" ? undefined : names }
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
  // reader. The controls must agree on the exact Hungarian top-link code even
  // with a second link label, a lower layer and reversed endpoint order.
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
        assert.deepEqual([details.innerCode, details.outerCode, details.linkCode], ["Tető", "FSSz", "Tető"]);
      }
      if (id === "R18") assert.equal(details.stillOutside, 1);
    },
    read: (skill, params) => query("stock-" + skill + (params.view ? "-" + params.view : ""), skill, params, "hungarian"),
    page: (ref, slice, limit) => page("stock-comparison", ref, slice, limit),
  });
  assert.deepEqual(steps, ["R15", "R16", "R16a", "R17", "R18"]);
  process.env.CIVIL3D_MCP_QUERY_CACHE = "literal";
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
