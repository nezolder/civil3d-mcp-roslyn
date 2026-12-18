#!/usr/bin/env node
// Live check of the stakeout_points recipe and of the preview check for objects moved to
// another block, through this checkout's built server, in a throwaway drawing that the live
// smoke test made (it needs the smoke test's alignment, design profile and corridor).
//
//   npm run build
//   node scripts/live-checks/stakeout-and-preview-move.mjs --port <port> --drawing <mcp_smoke*.dwg> [--out <folder>]
//
// Steps: S1-S2 target; S3 a test alignment with one circular curve (saved); S4 stakeout on the
// smoke centerline with the design profile, checked against Alignment.PointLocation and
// Profile.ElevationAt; S5 stakeout on the curve alignment, checked by geometry alone (tangent
// coordinates, chord lengths on the arc); S6 stakeout of the corridor's ETW feature line on both
// sides, checked against corridor_points_by_code at built stations; S7 CSV view; S8 a test line
// (saved); S9 a preview that moves that line to paper space with AssumeOwnershipOf; S10 where the
// line is afterwards, which must agree with the preview's rolledBack and leftTypes. The last two
// may leave the line in paper space and the drawing modified: the drawing is a throwaway.
// A call with an unknown outcome stops the run; nothing is sent again.
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/client";
import { StdioClientTransport } from "@modelcontextprotocol/client/stdio";
import { NAMES, isFixturePath, readToolResult, samePath } from "../live-smoke/lib.mjs";

const repositoryRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "..");
const STAMP = new Date().toISOString().replace(/[-:T]/g, "").slice(0, 14);
const CURVE_ALIGNMENT = `MCP_Stakeout_Curve_${STAMP}`;
const CURVE = Object.freeze({ x0: 1000, y0: 1650, xPi: 1100, radius: 50, x2: 1150, y2: 1730 });
const MM = 0.001;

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
  options.out ??= path.join(os.tmpdir(), "c3dmcp-stakeout", STAMP);
  return options;
}

class StopRun extends Error {}

const options = parseArguments(process.argv.slice(2));
fs.mkdirSync(options.out, { recursive: true });
const cases = [];
const record = (id, pass, detail, { stop = true } = {}) => {
  cases.push({ id, result: pass ? "pass" : "fail", detail });
  console.log(`${pass ? "PASS" : "FAIL"} ${id}: ${typeof detail === "string" ? detail : JSON.stringify(detail).slice(0, 1500)}`);
  if (!pass && stop) throw new StopRun(`${id} failed`);
};
const note = (id, detail) => {
  cases.push({ id, result: "info", detail });
  console.log(`INFO ${id}: ${JSON.stringify(detail).slice(0, 1500)}`);
};

const transport = new StdioClientTransport({
  command: process.execPath,
  args: [path.join(repositoryRoot, "build", "index.js")],
  cwd: repositoryRoot,
  env: { ...process.env, LOG_LEVEL: "error", CIVIL3D_PORT: String(options.port) },
});
const client = new Client({ name: "civil3d-mcp-stakeout-check", version: "1.0.0" });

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
const near = (a, b, tolerance = MM) => Math.abs(a - b) <= tolerance;
const csharpString = (value) => JSON.stringify(value);

async function readDbmod() {
  return (await query({ code: 'return System.Convert.ToInt32(Application.GetSystemVariable("DBMOD"));' })).data;
}

async function settle(id) {
  for (let attempt = 1; attempt <= 3; attempt++) {
    if ((await readDbmod()) === 0) return;
    await execute({ code: "return new { settle = true };", saveDrawing: true, description: "Stakeout live check: save" });
    await new Promise((resolve) => setTimeout(resolve, 1500));
  }
  const dbmod = await readDbmod();
  record(id, dbmod === 0, { dbmod });
}

