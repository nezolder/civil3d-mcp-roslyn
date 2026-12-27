// Offline tests of the live smoke runner (scripts/live-smoke). A small
// simulated Civil 3D answers the MCP calls, so the order of the run, its
// checks and its stop rules are tested without Civil 3D. Whether the cases
// pass in a real Civil 3D is only shown by a live run.

import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import test from "node:test";
import { fileURLToPath } from "node:url";
import { instanceId, readTable, roadData, writeId } from "./road-fixture.mjs";
import { resolveScriptCode } from "../../build/tools/scriptSource.js";
import {
  NAMES,
  acadArguments,
  csharpLiteral,
  designPvis,
  fillScript,
  groundElevation,
  isFixturePath,
  pickStartedInstance,
  readToolResult,
  renderMarkdown,
  runSmoke,
  selectStockTemplate,
  startupScript,
  surfacePoints,
} from "../../scripts/live-smoke/lib.mjs";

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "..");
const scriptDir = path.join(root, "scripts", "live-smoke", "csharp");
const SCRIPTS = Object.fromEntries(
  fs.readdirSync(scriptDir)
    .filter((name) => name.endsWith(".cs"))
    .map((name) => [path.basename(name, ".cs"), fs.readFileSync(path.join(scriptDir, name), "utf8")])
);
const FIXTURE = "C:\\Temp\\c3dmcp-smoke\\20261124\\mcp_smoke.dwg";
const PORT = 50123;

const text = (value) => ({ type: "text", text: JSON.stringify(value) });
const ok = (data, receipt) => ({ content: [text(data), ...(receipt ? [text({ receipt })] : [])] });
const failure = (code, outcome, receipt) => ({
  isError: true,
  content: [{ type: "text", text: `Execution failed: ${code}` }, ...(receipt ? [text({ receipt })] : [])],
  structuredContent: { ok: false, error: { code, outcome }, ...(receipt ? { receipt } : {}) },
});

function param(code, name) {
  const match = new RegExp(`^var ${name} = (.+); // smoke-param$`, "m").exec(code);
  if (!match) return undefined;
  const literal = match[1];
  if (literal.startsWith('"')) return literal.slice(1, -1);
  if (literal === "true" || literal === "false") return literal === "true";
  return Number(literal);
}

/** A simulated Civil 3D with just enough behaviour for the smoke run. */
const NEW_FEATURES = ["activeDrawing", "writeSafety", "drawingFile", "drawingSwitch", "openDrawings",
  "roadMath", "resultFiles", "resultPages", "rejectWrite", "writeStatus", "sectionComparison", "compactTables", "queryParameters", "corridorCodes"];

