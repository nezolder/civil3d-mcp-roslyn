#!/usr/bin/env node
// Live check of replace_alignment_with_fixed_primitives run by name, through this
// checkout's built server, in a throwaway drawing that the live smoke test made.
//
//   npm run build
//   node scripts/live-checks/fixed-primitive-replacement.mjs --port <port> --drawing <mcp_smoke*.dwg> [--out <folder>]
//
// It adds one siteless test alignment (a single line) with two design speeds, audits it,
// maps the audit to the recipe's rows, checks a refusal and a preview, replaces it with the
// eight-primitive reverse-clothoid chain of tests/skills/fixtures/fixed-primitive-params.json
// (backup, save) and reads the saved file back without opening it. A call with an unknown
// outcome stops the run; nothing is sent again.
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/client";
import { StdioClientTransport } from "@modelcontextprotocol/client/stdio";
import { isFixturePath, readToolResult, samePath } from "../live-smoke/lib.mjs";

const repositoryRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "..");
// A new name each run, so a second run in the same drawing adds its own test alignment.
const ALIGNMENT_NAME = `MCP_FixedPrimitive_Test_${new Date().toISOString().replace(/[-:T]/g, "").slice(0, 14)}`;
const TOLERANCE = 0.001;

function parseArguments(argv) {
  const options = {};
  for (let index = 0; index < argv.length; index += 2) {
    const key = argv[index];
    const value = argv[index + 1];
    if (key === "--port") options.port = Number(value);
    else if (key === "--drawing") options.drawing = value;
    else if (key === "--out") options.out = value;
    else throw new Error(`Unknown option ${key}`);
  }
  if (!Number.isInteger(options.port)) throw new Error("--port is required.");
  if (!options.drawing || !isFixturePath(options.drawing)) throw new Error("--drawing must be a mcp_smoke*.dwg file.");
  options.out ??= path.join(os.tmpdir(), "c3dmcp-fixed-primitive", new Date().toISOString().replace(/[-:]/g, "").slice(0, 15));
  return options;
}

class StopRun extends Error {}

const options = parseArguments(process.argv.slice(2));
fs.mkdirSync(options.out, { recursive: true });
const fixture = JSON.parse(fs.readFileSync(path.join(repositoryRoot, "tests", "skills", "fixtures", "fixed-primitive-params.json"), "utf8"));
const chain = fixture.reverseChain;
const cases = [];
const record = (id, pass, detail) => {
  cases.push({ id, result: pass ? "pass" : "fail", detail });
  console.log(`${pass ? "PASS" : "FAIL"} ${id}: ${typeof detail === "string" ? detail : JSON.stringify(detail)}`);
  if (!pass) throw new StopRun(`${id} failed`);
};

const transport = new StdioClientTransport({
  command: process.execPath,
  args: [path.join(repositoryRoot, "build", "index.js")],
  cwd: repositoryRoot,
  env: { ...process.env, LOG_LEVEL: "error", CIVIL3D_PORT: String(options.port) },
});
const client = new Client({ name: "civil3d-mcp-fixed-primitive-check", version: "1.0.0" });

// Any error stops the run: the check expects none, and an unknown outcome must
// be looked into before anything is sent again.
async function call(name, args) {
  let raw;
  try {
    raw = await client.callTool({ name, arguments: args }, { timeout: 600000, maxTotalTimeout: 600000 });
  } catch (error) {
    throw new StopRun(`${name}: no reply (${error?.message ?? error}); the outcome is unknown, nothing more is sent.`);
  }
  const result = readToolResult(raw);
  if (result.isError) {
    throw new StopRun(`${name}: ${result.error?.code ?? "error"} (${result.error?.outcome ?? "?"}): ${result.error?.message ?? result.text}`);
  }
  return result;
}

let expectedDrawing;
const query = (args) => call("civil3d_query", { expectedDrawing, ...args });
const execute = (args) => call("civil3d_execute", { expectedDrawing, changeItems: 20, ...args });
const near = (a, b) => Math.abs(a - b) <= TOLERANCE;

async function readDbmod() {
  const read = await query({ code: 'return System.Convert.ToInt32(Application.GetSystemVariable("DBMOD"));' });
  return read.data;
}

async function settle(id) {
  for (let attempt = 1; attempt <= 3; attempt++) {
    if ((await readDbmod()) === 0) return;
    await execute({ code: "return new { settle = true };", saveDrawing: true, description: "Fixed-primitive live check: save" });
    await new Promise((resolve) => setTimeout(resolve, 1500));
  }
  const dbmod = await readDbmod();
  record(id, dbmod === 0, { dbmod });
}