try {
  await client.connect(transport);

  const status = (await call("civil3d_skills", { action: "status", view: "full" })).data;
  const instance = status.instances?.find((item) => item.port === options.port);
  record("S1 target", Boolean(instance && samePath(instance.activeDrawing?.databaseFilename ?? "", options.drawing)),
    { server: status.server?.commit, plugin: instance?.pluginBuild?.commit, active: instance?.activeDrawing?.databaseFilename });
  const identity = (await call("civil3d_query", {
    code: "return new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid };",
  })).data;
  record("S2 identity", samePath(identity.databaseFilename, options.drawing), identity);
  expectedDrawing = identity;
  await settle("S2b clean before");

  // S3: a test alignment with one circular curve, away from the corridor.
  const styles = (await query({
    code: `var style = CivilDoc.Styles.AlignmentStyles.Cast<ObjectId>().Select(id => ((DBObject)Transaction.GetObject(id, OpenMode.ForRead)) as Autodesk.Civil.DatabaseServices.Styles.StyleBase).First().Name;
var labelSet = CivilDoc.Styles.LabelSetStyles.AlignmentLabelSetStyles.Cast<ObjectId>().Select(id => ((DBObject)Transaction.GetObject(id, OpenMode.ForRead)) as Autodesk.Civil.DatabaseServices.Styles.StyleBase).First().Name;
return new { style, labelSet };`,
  })).data;
  const curve = await execute({
    skill: "create_alignment_from_pis",
    params: {
      alignmentName: CURVE_ALIGNMENT, alignmentStyleName: styles.style, alignmentLabelSetName: styles.labelSet,
      pis: [[CURVE.x0, CURVE.y0, 0, 0, 0], [CURVE.xPi, CURVE.y0, CURVE.radius, 0, 0], [CURVE.x2, CURVE.y2, 0, 0, 0]],
    },
    saveDrawing: true, description: "Stakeout live check: curve alignment",
  });
  record("S3 curve alignment", curve.data?.success === true && curve.receipt?.saved === true, curve.data);
  await settle("S3b clean after setup");

  // S4: the smoke centerline with its design profile.
  const centre = (await query({ skill: "stakeout_points", params: {
    alignmentName: NAMES.alignment, profileName: NAMES.designProfile, tangentInterval: 20, verticalCurveInterval: 5,
  } })).data;
  const centreRows = Array.isArray(centre?.rows) ? centre.rows.filter((row) => row.onAlignment !== false) : [];
  const names = centreRows.flatMap((row) => (row.name ? row.name.split("; ") : []));
  const reference = (await query({ code: `var alignment = CivilDoc.GetAlignmentIds().Cast<ObjectId>().Select(id => (Alignment)Transaction.GetObject(id, OpenMode.ForRead)).Single(a => a.Name == ${csharpString(NAMES.alignment)});
var profile = alignment.GetProfileIds().Cast<ObjectId>().Select(id => (Profile)Transaction.GetObject(id, OpenMode.ForRead)).Single(p => p.Name == ${csharpString(NAMES.designProfile)});
var stations = new double[] { ${centreRows.map((row) => Number(row.station).toString()).join(", ")} };
return stations.Select(s => { double x = 0, y = 0; alignment.PointLocation(s, 0, ref x, ref y);
  var inside = s >= profile.StartingStation && s <= profile.EndingStation;
  var nearEnd = !inside && System.Math.Min(System.Math.Abs(s - profile.StartingStation), System.Math.Abs(s - profile.EndingStation)) <= 0.001;
  double? z = inside ? profile.ElevationAt(s)
    : nearEnd ? profile.ElevationAt(System.Math.Abs(s - profile.StartingStation) < System.Math.Abs(s - profile.EndingStation) ? profile.StartingStation : profile.EndingStation)
    : (double?)null;
  return new { s, x, y, z, inside, nearEnd }; }).ToList();` })).data;
  // Outside the profile by up to 1 mm the recipe gives the profile's end elevation; further out none.
  const centreMismatch = centreRows.filter((row, index) => {
    const expected = reference?.[index];
    if (!expected || !near(row.x, expected.x) || !near(row.y, expected.y)) return true;
    return expected.z === null ? row.z !== null : row.z === null || !near(row.z, expected.z);
  });
  const intervalOk = centreRows.filter((row) => !row.name).every((row) => {
    const onTwenty = near(row.station / 20, Math.round(row.station / 20), 1e-6);
    const onFive = near(row.station / 5, Math.round(row.station / 5), 1e-6);
    return onTwenty || onFive;
  });
  record("S4 centerline stakeout", centre?.success === true && centreRows.length > 5 && centreMismatch.length === 0 && intervalOk
    && ["BegOfAlign", "EndOfAlign", "PVI", "BVC", "EVC"].every((name) => names.includes(name)),
    { points: centre?.points, names: [...new Set(names)], mismatches: centreMismatch.slice(0, 5), superelevationStations: centre?.superelevationStations });

  // S5: the curve alignment, checked by geometry only.
  const arc = (await query({ skill: "stakeout_points", params: {
    alignmentName: CURVE_ALIGNMENT, tangentInterval: 20, curveInterval: 5,
  } })).data;
  const arcAll = Array.isArray(arc?.rows) ? arc.rows : [];
  const arcRows = arcAll.filter((row) => row.onAlignment !== false);
  const corner = arcAll.find((row) => row.onAlignment === false);
  const tanCurve = arcRows.find((row) => /TanCurve/.test(row.name ?? ""));
  const curveTan = arcRows.find((row) => /CurveTan/.test(row.name ?? ""));
  const firstTangent = tanCurve ? arcRows.filter((row) => row.station < tanCurve.station - 1e-6) : [];
  const onArc = tanCurve && curveTan ? arcRows.filter((row) => row.station > tanCurve.station + 1e-6 && row.station < curveTan.station - 1e-6) : [];
  const tangentOk = firstTangent.every((row) => near(row.x, CURVE.x0 + row.station) && near(row.y, CURVE.y0));
  const chordOk = onArc.slice(1).every((row, index) => {
    const previous = onArc[index];
    const step = row.station - previous.station;
    const chord = 2 * CURVE.radius * Math.sin(step / (2 * CURVE.radius));
    return near(Math.hypot(row.x - previous.x, row.y - previous.y), chord);
  });
  const arcIntervalOk = onArc.filter((row) => !row.name).every((row) => near(row.station / 5, Math.round(row.station / 5), 1e-6));
  const midCurve = onArc.find((row) => /MidCurve/.test(row.name ?? ""));
  const midOk = Boolean(midCurve) && tanCurve && curveTan && near(midCurve.station, (tanCurve.station + curveTan.station) / 2);
  const unnamedTypes = arcAll.filter((row) => /^\d+$|GeometryPoint\d/.test(row.name ?? ""));
  const cornerOk = Boolean(corner) && near(corner.x, CURVE.xPi) && near(corner.y, CURVE.y0) && corner.z === null;
  record("S5 curve stakeout", arc?.success === true && Boolean(tanCurve && curveTan) && onArc.length >= 3 && tangentOk && chordOk && arcIntervalOk && cornerOk && midOk && unnamedTypes.length === 0,
    { points: arc?.points, tanCurve: tanCurve?.station, curveTan: curveTan?.station, onArc: onArc.length, tangentOk, chordOk, arcIntervalOk, corner,
      midCurve: midCurve?.station, unnamedTypes: unnamedTypes.map((row) => row.name) });

  // S6: the corridor's ETW feature line on both sides.
  const corridorHandle = (await query({ code: `return CivilDoc.CorridorCollection.Cast<ObjectId>().Select(id => (Corridor)Transaction.GetObject(id, OpenMode.ForRead)).Single(c => c.Name == ${csharpString(NAMES.corridor)}).Handle.ToString();` })).data;
  const feature = (await query({ skill: "stakeout_points", params: {
    alignmentName: NAMES.alignment, corridorHandle, featureCode: "ETW", tangentInterval: 20,
  } })).data;
  const featureRows = Array.isArray(feature?.rows) ? feature.rows : [];
  const featureStations = [...new Set(featureRows.map((row) => row.station))];
  const built = (await query({ skill: "corridor_points_by_code", params: {
    corridorHandle, pointCodes: ["ETW"], stations: featureStations, stationSnapTolerance: 0.0001, maxStations: 2000, maxItems: 20000,
  } })).data;
  const builtRows = Array.isArray(built?.rows) ? built.rows : [];
  let compared = 0;
  const featureMismatch = [];
  for (const builtRow of builtRows) {
    for (const point of builtRow.points ?? []) {
      const match = featureRows.find((row) => near(row.station, builtRow.station, 1e-3) && Math.sign(row.offset) === Math.sign(point.offset));
      compared++;
      if (!match || !near(match.offset, point.offset) || !near(match.z, point.elevation)) featureMismatch.push({ station: builtRow.station, point, match });
    }
  }
  const leftOffsets = featureRows.filter((row) => row.offset < 0).length;
  const rightOffsets = featureRows.filter((row) => row.offset > 0).length;
  record("S6 feature line stakeout", feature?.success === true && feature?.featureLine?.pieces >= 2 && leftOffsets > 0 && rightOffsets > 0
    && compared > 0 && featureMismatch.length === 0,
    { points: feature?.points, pieces: feature?.featureLine?.pieces, leftOffsets, rightOffsets, compared, mismatches: featureMismatch.slice(0, 5),
      stationsWithoutFeatureLine: feature?.stationsWithoutFeatureLine, gapsSkipped: feature?.gapsSkipped, notes: feature?.notes, measuredAlong: feature?.measuredAlong });
  const left = (await query({ skill: "stakeout_points", params: {
    alignmentName: NAMES.alignment, corridorHandle, featureCode: "ETW", side: "left", tangentInterval: 20,
  } })).data;
  record("S6b left side only", left?.success === true && (left.rows ?? []).length === leftOffsets && (left.rows ?? []).every((row) => row.offset < 0),
    { points: left?.points, expected: leftOffsets });

  // S7: CSV view.
  const csv = (await query({ skill: "stakeout_points", params: { alignmentName: NAMES.alignment, view: "csv" } })).data;
  const lines = typeof csv?.rows === "string" ? csv.rows.split("\n") : [];
  record("S7 csv", lines[0] === "number,station,stationText,name,onAlignment,x,y,z" && lines.length === csv.points + 1 && !/\d,\d{3}\./.test(lines[1] ?? ""),
    { header: lines[0], first: lines[1], points: csv?.points });

  // S8: a plain line in model space, saved.
  const line = await execute({
    code: `var bt = (BlockTable)Transaction.GetObject(Database.BlockTableId, OpenMode.ForRead);
var ms = (BlockTableRecord)Transaction.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
var line = new Line(new Point3d(900, 1800, 0), new Point3d(960, 1800, 0));
ms.AppendEntity(line);
Transaction.AddNewlyCreatedDBObject(line, true);
return new { handle = line.Handle.ToString() };`,
    saveDrawing: true, description: "Stakeout live check: test line",
  });
  record("S8 test line", typeof line.data?.handle === "string" && line.receipt?.saved === true, line.data);
  await settle("S8b clean before the preview");
  const lineId = `Database.GetObjectId(false, new Handle(System.Convert.ToInt64(${csharpString(line.data.handle)}, 16)), 0)`;

  // S9: a preview that moves the line to paper space.
  const preview = await execute({
    code: `var id = ${lineId};
var bt = (BlockTable)Transaction.GetObject(Database.BlockTableId, OpenMode.ForRead);
var ps = (BlockTableRecord)Transaction.GetObject(bt[BlockTableRecord.PaperSpace], OpenMode.ForWrite);
ps.AssumeOwnershipOf(new ObjectIdCollection(new[] { id }));
var moved = (Entity)Transaction.GetObject(id, OpenMode.ForRead);
return new { inPaperSpaceDuringScript = moved.OwnerId == ps.ObjectId };`,
    preview: true, description: "Stakeout live check: preview move to paper space",
  });
  const changes = preview.receipt?.changes ?? {};
  note("S9 preview receipt", { result: preview.data, rolledBack: changes.rolledBack, leftAfterPreview: changes.leftAfterPreview,
    leftTypes: changes.leftTypes, modified: changes.modified, dbmodBefore: preview.receipt?.dbmodBefore, dbmodAfter: preview.receipt?.dbmodAfter });

  // S10: where the line is now, compared with what the receipt said.
  const after = (await query({ code: `var id = ${lineId};
var bt = (BlockTable)Transaction.GetObject(Database.BlockTableId, OpenMode.ForRead);
var line = (Entity)Transaction.GetObject(id, OpenMode.ForRead);
var ms = (BlockTableRecord)Transaction.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
var ps = (BlockTableRecord)Transaction.GetObject(bt[BlockTableRecord.PaperSpace], OpenMode.ForRead);
return new { inModelSpace = line.OwnerId == bt[BlockTableRecord.ModelSpace], inPaperSpace = line.OwnerId == bt[BlockTableRecord.PaperSpace],
  listedInModelSpace = ms.Cast<ObjectId>().Contains(id), listedInPaperSpace = ps.Cast<ObjectId>().Contains(id),
  dbmod = System.Convert.ToInt32(Application.GetSystemVariable("DBMOD")) };` })).data;
  const reportedMove = changes.rolledBack === false && Object.keys(changes.leftTypes ?? {}).some((key) => /\(moved\)$/.test(key));
  const stayedMoved = after?.inPaperSpace === true || after?.listedInPaperSpace === true;
  record("S10 receipt agrees with the drawing", stayedMoved ? reportedMove : changes.rolledBack === true,
    { after, stayedMoved, reportedMove, rolledBack: changes.rolledBack, leftTypes: changes.leftTypes });
} catch (error) {
  cases.push({ id: "stop", result: "fail", detail: String(error?.message ?? error) });
  console.log(`STOP ${error?.message ?? error}`);
  process.exitCode = 1;
} finally {
  await client.close().catch(() => {});
  const report = path.join(options.out, "stakeout-report.json");
  fs.writeFileSync(report, JSON.stringify({ drawing: options.drawing, port: options.port, cases }, null, 2));
  console.log(`Report: ${report}`);
  if (cases.some((item) => item.result === "fail")) process.exitCode = 1;
}