function simulatedCivil({ drawing = FIXTURE, missingStyle = false, corridorWarning = null, throwOn = null, pluginCommit = "abc", previewLeft = null, profileViewDbmod = 0, features = NEW_FEATURES } = {}) {
  const styles = {
    alignmentStyle: "A 路線 Δ", alignmentLabelSet: "Étiquettes",
    profileStyle: "Ist-Gelände", profileLabelSet: "標高",
    profileViewStyle: "Ö_II", profileViewBandSet: "Kóta 01", sectionStyle: "Basic",
  };
  const civil = {
    active: drawing,
    open: [{ databaseFilename: drawing, fingerprintGuid: "{F1}", isReadOnly: false }],
    calls: [],
    dbmod: 0,
    counts: { surfaces: 0, alignments: 0, corridors: 0, assemblies: 0, modelSpaceEntities: 0 },
    lines: new Map(),
    description: "",
    keys: new Set(),
    backups: [],
    handle: 0x100,
    handles: {},
    fileStamp: 0,
  };
  const nextHandle = (name) => {
    const handle = (civil.handle++).toString(16).toUpperCase();
    if (name) civil.handles[name] = handle;
    return handle;
  };
  const lineKey = (code) => ["x1", "y1", "x2", "y2"].map((name) => param(code, name)).join(",");

  function receipt(args, { committed = true, added = {}, modified = {}, items = [], rolledBack } = {}) {
    const preview = args.preview === true;
    const keep = committed && !preview;
    const dbmodBefore = civil.dbmod;
    if (keep) civil.dbmod = 1;
    let saved = false;
    let backupPath = null;
    if (keep && args.saveDrawing) {
      civil.dbmod = 0;
      civil.fileStamp++;
      saved = true;
    }
    if (!preview && args.backup) {
      backupPath = `C:\\backups\\mcp_smoke-${civil.backups.length}.dwg`;
      civil.backups.push(backupPath);
    }
    const group = (byType) => ({
      count: Object.values(byType).reduce((sum, value) => sum + value, 0),
      byType,
    });
    const changes = { added: { ...group(added), items }, modified: group(modified), erased: group({}) };
    if (rolledBack !== undefined) changes.rolledBack = rolledBack;
    // As the server passes it on: no drawing block for the expected drawing,
    // preview only when true, no backupPath without a copy.
    return {
      dbmodBefore,
      dbmodAfter: civil.dbmod,
      ...(preview ? { preview } : {}),
      committed: keep,
      ...(args.idempotencyKey ? { writeId } : {}),
      saved,
      ...(backupPath ? { backupPath } : {}),
      changes,
    };
  }

  function switchDrawing(args) {
    const target = args.params.filePath;
    let entry = civil.open.find((item) => item.databaseFilename === target);
    const opened = !entry;
    if (!entry) {
      entry = { databaseFilename: target, fingerprintGuid: "{F1}", isReadOnly: args.params.openReadOnly !== false };
      civil.open.push(entry);
    }
    const ranIn = civil.active;
    civil.active = target;
    const none = { count: 0, byType: {} };
    // The call ran in its expectedDrawing, so the server leaves the drawing block out.
    return ok({ success: true, requested: target, callRanIn: ranIn }, {
      dbmodBefore: civil.dbmod, dbmodAfter: civil.dbmod, committed: true, saved: false,
      changes: { added: { ...none, items: [] }, modified: none, erased: none, complete: true },
      drawingSwitch: {
        requested: target, openReadOnly: true, done: true, opened, alreadyActive: false, ms: 5,
        activeDrawing: { databaseFilename: target, fingerprintGuid: entry.fingerprintGuid, isReadOnly: entry.isReadOnly },
      },
    });
  }

  function runWrite(args) {
    if (args.skill === "switch_drawing") return switchDrawing(args);
    if (args.skill === "create_tin_surface") {
      civil.counts.surfaces++;
      const name = args.params.surfaceName === NAMES.surface ? "surface" : "comparison";
      return ok({ success: true, handle: nextHandle(name), pointCount: args.params.points.length },
        receipt(args, { added: { TinSurface: 1 } }));
    }
    if (args.skill === "create_tin_volume_surface") {
      assert.deepEqual(args.params, { baseSurfaceHandle: civil.handles.surface, comparisonSurfaceHandle: civil.handles.comparison,
        volumeSurfaceName: "MCP_Volume", cutFactor: 1.2, fillFactor: 0.9 });
      civil.counts.surfaces++;
      civil.volume = {
        success: true, handle: nextHandle("volume"), drawingUnits: "Meters", volumeUnits: "drawing units cubed",
        baseSurface: { handle: civil.handles.surface }, comparisonSurface: { handle: civil.handles.comparison },
        isOutOfDate: false, cutFactor: 1.2, fillFactor: 0.9,
        unadjustedCut: 38720, unadjustedFill: 25920, unadjustedNet: -12800, fillMinusCut: -12800,
        adjustedCut: 46464, adjustedFill: 23328, adjustedNet: -23136, adjustedFillMinusCut: -23136,
      };
      return ok(civil.volume, receipt(args, { added: { TinVolumeSurface: 1 } }));
    }
    if (args.skill === "create_polyline") {
      assert.equal(args.params.vertices.length, 4);
      if (args.params.closed) {
        const key = args.params.vertices[0][0] === 1095 ? "cut" : "fill";
        return ok({ success: true, closed: true, vertexCount: 4, handle: nextHandle(key) }, receipt(args, { added: { Polyline: 1 } }));
      }
      return ok({ success: true, handle: nextHandle("polyline") }, receipt(args, { added: { Polyline: 1 } }));
    }
    if (args.skill === "create_surface_profile_view" || args.skill === "create_sample_lines") {
      const r = receipt(args, { added: { Profile: 1 } });
      if (args.skill === "create_surface_profile_view" && profileViewDbmod !== 0) {
        // Seen live: the save went through, yet DBMOD kept the view bit.
        civil.dbmod = profileViewDbmod;
        r.dbmodAfter = profileViewDbmod;
      }
      if (args.skill === "create_surface_profile_view") {
        assert.equal(args.params.profileStyleName, styles.profileStyle);
        assert.equal(args.params.profileViewStyleName, styles.profileViewStyle);
        assert.equal(args.params.profileLabelSetName, styles.profileLabelSet);
        assert.equal(args.params.bandSetStyleName, styles.profileViewBandSet);
      }
      const reply = ok({ success: true, createdCount: 19,
        ...(args.skill === "create_sample_lines" ? { group: { handle: "AA12" } }
          : { profile: { style: styles.profileStyle }, profileView: { style: styles.profileViewStyle } }) }, r);
      // Civil 3D updates a new profile view after the save and marks the drawing modified again.
      if (args.skill === "create_surface_profile_view") civil.dirtyLater = true;
      return reply;
    }
    if (args.skill === "add_sample_line_stations_to_corridor") {
      const p = args.params;
      assert.equal(p.planOnly, true);
      assert.equal(p.sampleLineGroupHandle, "AA12");
      assert.equal(args.preview, true);
      assert.equal(args.saveDrawing, undefined);
      const r = receipt(args, { committed: false, rolledBack: true });
      const planKey = "3F".repeat(32);
      if (p.descriptionPrefix && p.expectedPlanKey) {
        assert.equal(p.expectedPlanKey, civil.partialCrossings ? "0".repeat(64) : planKey);
        if (civil.acceptChanged) return ok({ success: true }, r);
        return failure("CIVIL3D.WRITE_REJECTED", "reported_error", r);
      }
      if (p.expectedPlanKey) assert.equal(p.expectedPlanKey, planKey);
      const start = p.planOffset ?? 0;
      return ok({ success: true, planOnly: true, stationsAdded: 0, rebuilt: false, stationPlanCount: 19,
        stationsPlanned: 15, failedProjections: civil.partialCrossings ? 1 : 0, nextPlanOffset: start + 2,
        planKey: civil.partialCrossings ? null : planKey,
        planKeyStatus: civil.partialCrossings ? "incomplete" : p.expectedPlanKey ? "same" : "captured",
        source: { sampleLineGroupHandle: p.sampleLineGroupHandle }, target: { corridorHandle: p.corridorHandle },
        stationPlan: [start, start + 1].map(s => ({ baselineGuid: p.baselineGuid, stationKey: String(20 * s) })) }, r);
    }
    if (args.skill === "create_design_profile_from_pvis") {
      if (args.params.pviData.length === 1) {
        assert.equal(args.saveDrawing, true);
        assert.equal(args.requireClean, true);
        civil.keys.delete(args.idempotencyKey);
        return failure("CIVIL3D.WRITE_REJECTED", "reported_error", receipt(args, { committed: false, rolledBack: true }));
      }
      assert.deepEqual(args.params.pviData[1], [150, 104.2, 60]);
      return ok({ success: true, handle: nextHandle("design") }, receipt(args, { added: { Profile: 1 } }));
    }
    const code = args.code ?? "";
    if (args.skill === "create_alignment_from_polyline") {
      assert.deepEqual(args.params, { sourceHandle: civil.handles.polyline, alignmentName: NAMES.alignment,
        alignmentStyleName: styles.alignmentStyle, alignmentLabelSetName: styles.alignmentLabelSet });
      civil.counts.alignments++;
      return ok({ success: true, handle: nextHandle("alignment"), style: styles.alignmentStyle,
        sourcePreserved: true, sourceHandle: civil.handles.polyline, startStation: 0, endStation: 300, length: 300, entityCount: 3 },
        receipt(args, { added: { Alignment: 1 } }));
    }
    if (code.includes("a corridor along the fixture alignment")) {
      civil.counts.corridors++;
      civil.counts.assemblies++;
      return ok({ success: true, corridorHandle: nextHandle("corridor"), assemblyHandle: nextHandle("assembly"),
        subassemblies: corridorWarning ? [] : ["a", "mirrored"], subassemblyWarning: corridorWarning, outOfDate: false },
        receipt(args, { added: { Corridor: 1, Assembly: 1 } }));
    }
    if (code.includes("rebuilds the fixture corridor")) {
      civil.rebuilt = true;
      const reply = ok({ success: true, outOfDate: false }, receipt(args, { modified: { Corridor: 1 } }));
      civil.dirtyLater = true;
      return reply;
    }
    if (code.includes("adds one line and sets the alignment description")) {
      const handle = nextHandle();
      if (param(code, "failAfterChange")) {
        return failure("CIVIL3D.COMMAND_FAILED", "reported_error", receipt(args, { committed: false, rolledBack: true }));
      }
      const r = receipt(args, {
        added: { Line: 1 },
        modified: { Alignment: 1 },
        items: [{ type: "Line", handle }],
        rolledBack: args.preview ? true : undefined,
      });
      if (!args.preview) {
        // The alignment's dependents are updated after the command.
        if (args.saveDrawing) civil.dirtyLater = true;
        const key = lineKey(code);
        civil.lines.set(key, (civil.lines.get(key) ?? 0) + 1);
        civil.description = param(code, "marker");
      }
      return ok({ success: true, lineHandle: handle }, r);
    }
    if (code.includes("creates a layer and 3D polylines")) {
      assert.equal(args.preview, true);
      const count = param(code, "polylineCount");
      const r = receipt(args, {
        added: { Polyline3d: count, PolylineVertex3d: count * 5, SequenceEnd: count, LayerTableRecord: 1 },
        rolledBack: previewLeft === null,
      });
      if (previewLeft !== null) {
        // The receipt fault seen in the field: everything is gone, but the check counted leftovers.
        r.changes.leftAfterPreview = Object.values(previewLeft).reduce((sum, value) => sum + value, 0);
        r.changes.leftTypes = previewLeft;
        civil.dbmod = 1;
        r.dbmodAfter = 1;
      }
      return ok({ success: true, polylines: count, vertices: count * 5 }, r);
    }
    if (code.includes("changes nothing")) {
      return ok({ success: true }, receipt(args));
    }
    throw new Error(`unexpected write: ${code.slice(0, 80)}`);
  }

  function readFile(args) {
    const code = args.code ?? "";
    const info = { path: args.drawingFile, fingerprintGuid: "{F1}", openInThisCivil: false, state: "saved file as it is on disk" };
    const withFile = (data) => ({ content: [text(data), text({ drawingFile: info })] });
    const road = roadData(civil, args);
    if (road) return withFile(road);
    // The file is the backup copied before the probe write: no probe line, the old description.
    if (code.includes("how many lines lie on the given segment")) {
      return withFile({ lines: 0, description: "", databaseFilename: args.drawingFile, dbmod: civil.dbmod });
    }
    if (args.skill === "drawing_info") {
      return withFile({ drawing: { source: "saved file (drawingFile)", path: args.drawingFile }, objectCounts: { alignments: 1 } });
    }
    throw new Error(`unexpected file read: ${JSON.stringify(args).slice(0, 120)}`);
  }

  function runQuery(args) {
    if (args.drawingFile !== undefined) return readFile(args);
    const road = roadData(civil, args);
    if (road) return ok(road);
    const code = args.code ?? "";
    if (code.includes("identity of the active drawing")) {
      return ok({
        databaseFilename: civil.active,
        fingerprintGuid: "{F1}",
        dbmodAtEntry: civil.dbmod,
        dbmod: civil.dbmod,
        dbmodAfterInventory: civil.dbmod,
        drawingUnits: "Meters",
        counts: { ...civil.counts },
        styles,
      });
    }
    if (code.includes("how many lines lie on the given segment")) {
      return ok({ lines: civil.lines.get(lineKey(code)) ?? 0, description: civil.description, dbmod: civil.dbmod });
    }
    if (code.includes("whether the preview layer exists")) {
      return ok({ layerExists: false, polylines: 0, dbmod: civil.dbmod });
    }
    if (code === "return 1;") return ok(1);
    switch (args.skill) {
      case "road_design_readiness": {
        assert.equal(args.expectedDrawing.databaseFilename, civil.active);
        assert.deepEqual(args.params.requiredStyles, [
          ["alignment", styles.alignmentStyle], ["alignmentLabelSet", styles.alignmentLabelSet],
          ["profile", styles.profileStyle], ["profileLabelSet", styles.profileLabelSet],
          ["profileView", styles.profileViewStyle], ["profileViewBandSet", styles.profileViewBandSet],
        ]);
        const groups = Object.fromEntries(args.params.requiredStyles.map(([family]) => [family,
          { ready: !missingStyle || family !== "profileViewBandSet" }]));
        return ok({ success: true, mode: "project", complete: true, dbmod: civil.dbmod, overallReady: !missingStyle, groups });
      }
      case "drawing_info":
        return ok({ name: "x" });
      case "list_alignments":
        return ok({ count: 1, alignments: [{ name: NAMES.alignment }] });
      case "list_surfaces":
        return ok({ surfaces: [{ name: NAMES.surface }] });
      case "list_profiles":
        return ok({ profiles: [{ name: NAMES.groundProfile }, { name: NAMES.designProfile }] });
      case "section_inventory":
        assert.equal(args.params.lineOffset, 18);
        assert.equal(args.params.limit, 1);
        assert.equal(args.params.groupHandle, "AA12");
        return ok({ total: 19, groupTotal: 1, groups: [{ handle: "AA12" }], returned: 1, nextLineOffset: null,
          sampleLines: [{ groupHandle: "AA12", alignmentHandle: args.params.alignmentHandle, stationKey: "360", sectionCount: 1 }] });
      case "surface_elevation":
        return ok({ elevation: groundElevation(args.params.x, args.params.y) });
      case "profile_elevation_at_station":
        return ok({ elevation: 100.8 });
      case "station_offset":
        return ok({ station: Math.hypot(130, 25), offset: 0 });
      case "corridor_summary":
        return ok({ corridors: [{ name: NAMES.corridor, handle: civil.handles.corridor, isOutOfDate: true }] });
    }
    throw new Error(`unexpected query: ${JSON.stringify(args).slice(0, 120)}`);
  }

  function respond(name, args, wrongToken) {
    if (name === "civil3d_skills") {
      if (args.action === "result") return ok(readTable(civil, args));
      // The run matches its instance by port and process: fields of the full status only.
      if (args.action !== "status" || args.view !== "full") {
        throw new Error(`the smoke must ask for the full status: ${JSON.stringify(args)}`);
      }
      // As seen live: the first status can come before the plugin's first
      // look at the drawings; after an operation it has looked.
      civil.statusCalls = (civil.statusCalls ?? 0) + 1;
      const looked = civil.statusCalls > 1;
      if (args.idempotencyKey) assert.equal(args.instanceId, instanceId);
      const outcome = civil.keys.has(args.idempotencyKey) ? {
        state: "committed", committed: true, saved: true, saveRequested: true, hadError: false, writeId,
        drawing: { databaseFilename: civil.active, fingerprintGuid: "{F1}" },
      } : { state: "notRetained" };
      return ok({
        server: { commit: "abc" },
        instances: [{
          instanceId, ...(args.idempotencyKey ? { writeStatus: outcome } : {}),
          port: PORT, processId: 7, pluginBuild: { commit: pluginCommit }, buildMatchesServer: pluginCommit === "abc",
          authorized: !wrongToken, tokenRequired: true, operationInProgress: false, features,
          activeDrawingKnown: looked,
          activeDrawing: looked ? { databaseFilename: civil.active, fingerprintGuid: "{F1}",
            dbmod: civil.dbmod, observedAtUtc: "2026-12-12T12:15:00Z" } : null,
          ...(features.includes("openDrawings") && looked
            ? { openDrawings: civil.open.map((item) => ({ ...item, isActive: item.databaseFilename === civil.active })) }
            : {}),
        }],
      });
    }
    if (wrongToken) return failure("CIVIL3D.UNAUTHORIZED", "not_started");
    if (args.expectedDrawing && args.expectedDrawing.databaseFilename !== civil.active) {
      return failure("CIVIL3D.DRAWING_MISMATCH", "not_started");
    }
    if (name === "civil3d_query") return runQuery(args);
    if (args.idempotencyKey && civil.keys.has(args.idempotencyKey)) {
      return failure("CIVIL3D.IDEMPOTENCY_COMPLETED", "not_started");
    }
    if (args.requireClean && civil.dbmod !== 0) return failure("CIVIL3D.DRAWING_NOT_CLEAN", "not_started");
    if (args.idempotencyKey) civil.keys.add(args.idempotencyKey);
    return runWrite(args);
  }

  const makeClient = (wrongToken) => ({
    async callTool({ name, arguments: args }, options) {
      assert.ok(options?.timeout > 0, "every call carries a timeout");
      civil.calls.push({ name, args, wrongToken });
      if (civil.dirtyLater) {
        civil.dirtyLater = false;
        civil.dbmod = 1;
      }
      if (throwOn && throwOn(name, args)) throw new Error("Request timed out");
      return respond(name, args, wrongToken);
    },
  });
  civil.client = makeClient(false);
  civil.wrongTokenClient = makeClient(true);
  return civil;
}