try {
  await client.connect(transport);

  // C1: the instance on this port has the throwaway drawing active.
  const status = (await call("civil3d_skills", { action: "status", view: "full" })).data;
  const instance = status.instances?.find((item) => item.port === options.port);
  record("C1 target", Boolean(instance && samePath(instance.activeDrawing?.databaseFilename ?? "", options.drawing)),
    { server: status.server?.commit, plugin: instance?.pluginBuild?.commit, active: instance?.activeDrawing?.databaseFilename });

  const identity = (await call("civil3d_query", {
    code: "return new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid };",
  })).data;
  record("C2 identity", samePath(identity.databaseFilename, options.drawing), identity);
  expectedDrawing = identity;

  // C3: styles from the drawing; no earlier test alignment.
  const styles = (await query({
    code: `var style = CivilDoc.Styles.AlignmentStyles.Cast<ObjectId>().Select(id => ((DBObject)Transaction.GetObject(id, OpenMode.ForRead)) as Autodesk.Civil.DatabaseServices.Styles.StyleBase).First().Name;
var labelSet = CivilDoc.Styles.LabelSetStyles.AlignmentLabelSetStyles.Cast<ObjectId>().Select(id => ((DBObject)Transaction.GetObject(id, OpenMode.ForRead)) as Autodesk.Civil.DatabaseServices.Styles.StyleBase).First().Name;
var exists = CivilDoc.GetAlignmentIds().Cast<ObjectId>().Any(id => ((Alignment)Transaction.GetObject(id, OpenMode.ForRead)).Name == "${ALIGNMENT_NAME}");
return new { style, labelSet, exists };`,
  })).data;
  record("C3 styles", Boolean(styles?.style && styles?.labelSet && styles.exists === false), styles);

  await settle("C4 clean before");

  // C5: the test alignment, one line from the chain's start to its end.
  const created = await execute({
    skill: "create_alignment_from_pis",
    params: {
      alignmentName: ALIGNMENT_NAME, alignmentStyleName: styles.style, alignmentLabelSetName: styles.labelSet,
      pis: [[chain.expectedStartX, chain.expectedStartY, 0, 0, 0], [chain.expectedEndX, chain.expectedEndY, 0, 0, 0]],
    },
    saveDrawing: true, description: "Fixed-primitive live check: test alignment",
  });
  record("C5 test alignment", created.data?.success === true && created.receipt?.saved === true, created.data);
  const handle = created.data.handle;

  // C6: two design speeds with comments, as the fixture's audit expects.
  const speeds = await execute({
    code: `var alignment = (Alignment)Transaction.GetObject(Database.GetObjectId(false, new Handle(System.Convert.ToInt64("${handle}", 16)), 0), OpenMode.ForWrite);
var first = alignment.DesignSpeeds.Add(0.0, 80.0); first.Comment = "first";
var second = alignment.DesignSpeeds.Add(200.0, 60.0); second.Comment = "approach";
return new { count = alignment.DesignSpeeds.Count, alignment.UseDesignSpeed };`,
    saveDrawing: true, description: "Fixed-primitive live check: design speeds",
  });
  record("C6 design speeds", speeds.data?.count === 2 && speeds.receipt?.saved === true, speeds.data);
  await settle("C7 clean after setup");

  // C8: fresh audit, mapped to the recipe's rows.
  const audit = (await query({ skill: "alignment_geometry_audit", params: { alignmentHandle: handle } })).data;
  const items = audit?.geometry?.items ?? [];
  const kinds = { Line: "line", Arc: "curve", Spiral: "spiral" };
  const tangent = (radius, isTangent) => (isTangent ? 0 : radius ?? NaN);
  const expectedExistingPrimitives = items.map((item) => ({
    kind: kinds[item.subentityType] ?? item.subentityType,
    startX: item.startXY.x, startY: item.startXY.y, endX: item.endXY.x, endY: item.endXY.y,
    length: item.length, radius: item.radius ?? 0, clockwise: item.clockwise ?? false,
    lineDirection: item.subentityType === "Line" ? item.direction : 0,
    startDirection: item.startDirection ?? 0, endDirection: item.endDirection ?? 0,
    spiralDirection: item.subentityType === "Spiral" ? item.direction : "", curveType: item.curveType ?? "",
    radiusIn: item.subentityType === "Spiral" ? tangent(item.startRadius, item.startIsTangent) : 0,
    radiusOut: item.subentityType === "Spiral" ? tangent(item.endRadius, item.endIsTangent) : 0,
  }));
  const auditOk = audit?.success === true && items.length === 1 && expectedExistingPrimitives[0].kind === "line"
    && audit.geometry.ordering.connectedChainOrder === true && audit.alignment.isSiteless === true
    && near(items[0].startXY.x, chain.expectedStartX) && near(items[0].endXY.y, chain.expectedEndY)
    && audit.criteria.designSpeeds.length === 2;
  record("C8 audit", auditOk, { items: expectedExistingPrimitives, criteria: audit?.criteria, alignment: audit?.alignment });

  const params = {
    alignmentHandle: handle,
    expectedName: audit.alignment.name, expectedLayer: audit.alignment.layer, expectedStyle: audit.alignment.style,
    expectedUseDesignSpeed: audit.criteria.useDesignSpeed,
    expectedStartX: items[0].startXY.x, expectedStartY: items[0].startXY.y,
    expectedEndX: items.at(-1).endXY.x, expectedEndY: items.at(-1).endXY.y,
    // Known here because this check made the alignment: siteless, no equations, no superelevation.
    auditVerifiedPlainIndependentCentreline: true, auditVerifiedNoStationEquations: true, auditVerifiedNoSuperelevation: true,
    expectedSpeedRecords: audit.criteria.designSpeeds.map(({ station, value, comment }) => ({ station, value, comment })),
    expectedExistingPrimitives,
    plannedPrimitives: chain.plannedPrimitives,
  };
  fs.writeFileSync(path.join(options.out, "params.json"), JSON.stringify(params, null, 2));

  // C9: a stale audit (wrong name) is refused before any change.
  const refused = await execute({ skill: "replace_alignment_with_fixed_primitives",
    params: { ...params, expectedName: `${params.expectedName}_stale` }, preview: true,
    description: "Fixed-primitive live check: stale audit refused" });
  record("C9 stale audit refused", refused.data?.success === false && /no longer matches/.test(refused.data?.error ?? ""),
    { result: refused.data, changes: refused.receipt?.changes });

  // C10: preview keeps nothing.
  const preview = await execute({ skill: "replace_alignment_with_fixed_primitives", params, preview: true,
    description: "Fixed-primitive live check: preview" });
  const afterPreview = await readDbmod();
  record("C10 preview", preview.data?.success === true && preview.receipt?.changes?.rolledBack === true && afterPreview === 0,
    { result: preview.data, rolledBack: preview.receipt?.changes?.rolledBack, dbmod: afterPreview });

  // C11: the replacement, by name, with backup and save.
  const written = await execute({ skill: "replace_alignment_with_fixed_primitives", params,
    requireClean: true, backup: true, saveDrawing: true, description: "Fixed-primitive live check: replacement" });
  record("C11 replacement", written.data?.success === true && written.receipt?.committed === true && written.receipt?.saved === true,
    { result: written.data, receipt: written.receipt });

  // C12: the saved file, read without opening it.
  const readback = (await query({
    drawingFile: options.drawing,
    code: `var alignment = (Alignment)Transaction.GetObject(Database.GetObjectId(false, new Handle(System.Convert.ToInt64("${handle}", 16)), 0), OpenMode.ForRead);
var items = new List<object>();
for (var order = 0; order < alignment.Entities.Count; order++)
{
    var entity = alignment.Entities.GetEntityByOrder(order);
    for (var child = 0; child < entity.SubEntityCount; child++)
    {
        var sub = entity[child];
        items.Add(new { type = sub.SubEntityType.ToString(), sx = sub.StartPoint.X, sy = sub.StartPoint.Y, ex = sub.EndPoint.X, ey = sub.EndPoint.Y, length = sub.Length,
            curveType = sub is AlignmentSubEntitySpiral spiral ? spiral.CurveType.ToString() : "" });
    }
}
var speeds = alignment.DesignSpeeds.Cast<DesignSpeed>().Select(speed => new { station = speed.Station, value = speed.Value, comment = speed.Comment }).ToArray();
return new { alignment.Name, alignment.Layer, alignment.StyleName, alignment.StartingStation, alignment.EndingStation, alignment.UseDesignSpeed, items, speeds };`,
  }));
  const saved = readback.data;
  const planned = chain.plannedPrimitives;
  const typeOf = { line: "Line", curve: "Arc", spiral: "Spiral" };
  const geometryOk = saved?.items?.length === planned.length && saved.items.every((item, index) =>
    item.type === typeOf[planned[index].kind]
    && near(item.sx, planned[index].startX) && near(item.sy, planned[index].startY)
    && near(item.ex, planned[index].endX) && near(item.ey, planned[index].endY)
    && near(item.length, planned[index].length)
    && (planned[index].kind !== "spiral" || item.curveType === planned[index].curveType));
  const speedsOk = saved?.speeds?.length === 2
    && params.expectedSpeedRecords.every((speed) => saved.speeds.some((item) =>
      near(item.station, speed.station) && near(item.value, speed.value) && item.comment === speed.comment));
  record("C12 saved file readback", geometryOk && speedsOk && saved.name === params.expectedName
    && saved.layer === params.expectedLayer && saved.styleName === params.expectedStyle && near(saved.startingStation, 0),
    { saved, drawingFile: readback.drawingFile });

  const finalDbmod = await readDbmod();
  cases.push({ id: "C13 DBMOD after save", result: finalDbmod === 0 ? "pass" : "warn", detail: { dbmod: finalDbmod } });
  console.log(`${finalDbmod === 0 ? "PASS" : "WARN"} C13 DBMOD after save: ${finalDbmod}`);
} catch (error) {
  cases.push({ id: "stop", result: "fail", detail: String(error?.message ?? error) });
  console.log(`STOP ${error?.message ?? error}`);
  process.exitCode = 1;
} finally {
  await client.close().catch(() => {});
  fs.writeFileSync(path.join(options.out, "fixed-primitive-report.json"), JSON.stringify({ drawing: options.drawing, port: options.port, cases }, null, 2));
  console.log(`Report: ${path.join(options.out, "fixed-primitive-report.json")}`);
  if (cases.some((item) => item.result === "fail")) process.exitCode = 1;
}