function run(civil, overrides = {}) {
  return runSmoke({
    client: civil.client,
    wrongTokenClient: civil.wrongTokenClient,
    scripts: SCRIPTS,
    port: PORT,
    expectedPath: FIXTURE,
    fileExists: (file) => civil.backups.includes(file),
    fileDigest: async file => civil.backups.includes(file) ? "backup-digest" : "fixture-digest",
    fileStamp: (file) => {
      if (civil.backups.includes(file)) return "backup";
      assert.equal(file, civil.active);
      return String(civil.fileStamp);
    },
    timeouts: { callMs: 1000, writeMs: 2000 },
    sleep: async () => {},
    ...overrides,
  });
}

test("a full run against the simulated Civil 3D passes every case", async () => {
  const civil = simulatedCivil();
  const report = await run(civil);
  const failed = report.steps.filter((step) => step.status !== "pass");
  // W2b reports, as a warning, that Civil 3D marked the drawing modified
  // after the save; everything else passes.
  assert.deepEqual(failed.map((step) => [step.id, step.status]), [["W2b", "warn"]], JSON.stringify(failed, null, 2));
  assert.equal(report.ok, true);
  assert.deepEqual(report.roadChecks, {
    total: 23, passed: 23, complete: true, missing: [], skipped: [], warnings: [], failed: [],
  });
  assert.deepEqual(
    report.steps.map((step) => step.id),
    ["S1", "S1b", "S2", "S3", "F1", "F2", "F3", "F4", "F5", "F6", "F7", "R1", "R2", "R3", "R4", "R5", "R6", "R7", "R8", "R9",
      "R10", "R11", "R11a", "R12", "R12a", "R13", "R14",
      "W0", "W0a", "W0b", "W1", "W2", "W2b", "W2c", "D1", "D2", "D3", "D4", "W3", "W4", "W5", "W6", "W6a",
      "W7", "W7b", "W8", "W9", "R15", "R16", "R16a", "R17", "R18", "R19", "W10", "G1", "G2", "E1",
      "X1", "X2", "X3", "X4"]
  );
  // The fixture steps do not ask for a clean drawing, so a drawing Civil 3D
  // marks modified after a save does not stop them; the write cases do.
  const fixtureWrites = civil.calls.filter((item) => item.args.description?.startsWith("MCP smoke: ") && item.args.requireClean === false);
  assert.ok(fixtureWrites.length >= 7);
  assert.equal(report.steps.find((step) => step.id === "W9").details.rounds.length, 1, JSON.stringify(report.steps.find((step) => step.id === "W9")));
  // Every write names the drawing and carries a description. Only the switch
  // back runs in the backup copy that the first switch opened read-only.
  for (const call of civil.calls.filter((item) => item.name === "civil3d_execute")) {
    const back = call.args.description === "MCP smoke: back to the fixture";
    assert.equal(call.args.expectedDrawing.databaseFilename, back ? civil.backups[0] : FIXTURE);
    assert.match(call.args.description, /^MCP smoke: /);
  }
  // The file read and the switches did their part.
  const d1 = report.steps.find((step) => step.id === "D1");
  assert.equal(d1.details.read.lines, 0);
  assert.equal(d1.details.file.path, civil.backups[0]);
  assert.deepEqual(civil.calls.filter((item) => item.args.skill === "switch_drawing").map((item) => item.args.params.filePath),
    [civil.backups[0], FIXTURE]);
  assert.equal(civil.active, FIXTURE, "the run ends on the fixture");
  const clean = { entry: 0, beforeCounts: 0, afterInventory: 0 };
  const snapshot = { dbmod: 0, observedAtUtc: "2026-12-12T12:15:00Z" };
  assert.deepEqual(report.steps.find(step => step.id === "E1").details.dbmodTrace, clean);
  assert.deepEqual(report.steps.find(step => step.id === "X4").details.dbmodTrace,
    { beforeRead: snapshot, initial: clean, afterRead: snapshot });
  // Apart from the deliberate saves of the settle steps, only the idempotency
  // case sends a write a second time.
  const writes = civil.calls
    .filter((item) => item.name === "civil3d_execute" && item.args.description !== "MCP smoke: save until clean")
    .map((item) => JSON.stringify(item.args));
  const repeated = writes.filter((item, index) => writes.indexOf(item) !== index);
  assert.equal(repeated.length, 1);
  assert.match(repeated[0], /idempotencyKey/);
  const markdown = renderMarkdown(report, { "MCP server": "abc" });
  assert.match(markdown, /Generated road controls 23\/23 passed \(complete\)/);
  assert.match(markdown, /Result: \*\*pass\*\*/);
  assert.match(markdown, /\| W1 \| Preview/);
});

test("a Civil 3D that is still loading is asked again for its first read only", async () => {
  const notStarted = failure("CIVIL3D.COMMAND_CONTEXT_TIMEOUT", "not_started");
  for (const [refusals, firstCommandWaitMs, passes] of [[2, 60_000, true], [2, 0, false], [Infinity, 30_000, false]]) {
    const civil = simulatedCivil();
    let queries = 0, clock = 0;
    const report = await run(civil, {
      client: {
        async callTool(req, options) {
          if (req.name === "civil3d_query" && ++queries <= refusals) return notStarted;
          return civil.client.callTool(req, options);
        },
      },
      firstCommandWaitMs,
      now: () => clock,
      sleep: async (ms) => { clock += ms; },
    });
    const step = report.steps.find((item) => item.id === "S2");
    assert.equal(step.status, passes ? "pass" : "fail");
    assert.equal(report.ok, passes);
    assert.equal(step.details.waitedForFirstCommand, passes ? 2 : firstCommandWaitMs ? 6 : undefined);
    if (!passes) assert.ok(!civil.calls.some((item) => item.name === "civil3d_execute"), "nothing is written");
  }
});

test("X4 reports a transient or persistent DBMOD without saving either drawing", async () => {
  for (const later of [0, 1]) {
    const civil = simulatedCivil();
    let sinceSwitch = false;
    const after = [];
    const report = await run(civil, {
      client: {
        async callTool(req, options) {
          if (sinceSwitch) after.push(req.name);
          const reply = await civil.client.callTool(req, options);
          if (req.arguments.description === "MCP smoke: back to the fixture") {
            civil.dbmod = 1;
            sinceSwitch = true;
          }
          return reply;
        },
      },
      sleep: async ms => {
        if (sinceSwitch) {
          assert.equal(ms, 1500);
          civil.dbmod = later;
        }
      },
    });
    const step = report.steps.find(step => step.id === "X4");
    assert.equal(report.ok, true);
    assert.equal(step.status, "warn");
    assert.equal(step.details.dbmod, 1);
    assert.equal(step.details.dbmodLater, later);
    assert.equal(step.details.fileStampChanged, false);
    assert.equal(step.details.backupStampChanged, false);
    const trace = step.details.dbmodTrace;
    assert.equal(trace.beforeRead.dbmod, 1);
    assert.deepEqual(trace.initial, { entry: 1, beforeCounts: 1, afterInventory: 1 });
    assert.equal(trace.afterRead.dbmod, 1);
    assert.equal(trace.later.afterInventory, later);
    assert.deepEqual(after, ["civil3d_skills", "civil3d_query", "civil3d_skills", "civil3d_query"]);
  }
});

test("X4 notices a mark confined to a single stage even if later readings are clean", async () => {
  for (const stage of ["beforeRead", "entry", "beforeCounts", "afterInventory", "afterRead"]) {
    const civil = simulatedCivil();
    let back = false, statuses = 0, reads = 0;
    const report = await run(civil, {
      client: {
        async callTool(req, options) {
          const reply = await civil.client.callTool(req, options);
          if (back) {
            const data = JSON.parse(reply.content[0].text);
            if (req.name === "civil3d_skills") {
              if (stage === (++statuses === 1 ? "beforeRead" : "afterRead")) data.instances[0].activeDrawing.dbmod = 1;
            } else if (req.name === "civil3d_query" && ++reads === 1) {
              if (stage === "entry") data.dbmodAtEntry = 1;
              if (stage === "beforeCounts") data.dbmod = 1;
              if (stage === "afterInventory") data.dbmodAfterInventory = 1;
            }
            reply.content[0] = text(data);
          }
          if (req.arguments.description === "MCP smoke: back to the fixture") back = true;
          return reply;
        },
      },
    });
    const check = report.steps.find(step => step.id === "X4");
    assert.equal(check.status, "warn", stage);
    assert.ok(check.warnings.some(w => w.includes(stage)), stage);
    assert.equal(check.details.dbmodTrace.firstNonzero, stage);
    assert.equal(check.details.dbmodLater, 0);
    assert.equal(reads, 2);
    assert.equal(statuses, 2);
  }
});

test("X4 never assigns a cached reading to the wrong drawing or a replacement session", async () => {
  for (const what of ["copy", "fingerprint", "dbmod", "instance", "timeout", "missingEntry"]) {
    const civil = simulatedCivil();
    const after = [];
    let back = false;
    const report = await run(civil, {
      client: {
        async callTool(req, options) {
          if (back) after.push(req.name);
          if (back && what === "timeout") throw new Error("No status reply");
          const reply = await civil.client.callTool(req, options);
          if (back) {
            const data = JSON.parse(reply.content[0].text);
            if (req.name === "civil3d_skills") {
              const instance = data.instances[0];
              instance.activeDrawing.dbmod = 1;
              if (what === "copy") instance.activeDrawing.databaseFilename = civil.backups[0];
              if (what === "fingerprint") instance.activeDrawing.fingerprintGuid = "{F2}";
              if (what === "dbmod") instance.activeDrawing.dbmod = null;
              if (what === "instance") instance.instanceId = "other";
            }
            if (what === "missingEntry") delete data.dbmodAtEntry;
            reply.content[0] = text(data);
          }
          if (req.arguments.description === "MCP smoke: back to the fixture") back = true;
          return reply;
        },
      },
    });
    const check = report.steps.find(step => step.id === "X4");
    if (what === "timeout" || what === "instance" || what === "missingEntry") {
      assert.equal(check.status, "fail");
      assert.deepEqual(after, what === "missingEntry" ? ["civil3d_skills", "civil3d_query"] : ["civil3d_skills"]);
    } else {
      assert.equal(check.status, "warn");
      assert.equal(check.details.dbmodTrace.beforeRead, null);
      assert.equal(check.details.dbmodTrace.afterRead, null);
      assert.equal(check.details.dbmod, 0);
      assert.equal(check.details.dbmodLater, undefined);
    }
  }
});

test("X4 compares each DWG by content separately from its metadata and keeps digests local", async () => {
  for (const what of ["fixture", "backup", "unreadable", "same"]) {
    const civil = simulatedCivil();
    const seen = new Set();
    const report = await run(civil, {
      fileDigest: async file => {
        const name = file === FIXTURE ? "fixture" : "backup";
        if (what === "unreadable" && name === "backup") throw new Error("locked");
        const changed = seen.has(name) && what === name;
        seen.add(name);
        return "private-hash-" + name + (changed ? "-changed" : "");
      },
    });
    const check = report.steps.find(step => step.id === "X4");
    assert.equal(check.status, what === "same" ? "pass" : what === "unreadable" ? "warn" : "fail");
    assert.equal(check.details.fileStampChanged, false);
    assert.equal(check.details.backupStampChanged, false);
    assert.equal(check.details.fileContentChanged, what === "fixture");
    assert.equal(check.details.backupContentChanged, what === "unreadable" ? null : what === "backup");
    assert.ok(!JSON.stringify(report).includes("private-hash-"));
  }
});

test("Switch checks reject swapped sources, changed transactions and a modified initial inventory", async () => {
  for (const what of ["E1", "source", "fingerprint", "erased", "incomplete", "saved"]) {
    const civil = simulatedCivil();
    let final = false;
    const report = await run(civil, {
      client: {
        async callTool(req, options) {
          const reply = await civil.client.callTool(req, options);
          if (final && what === "E1" && req.arguments.code?.includes("identity of the active drawing")) {
            const data = JSON.parse(reply.content[0].text);
            reply.content[0] = text({ ...data, dbmodAfterInventory: 1 });
          }
          if (req.arguments.description === "MCP smoke: back to the fixture") {
            const data = JSON.parse(reply.content[0].text);
            const { receipt } = JSON.parse(reply.content[1].text);
            if (what === "source") data.callRanIn = FIXTURE;
            if (what === "fingerprint") receipt.drawingSwitch.activeDrawing.fingerprintGuid = "{OTHER}";
            if (what === "erased") receipt.changes.erased.count = 1;
            if (what === "incomplete") receipt.changes.complete = false;
            if (what === "saved") receipt.saved = true;
            return ok(data, receipt);
          }
          if (req.arguments.code?.includes("whether the preview layer exists")) final = true;
          return reply;
        },
      },
    });
    assert.equal(report.ok, false, what);
    const failed = report.steps.filter(step => step.status === "fail");
    assert.deepEqual(failed.map(step => step.id), [what === "E1" ? "E1" : "X3"], what);
    if (what === "E1") assert.ok(!civil.calls.some(c => c.args.skill === "switch_drawing"));
    else assert.equal(civil.calls.at(-1).args.skill, "switch_drawing");
  }
});

test("X4 fails when a file stamp or object count changes, or the wrong drawing replies", async () => {
  for (const what of ["fixture", "backup", "count", "identity"]) {
    const civil = simulatedCivil();
    let back = false;
    const report = await run(civil, {
      fileStamp: file => {
        const changed = civil.backups.includes(file) ? what === "backup" : what === "fixture";
        return back && changed ? "changed" : "stamp";
      },
      client: {
        async callTool(req, options) {
          const reply = await civil.client.callTool(req, options);
          if (back && what === "identity") {
            const data = JSON.parse(reply.content[0].text);
            reply.content[0] = text({ ...data, fingerprintGuid: "{F2}" });
          }
          if (req.arguments.description === "MCP smoke: back to the fixture") {
            back = true;
            if (what === "count") civil.counts.surfaces++;
          }
          return reply;
        },
      },
    });
    assert.equal(report.ok, false, what);
    assert.equal(report.steps.find(step => step.id === "X4").status, "fail");
  }
});

test("the actual named-recipe binder accepts the complete generated smoke run", async () => {
  const civil = simulatedCivil();
  const report = await run(civil, { earthwork: true });
  assert.equal(report.ok, true, JSON.stringify(report.steps.filter(step => step.status === "fail")));
  const named = new Set();
  for (const { name, args } of civil.calls) {
    if (!args.skill) continue;
    const body = resolveScriptCode(args, name);
    assert.ok(body.length > 10, args.skill);
    named.add(args.skill);
  }
  for (const skill of ["profile_design_check", "road_context", "road_samples", "change_impact", "material_list_inventory", "road_locator",
    "create_tin_volume_surface", "surface_volume", "bounded_volumes", "compare_surface_elevations",
    "corridor_target_audit", "corridor_transition_audit", "code_set_style_inventory", "corridor_code_inventory", "corridor_points_by_code", "corridor_applied_section", "road_section", "corridor_section_check"])
    assert.ok(named.has(skill), skill);
  const status = civil.calls.filter(c => c.args.action === "status" && c.args.idempotencyKey);
  assert.equal(status.length, 2);
  assert.ok(status.every(c => c.args.instanceId === instanceId));
  assert.equal(civil.calls.filter(c => c.args.action === "result").length, 4);
});

test("the optional earthwork controls agree with independent cell integration on the generated grids", async () => {
  const civil = simulatedCivil();
  const report = await run(civil, { earthwork: true });
  assert.equal(report.roadChecks.total, 29);
  assert.equal(report.roadChecks.passed, 29);
  assert.equal(report.roadChecks.complete, true);
  const calls = civil.calls.map(c => c.args);
  const details = id => report.steps.find(step => step.id === id).details;
  assert.equal(details("F1").pointCount, 189);
  assert.equal(details("V1").pointCount, 189);
  assert.equal(details("V2").beforeCreate.valid, 3);
  assert.equal(details("V3").beforeBoundary.fillMinusCut, -12800);
  assert.equal(details("V3").fileStampChanged, true);
  assert.equal(calls.filter(r => r.skill === "compare_surface_elevations").length, 1);
  assert.equal(calls.filter(r => r.skill === "surface_volume").length, 3);
  assert.equal(calls[calls.findIndex(r => r.skill === "create_tin_volume_surface") - 1].skill, "compare_surface_elevations");
  assert.equal(calls[calls.findIndex(r => r.skill === "create_polyline") - 1].skill, "surface_volume");
  const [a, b] = calls.filter(r => r.skill === "create_tin_surface");
  assert.equal(a.params.points.length, 189);
  assert.equal(b.params.points.length, 189);
  const depths = new Map();
  for (const [i, [x, y, z]] of a.params.points.entries()) {
    const [east, north, other] = b.params.points[i];
    assert.deepEqual([east, north], [x, y]);
    depths.set(x + "," + y, other - z);
  }
  let cut = 0, fill = 0;
  for (let x = 1000; x < 1400; x += 20) {
    for (let y = 1920; y < 2080; y += 20) {
      const heights = [[x, y], [x + 20, y], [x + 20, y + 20], [x, y + 20]].map(xy => depths.get(xy.join(",")));
      // Linear difference. No cell straddles the zero line.
      assert.ok(Math.min(...heights) >= 0 || Math.max(...heights) <= 0);
      const volume = 400 * heights.reduce((a, b) => a + b) / 4;
      cut += Math.max(-volume, 0);
      fill += Math.max(volume, 0);
    }
  }
  assert.ok(Math.abs(cut - 38720) < 1e-6 && Math.abs(fill - 25920) < 1e-6);
  const squares = calls.filter(r => r.skill === "create_polyline" && r.params.closed);
  assert.equal(squares.length, 2);
  for (const [i, { params: { vertices } }] of squares.entries()) {
    const [[west, south], [east], [, north]] = vertices;
    const area = (east - west) * (north - south);
    const centreX = (east + west) / 2;
    const depth = (depths.get(centreX + ",2040") + depths.get(centreX + ",2060")) / 2;
    assert.equal((south + north) / 2, 2050);
    assert.ok(Math.abs(area * depth - [-120, 80][i]) < 1e-6);
  }
  assert.ok(calls.filter(r => r.skill === "bounded_volumes").some(r => r.drawingFile === civil.backups[0]));
  const saved = report.steps.find(s => s.id === "D5").details;
  assert.equal(saved.totals.fillMinusCut, -40);
  assert.equal(saved.totals.adjustedFillMinusCut, -72);
});

test("the live run distinguishes a rolled-back volume from an unsaved boundary and never resends either", async () => {
  for (const [id, skill, committed, code] of [
    ["V2", "create_tin_volume_surface", false, "CIVIL3D.TRANSACTION_FAILED"],
    ["V3", "create_polyline", true, "CIVIL3D.SAVE_FAILED"],
  ]) {
    const civil = simulatedCivil();
    let afterError = 0;
    let injected = false;
    const report = await run(civil, { earthwork: true, client: {
      async callTool(req, options) {
        if (injected) afterError++;
        if (req.arguments.skill !== skill) return civil.client.callTool(req, options);
        injected = true;
        const changes = committed
          ? { added: { count: 1 }, modified: { count: 0 }, erased: { count: 0 }, complete: true }
          : { rolledBack: true };
        return failure(code, "reported_error", { committed, saved: false, dbmodBefore: 0,
          dbmodAfter: Number(committed), changes, backupPath: "NOT_FOR_THE_REPORT" });
      },
    } });
    assert.equal(report.ok, false);
    assert.deepEqual(report.roadChecks.failed, [id]);
    assert.equal(afterError, 0);
    const details = report.steps.find(step => step.id === id).details;
    assert.equal(details.fileStampChanged, false);
    if (id === "V2") assert.deepEqual(details.beforeCreate.samples.map(s => s.difference), [-1.2, 0, 0.8]);
    else assert.equal(details.beforeBoundary.adjustedFillMinusCut, -23136);
    const evidence = details.writes;
    assert.equal(evidence.length, 1);
    const [item] = evidence;
    assert.equal(item.errorCode, code);
    assert.equal(item.committed, committed);
    assert.equal(item.saved, false);
    assert.equal(item.dbmodAfter, Number(committed));
    assert.equal(item.added, committed ? 1 : null);
    assert.equal(item.rolledBack, committed ? undefined : true);
    assert.equal(item.saveRequested, true);
    assert.equal(item.operation, skill);
    assert.doesNotMatch(JSON.stringify(evidence), /NOT_FOR_THE_REPORT/);
    if (committed) assert.match(report.stopped, /Do not replay/);
    assert.ok(renderMarkdown(report).includes("committed=" + committed + ", saved=false, DBMOD 0 → " + Number(committed)));
  }
});

test("even an optional corridor step stops all calls on a failed or uncertain save", async () => {
  for (const reply of [
    failure("CIVIL3D.SAVE_FAILED", "reported_error", { committed: true, saved: false }),
    failure("CIVIL3D.TRANSACTION_FAILED", "reported_error", { committed: null, commitUncertain: true }),
    ok({ success: true }, { committed: true, saved: true, saveSettle: { stopped: "extraSaveFailed" } }),
    ok({ success: true }),
  ]) {
    const civil = simulatedCivil();
    let sent = 0;
    const report = await run(civil, { client: {
      async callTool(req, options) {
        if (sent) sent++;
        if (req.arguments.description !== "MCP smoke: corridor") return civil.client.callTool(req, options);
        sent++;
        return reply;
      },
    } });
    assert.equal(sent, 1);
    assert.equal(report.ok, false);
    assert.deepEqual(report.roadChecks.failed, ["F7"]);
    assert.match(report.stopped, /Do not replay/);
  }
});

test("incorrect earthwork evidence fails the requested control and stops further writes", async () => {
  for (const [id, skill, change] of [
    ["V2", "compare_surface_elevations", d => { d.surfaceA.isOutOfDate = true; }],
    ["V2", "compare_surface_elevations", d => { delete d.surfaceB.isOutOfDate; }],
    ["V2", "compare_surface_elevations", d => { d.surfaceB = d.surfaceA; }],
    ["V2", "compare_surface_elevations", d => { d.samples[0].difference *= -1; }],
    ["V2", "compare_surface_elevations", d => { d.samples[1].elevationB = null; }],
    ["V2", "compare_surface_elevations", d => { d.valid--; }],
    ["V2", "compare_surface_elevations", d => { d.samples[1].statusA = "outside_surface"; }],
    ["V2", "compare_surface_elevations", d => { d.units = "Feet"; }],
    ["V2", "create_tin_volume_surface", d => { d.baseSurface = d.comparisonSurface; }],
    ["V2", "create_tin_volume_surface", d => { d.adjustedFillMinusCut *= -1; }],
    ["V3", "surface_volume", d => { d.isOutOfDate = true; }],
    ["V3", "surface_volume", d => { d.fillVolume = 0; }],
    ["V5", "surface_volume", d => { d.fillMinusCut *= -1; }],
    ["V5", "bounded_volumes", d => { d.boundaries[0].adjustedCut = 120; }],
    ["V5", "bounded_volumes", d => { d.complete = false; }],
    ["D5", "surface_volume", d => { d.isOutOfDate = true; }],
    ["D5", "bounded_volumes", d => { d.totals.fillMinusCut = 40; }],
    ["D5", "bounded_volumes", d => { d.boundaries[1].boundaryArea = 0; }],
  ]) {
    const civil = simulatedCivil();
    const call = civil.client.callTool;
    let injectedAt;
    const report = await run(civil, { earthwork: true, client: {
      async callTool(request, options) {
        const reply = await call(request, options);
        const args = request.arguments;
        if (args.skill === skill && Boolean(args.drawingFile) === (id === "D5") &&
            (id !== "V5" || civil.handles.cut)) {
          const data = JSON.parse(reply.content[0].text);
          change(data);
          reply.content[0] = text(data);
          injectedAt = civil.calls.length;
        }
        return reply;
      },
    } });
    assert.ok(injectedAt);
    assert.equal(report.ok, false);
    assert.equal(report.roadChecks.complete, false);
    assert.deepEqual(report.roadChecks.failed, [id]);
    assert.equal(civil.calls.length, injectedAt);
  }
});

test("Hungarian BasicLane codes are discovered from the fresh upper links after W8", async () => {
  const civil = simulatedCivil();
  civil.codes = ["Tető", "FSSz", "Tető", "Burkolat"];
  const report = await run(civil, { earthwork: true });
  const details = id => report.steps.find(step => step.id === id).details;
  assert.equal(report.ok, true, JSON.stringify(report.steps.filter(step => step.status === "fail")));
  assert.equal(report.roadChecks.passed, 29);
  assert.equal(details("F7").outOfDate, false);
  assert.equal(details("R9").outOfDate, true);
  assert.equal(details("R12").outOfDate, true);
  assert.equal(details("R15").corridorOutOfDate, false);
  assert.deepEqual([details("R15").innerCode, details("R15").outerCode], civil.codes.slice(0, 2));
  assert.deepEqual(details("R15").linkCodes, ["Burkolat", "Tető"]);
  assert.equal(details("R15").codeInventory.built.items, 14);
  assert.deepEqual(details("R15").sides.map(s => s.width), [3.6, 3.6]);
  assert.equal(details("R16").sides[1].deltaPoints, -1);
  assert.equal(details("R16a").expected, -2);
  assert.deepEqual(details("R17").rules.map(r => [r.rule, r.code]), [
    ["overlap", "Burkolat"], ["overlap", "Tető"], ["shape", "Layer 1"], ["shape", "Tető"],
  ]);
  assert.equal(details("R16").linkOnly.mode, true);
  assert.deepEqual(details("R19").visibleKinds, ["shape"]);
  assert.equal(details("R18").unknown, 0);
  assert.equal(details("R18").maxPlanShift, 0);
  assert.equal(details("R18").stillOutside, 1);
  for (const { name, args } of civil.calls) {
    if (!args.skill) continue;
    assert.ok(resolveScriptCode(args, name).length > 10, args.skill);
  }
});

test("the stock proof follows physical membership, including aliases and misleading familiar names", async () => {
  for (const codes of [["A", "a", "C3", "C4"], ["Ú/角", " край ", "Tető", "上下,→"], ["a", "b", "Top", "k"]]) {
    const civil = simulatedCivil();
    civil.codes = codes;
    civil.lowerLabels = [codes[2]];
    const report = await run(civil);
    assert.equal(report.ok, true, JSON.stringify(report.steps.filter(s => s.status === "fail")));
    const measured = report.steps.find(s => s.id === "R15").details;
    assert.deepEqual(measured.linkCodes, [codes[3]]);
    assert.equal(measured.innerCode, codes[0]);
    assert.equal(measured.outerCode, codes[1]);
  }
});

test("stock controls refuse labels shared with a different physical layer", async () => {
  const civil = simulatedCivil();
  civil.codes = ["C1", "C2", "C3", "C4"];
  civil.lowerLabels = ["C4", "C3"];
  const report = await run(civil);
  const failed = report.steps.find(step => step.id === "R15");
  assert.equal(failed.status, "fail");
  assert.match(failed.problems[0], /unambiguous common top link/);
  assert.equal(failed.details.laneCandidates.length, 2);
  assert.deepEqual(report.roadChecks.missing, ["R16", "R16a", "R17", "R18"]);
  assert.equal(report.roadChecks.complete, false);
  assert.ok(!civil.calls.some(c => c.args.skill === "road_section"));
});

test("the runner catches wrong engineering values even in successful tool replies", async () => {
  const cases = [
    ["R5", a => a.skill === "section_inventory", d => { d.sampleLines[0].sectionCount = 0; }],
    ["R10", a => a.skill === "profile_design_check" && !a.drawingFile, d => { d.heights[0].actual = 104.2; }],
    ["R11", a => a.skill === "road_samples" && !a.drawingFile, d => { d.rows[0][5] += 0.02; }],
    ["R11", a => a.skill === "road_samples" && !a.drawingFile, d => { d.rows[3][6] -= 0.01; }],
    ["R11a", a => a.skill === "material_list_inventory", d => { d.sampleLines--; }],
    ["R12", a => a.skill === "road_context" && !a.drawingFile, d => { d.baselines[0].profile = "AA"; }],
    ["R12a", a => a.skill === "road_locator", d => { d.candidates[0].offset *= -1; }],
    ["R12a", a => a.skill === "road_locator", d => { d.total = 2; }],
    ["R12a", a => a.skill === "road_locator", d => { d.candidates[0].nearBuiltKey = "75"; }],
    ["R13", a => a.skill === "change_impact", d => { d.edges[0].source = "AB"; }],
    ["R14", a => a.skill === "corridor_transition_audit", d => { d.readErrors = 1; }],
    ["R15", a => a.skill === "corridor_code_inventory" && a.params.view === "catalog", d => { d.coverage = "partial"; }],
    ["R15", a => a.skill === "corridor_code_inventory" && a.params.view === "layout", d => { d.partsRead = 0; }],
    ["R15", a => a.skill === "corridor_code_inventory" && a.params.view === "built", d => { d.contexts[0].regionGuids = []; }],
    ["R15", a => a.skill === "corridor_code_inventory" && a.params.view === "built", d => { d.rowsComplete = false; }],
    ["R15", a => a.skill === "corridor_code_inventory" && a.params.view === "built", d => { d.rows[0][0] = "shape"; }],
    ["R15", a => a.skill === "corridor_code_inventory" && a.params.view === "built", d => {
      d.rows.find(r => r[0] === "link")[10].lastPointCodes = []; }],
    ["R15", a => a.skill === "corridor_code_inventory" && a.params.view === "built", d => {
      d.rows.find(r => r[0] === "shape")[10].area = [-1,0]; }],
    ["R17", a => a.skill === "corridor_section_check", d => { d.ruleCoverage.pop(); }],
    ["R15", a => a.skill === "corridor_points_by_code", d => { d.rows[0].profileElevation = null; }],
    ["R15", a => a.skill === "corridor_points_by_code", d => { d.corridorOutOfDate = true; }],
    ["R15", a => a.skill === "corridor_points_by_code", d => { d.rows[0].points = []; }],
    ["R15", a => a.skill === "corridor_points_by_code", d => { d.rowsComplete = false; }],
    ["R15", a => a.skill === "corridor_applied_section", d => { d.corridorOutOfDate = true; }],
    ["R15", a => a.skill === "corridor_applied_section", d => { d.stationKey = "50.000000000000085"; }],
    ["R15", a => a.skill === "corridor_applied_section", d => { d.regions = []; }],
    ["R15", a => a.skill === "corridor_applied_section", d => { d.geometryComplete = false; }],
    ["R15", a => a.skill === "corridor_applied_section", d => { d.subassemblies[0].links.push(d.subassemblies[0].links[0]); }],
    ["R15", a => a.skill === "corridor_applied_section", d => { d.subassemblies[1].links[0].codes = ["Unrelated"]; }],
    ["R16", a => a.skill === "road_section" && a.params.view === "detail", d => { d.rebuildDisabledStations = 1; }],
    ["R16", a => a.skill === "road_section" && !a.params.innerCode, d => { d.linkOnly = false; }],
    ["R16", a => a.skill === "road_section" && !a.params.innerCode, d => { d.rows[0].sides[0].width += 0.1; }],
    ["R16", a => a.skill === "road_section" && !a.params.innerCode, d => { d.rows[0].sides[0].subassembly = "73"; }],
    ["R19", a => a.skill === "code_set_style_inventory" && a.params.styleHandle, d => { d.rows[0][1] = "fake"; }],
    ["R19", a => a.skill === "code_set_style_inventory" && a.params.styleHandle, d => { d.coverage = "complete"; }],
    ["R16a", a => a.params?.slopeSpans, d => { d.corridorOutOfDate = true; }],
    ["R17", a => a.skill === "corridor_section_check", d => { d.ruleCoverage[0].stationsEvaluated = 0; }],
    ["R18", a => a.action === "result" && a.slice.compareTo, d => { d.snapshot.comparison.maxPlanShift = null; }],
    ["R18", a => a.skill === "road_section" && a.params.view === "archive", d => { d.baselineRebuildEnabled = false; }],
    ["R16", a => a.skill === "road_section" && a.params.view === "detail", d => { d.deviations[0].side = "left"; }],
    ["R16", a => a.skill === "road_section" && a.params.view === "detail", d => { d.rows[0].sides[1].deltaPoints = 1; }],
    ["R16a", a => a.params?.slopeSpans, d => { d.rows[0][4][1][2] = -1; }],
    ["R16a", a => a.params?.slopeSpans, d => { d.statistics[0].schedule.compared = 0; }],
    ["R17", a => a.skill === "corridor_section_check", d => { d.coverage = "partial"; }],
    ["R18", a => a.action === "result" && a.slice.compareTo, d => { d.snapshot.comparison.changed = 1; }],
    ["R18", a => a.action === "result" && a.slice.compareTo, d => { d.snapshot.comparison.maxPlanShift = 0.05; }],
    ["R18", a => a.action === "result" && a.slice.compareTo, d => { d.rows[0].status = "within"; }],
    ["D2", a => a.skill === "profile_design_check" && a.drawingFile, d => { d.keyStatus = "changed"; }],
    ["D3", a => a.action === "result" && a.slice.where, d => { d.indices = [0, 1, 2]; }],
    ["D3", a => a.action === "result" && a.slice.offset, d => { d.snapshot.storage = "active"; }],
    ["D4", a => a.skill === "road_context" && a.drawingFile, d => { d.regions[0].regionGuid = "other"; }],
    ["D4", a => a.skill === "road_context" && a.drawingFile, d => { d.coverage.readErrors = 2; }],
    ["D4", a => a.skill === "road_context" && a.drawingFile, d => { d.status = "complete"; d.regions[0].mapping.targetKey = "2".repeat(64); }],
    ["W0b", a => a.params?.planOffset === 2, d => { d.planKeyStatus = "captured"; }],
    ["W0b", a => a.params?.planOnly && !a.params.expectedPlanKey, d => { d.stationsAdded = 1; }],
    ["W6a", a => a.action === "status" && a.idempotencyKey?.startsWith("mcp-smoke-"),
      d => { d.instances[0].writeStatus.writeId = "9".repeat(32); }],
  ];
  for (const [id, match, change] of cases) {
    const civil = simulatedCivil();
    const call = civil.client.callTool;
    const report = await run(civil, { client: {
      async callTool(request, options) {
        const reply = await call(request, options);
        if (match(request.arguments)) {
          const data = JSON.parse(reply.content[0].text);
          change(data);
          reply.content[0] = text(data);
        }
        return reply;
      },
    } });
    assert.equal(report.steps.find(s => s.id === id)?.status, "fail", id);
    assert.equal(report.ok, false, id);
    assert.equal(report.roadChecks.complete, false, id);
    assert.ok(report.roadChecks.failed.includes(id), id);
    if (id === "W6a") assert.equal(report.steps.find(s => s.id === "W7").status, "skip");
    else if (id === "W0b") assert.equal(report.steps.find(s => s.id === "W1").status, "skip");
    else assert.equal(report.stopped, null, id);
  }
});

test("incomplete crossings give a warning and accepting a changed plan stops further writes", async () => {
  for (const partialCrossings of [false, true]) {
    const civil = simulatedCivil();
    civil.partialCrossings = partialCrossings;
    civil.acceptChanged = !partialCrossings;
    const report = await run(civil);
    assert.equal(report.steps.find(s => s.id === "W0b").status, partialCrossings ? "warn" : "fail");
    assert.equal(report.roadChecks.complete, false);
    if (partialCrossings) assert.deepEqual(report.roadChecks.warnings, ["W0b"]);
    else assert.ok(report.roadChecks.skipped.includes("W6a"));
    assert.equal(report.steps.find(s => s.id === "W1").status, partialCrossings ? "pass" : "skip");
    assert.equal(civil.calls.filter(c => c.args.skill === "add_sample_line_stations_to_corridor").length,
      partialCrossings ? 2 : 3);
  }
});

test("a refusal with a changed file stamp stops the sequence before further writes", async () => {
  const civil = simulatedCivil();
  let time = 0;
  const report = await run(civil, { fileStamp: () => String(++time) });
  assert.equal(report.steps.find(s => s.id === "W0a")?.status, "fail");
  assert.equal(report.steps.find(s => s.id === "W1")?.status, "skip");
  assert.match(civil.calls.at(-1).args.description, /reject a single PVI/);
});

test("a lost archive page also stops all subsequent calls", async () => {
  const civil = simulatedCivil({ throwOn: (_name, args) => args.action === "result" && !args.slice.compareTo });
  const report = await run(civil);
  assert.equal(report.steps.find(s => s.id === "D3")?.status, "fail");
  assert.equal(civil.calls.at(-1).args.action, "result");
  assert.equal(report.steps.find(s => s.id === "W3")?.status, "skip");
});

test("the saved grid also works with inline rows on a server with files disabled", async () => {
  const civil = simulatedCivil();
  const call = civil.client.callTool;
  const report = await run(civil, { client: {
    async callTool(request, options) {
      const reply = await call(request, options);
      if (request.arguments.action === "status") {
        const data = JSON.parse(reply.content[0].text);
        data.server.resultFiles = false;
        reply.content[0] = text(data);
      }
      return reply;
    },
  } });
  assert.equal(report.steps.find(s => s.id === "D3")?.status, "pass");
  assert.equal(report.roadChecks.complete, false);
  assert.deepEqual(report.roadChecks.missing, ["R18"]);
  assert.deepEqual(report.roadChecks.warnings, ["S1b"]);
  assert.ok(!civil.calls.some(c => c.args.action === "result" || c.args.params?.view === "archive"));
});

test("a preview reported as not rolled back fails W10 and names what was left", async () => {
  const civil = simulatedCivil({ previewLeft: { SequenceEnd: 3 } });
  const report = await run(civil);
  const w10 = report.steps.find((step) => step.id === "W10");
  assert.equal(w10.status, "fail");
  assert.match(w10.problems.join("; "), /rolledBack is not true \(left: \{"SequenceEnd":3\}\)/);
  assert.deepEqual(w10.details.changes.leftTypes, { SequenceEnd: 3 });
  assert.equal(report.ok, false);
  // The guards still run after it.
  assert.equal(report.steps.find((step) => step.id === "G1").status, "pass");
});

test("a drawing that is not the run's own fixture gets no write", async () => {
  const civil = simulatedCivil({ drawing: "X:\\Projects\\plan.dwg" });
  const report = await run(civil);
  assert.equal(report.ok, false);
  assert.match(report.stopped, /not this run's mcp_smoke/);
  assert.equal(civil.calls.filter((item) => item.name === "civil3d_execute").length, 0);
  assert.ok(report.steps.slice(3).every((step) => step.status === "skip"));
});

test("an attached run accepts only a drawing named mcp_smoke*.dwg", async () => {
  const civil = simulatedCivil({ drawing: "C:\\Temp\\other.dwg" });
  const report = await run(civil, { expectedPath: undefined });
  assert.equal(civil.calls.filter((item) => item.name === "civil3d_execute").length, 0);
  assert.equal(report.steps.find((step) => step.id === "S2").status, "fail");
});

test("a missing project style stops the fixture before the first write", async () => {
  const civil = simulatedCivil({ missingStyle: true });
  const report = await run(civil);
  const step = report.steps.find(step => step.id === "S2");
  assert.equal(step.status, "fail");
  assert.equal(step.details.styleCheck.confirmed, 5);
  assert.equal(civil.calls.filter(item => item.name === "civil3d_execute").length, 0);
});

test("a call without reply stops the run and nothing is sent after it", async () => {
  const civil = simulatedCivil({ throwOn: (_name, args) => args.skill === "create_alignment_from_polyline" });
  const report = await run(civil);
  assert.equal(report.ok, false);
  assert.match(report.stopped, /outcome is unknown/);
  const index = civil.calls.findIndex((item) => item.args.skill === "create_alignment_from_polyline");
  assert.equal(index, civil.calls.length - 1, "no call after the one without reply");
  const f3 = report.steps.find((step) => step.id === "F3");
  assert.equal(f3.status, "fail");
  assert.equal(f3.details.writes[0].committed, null);
  assert.equal(f3.details.writes[0].saved, null);
  assert.equal(f3.details.writes[0].outcome, "unknown");
  assert.ok(report.steps.filter((step) => step.id > "F3" && step.id.startsWith("F")).every((step) => step.status === "skip"));
});

test("a fixture save that leaves only the view bit of DBMOD is a warning, not a stop", async () => {
  const civil = simulatedCivil({ profileViewDbmod: 16 });
  const report = await run(civil);
  const f4 = report.steps.find((step) => step.id === "F4");
  assert.equal(f4.status, "warn", JSON.stringify(f4));
  assert.match(f4.warnings.join("; "), /dbmodAfter is 16 \(window or view changed only/);
  assert.equal(report.counts.fail, 0);
  assert.equal(report.ok, true);
  // The settle step before the write cases still makes the drawing clean.
  assert.equal(report.steps.find((step) => step.id === "W0").status, "pass");
  assert.match(renderMarkdown(report), /\| F4 \| .* \| warning \| .*window or view changed only/);
});

test("a fixture save that leaves content unsaved still stops the run", async () => {
  const civil = simulatedCivil({ profileViewDbmod: 17 });
  const report = await run(civil);
  assert.equal(report.steps.find((step) => step.id === "F4").status, "fail");
  assert.equal(report.ok, false);
  assert.match(report.stopped, /F4 failed/);
});

test("a corridor without the stock subassembly is a warning, not a failure", async () => {
  const civil = simulatedCivil({ corridorWarning: "Exception: not found" });
  const report = await run(civil);
  assert.equal(report.steps.find((step) => step.id === "F7").status, "warn");
  assert.equal(report.roadChecks.complete, false);
  assert.ok(report.roadChecks.missing.includes("R16"));
  assert.ok(report.roadChecks.missing.includes("D4"));
  assert.deepEqual(report.roadChecks.warnings, ["F7"]);
  assert.match(renderMarkdown(report), /incomplete.*missing .*R16.*warnings F7/);
  assert.equal(report.counts.fail, 0);
  assert.equal(report.ok, true);
});

test("the road feature check includes compact tables and prepared queries", async () => {
  const report = await run(simulatedCivil({ features: NEW_FEATURES.filter(f => !["compactTables", "queryParameters"].includes(f)) }));
  assert.deepEqual(report.steps.find(s => s.id === "S1b").details.missingFeatures, ["compactTables", "queryParameters"]);
  assert.deepEqual(report.roadChecks.warnings, ["S1b"]);
  assert.equal(report.roadChecks.passed, report.roadChecks.total - 1);
  assert.equal(report.roadChecks.complete, false);
});

test("a plugin without the drawing abilities skips those cases with a warning", async () => {
  const civil = simulatedCivil({ features: ["activeDrawing", "writeSafety"] });
  const report = await run(civil);
  assert.equal(report.ok, true);
  assert.equal(report.steps.find((step) => step.id === "S3").status, "warn");
  assert.ok(!report.steps.some((step) => ["D1", "X1", "X2", "X3", "X4"].includes(step.id)));
  assert.ok(!civil.calls.some((item) => item.args.drawingFile !== undefined || item.args.skill === "switch_drawing"));
});

test("a plugin from another build is a warning, not a stop", async () => {
  const civil = simulatedCivil({ pluginCommit: "def" });
  const report = await run(civil);
  assert.equal(report.steps.find((step) => step.id === "S1b").status, "warn");
  assert.equal(report.counts.fail, 0);
  assert.equal(report.ok, true);
});

test("automatic stock DWT selection is independent of directory order", () => {
  const hu = { folder: "hun", file: "sablon.dwt" };
  const en = { folder: "enu", file: "template.dwt" };
  assert.equal(selectStockTemplate([]), null);
  assert.equal(selectStockTemplate([hu]), hu.file);
  assert.equal(selectStockTemplate([en, hu], "HUN"), hu.file);
  assert.equal(selectStockTemplate([hu, en], "ENU"), en.file);
  assert.throws(() => selectStockTemplate([hu, en]), /--template/);
  assert.throws(() => selectStockTemplate([hu, en], "unknown"), /--template/);
});

test("script parameters are filled in exactly", () => {
  const body = 'var name = "X"; // smoke-param\nvar width = 0.0; // smoke-param\nvar on = false; // smoke-param\nreturn 1;';
  const filled = fillScript(body, { name: "MCP_Tengely", width: 3, on: true });
  assert.match(filled, /var name = "MCP_Tengely"; \/\/ smoke-param/);
  assert.match(filled, /var width = 3\.0;/);
  assert.match(filled, /var on = true;/);
  assert.throws(() => fillScript(body, { name: "a", width: 1 }), /'on' has no value/);
  assert.throws(() => fillScript(body, { name: "a", width: 1, on: true, extra: 1 }), /extra/);
  assert.throws(() => csharpLiteral('a"; System.IO.File.Delete("x'), /not a plain name/);
  assert.throws(() => csharpLiteral(Number.NaN), /finite/);
  for (const [name, source] of Object.entries(SCRIPTS)) {
    assert.match(source, /^\/\/ Live smoke test/, `${name}.cs starts with its purpose`);
  }
});

test("generated geometry stays inside the surface and the profile fits", () => {
  const points = surfacePoints();
  assert.equal(points.length, 189);
  assert.equal(groundElevation(1200, 2030), 103.6);
  assert.deepEqual(designPvis(0, 300), [[0, 100.8, 0], [150, 104.2, 60], [300, 106.1, 0]]);
});

test("Civil 3D start helpers", () => {
  const script = startupScript("C:\\Temp\\s\\mcp_smoke.dwg");
  assert.equal(script, 'FILEDIA\r\n0\r\n_.SAVEAS\r\n\r\n"C:\\Temp\\s\\mcp_smoke.dwg"\r\nFILEDIA\r\n1\r\n_.QUIT\r\n');
  assert.throws(() => startupScript('C:\\a"b.dwg'), /quotes/);
  const args = acadArguments({
    acadPath: "C:\\Program Files\\Autodesk\\AutoCAD 2025\\acad.exe",
    template: "C:\\t.dwt",
    profile: "C3D_Hungary",
    scriptPath: "C:\\Temp\\s\\start.scr",
  });
  assert.deepEqual(args, [
    "/t", "C:\\t.dwt", "/b", "C:\\Temp\\s\\start.scr",
    "/ld", "C:\\Program Files\\Autodesk\\AutoCAD 2025\\AecBase.dbx",
    "/p", "C3D_Hungary", "/product", "C3D",
  ]);
  assert.deepEqual(
    acadArguments({ acadPath: "C:\\A\\acad.exe", drawing: "C:\\Temp\\s\\mcp_smoke.dwg", template: "C:\\t.dwt", scriptPath: "x" }),
    ["C:\\Temp\\s\\mcp_smoke.dwg", "/ld", "C:\\A\\AecBase.dbx", "/product", "C3D"]
  );
  const status = { instances: [
    { processId: 1, startedAtUtc: "2026-11-24T08:00:00Z" },
    { processId: 2, startedAtUtc: "2026-11-24T15:00:05Z" },
  ] };
  assert.equal(pickStartedInstance(status, 2, Date.parse("2026-11-24T15:00:00Z")).processId, 2);
  assert.equal(pickStartedInstance(status, 99, Date.parse("2026-11-24T15:00:00Z")).processId, 2);
  assert.equal(pickStartedInstance(status, 99, Date.parse("2026-11-24T16:00:00Z")), null);
  assert.equal(isFixturePath("C:\\x\\MCP_SMOKE.dwg"), true);
  assert.equal(isFixturePath("C:\\x\\terv.dwg"), false);
  assert.equal(isFixturePath("c:/temp/c3dmcp-smoke/20261124/mcp_smoke.dwg", FIXTURE), true);
});

test("reading a tool reply finds the result, the receipt and the error", () => {
  const read = readToolResult(failure("CIVIL3D.TIMEOUT", "unknown", { committed: false }));
  assert.equal(read.isError, true);
  assert.equal(read.error.outcome, "unknown");
  assert.equal(read.receipt.committed, false);
  const good = readToolResult(ok({ a: 1 }, { saved: true }));
  assert.deepEqual(good.data, { a: 1 });
  assert.equal(good.receipt.saved, true);
});
