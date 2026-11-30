// Live cases for the three recipes, the out-of-range hint and the two status fields.
// Throwaway test driver: place it in <worktree>\scripts\ and run
//   node scripts/pr42-live.mjs --port <port> --drawing <full path of mcp_smoke*.dwg> --work <test folder>
// It works only on the generated smoke drawing. Whatever the smoke run's fixture did not
// finish (design profile, sample lines, corridor) it adds itself, with the smoke run's own inputs.
// No call is ever sent twice: an unknown outcome stops the run.
// The last two steps leave a LINE command waiting in the test instance (to see it in status).

import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";
import { NAMES, designPvis, fillScript, readToolResult, samePath } from "./live-smoke/lib.mjs";

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const argv = process.argv.slice(2);
const option = (name) => {
  const index = argv.indexOf(name);
  return index >= 0 ? argv[index + 1] : undefined;
};
const port = Number(option("--port"));
const drawing = option("--drawing");
const work = option("--work");
if (!port || !drawing || !work) {
  console.error("Usage: node scripts/pr42-live.mjs --port <port> --drawing <mcp_smoke.dwg> --work <folder>");
  process.exit(2);
}
if (!/^mcp_smoke.*\.dwg$/i.test(path.win32.basename(drawing))) {
  console.error("The drawing must be a mcp_smoke*.dwg file.");
  process.exit(2);
}
// The test's own C# bodies (compile-checked against the Civil 3D 2025 assemblies).
const CS = {
  "inventory": "Func<System.Collections.IEnumerable, string> firstName = ids =>\n{\n    if (ids == null) return null;\n    foreach (var item in ids)\n    {\n        if (!(item is ObjectId id) || id.IsNull || id.IsErased) continue;\n        var style = Transaction.GetObject(id, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Styles.StyleBase;\n        if (style != null && !string.IsNullOrEmpty(style.Name)) return style.Name;\n    }\n    return null;\n};\nobject surface = null, alignment = null, designProfile = null, group = null, corridor = null;\nstring alignmentHandle = null;\nforeach (ObjectId id in CivilDoc.GetSurfaceIds())\n{\n    var s = Transaction.GetObject(id, OpenMode.ForRead) as Autodesk.Civil.DatabaseServices.Surface;\n    if (s != null && s.Name == \"MCP_Ground\") surface = new { handle = s.Handle.ToString() };\n}\nforeach (ObjectId id in CivilDoc.GetAlignmentIds())\n{\n    var a = Transaction.GetObject(id, OpenMode.ForRead) as Alignment;\n    if (a == null || a.Name != \"MCP_Centerline\") continue;\n    alignmentHandle = a.Handle.ToString();\n    alignment = new { handle = alignmentHandle, startStation = a.StartingStation, endStation = a.EndingStation };\n    foreach (ObjectId pid in a.GetProfileIds())\n    {\n        var p = Transaction.GetObject(pid, OpenMode.ForRead) as Profile;\n        if (p != null && p.Name == \"MCP_Design_profile\")\n            designProfile = new { handle = p.Handle.ToString(), startStation = p.StartingStation, endStation = p.EndingStation, pviCount = p.PVIs.Count };\n    }\n    foreach (ObjectId gid in a.GetSampleLineGroupIds())\n    {\n        var g = Transaction.GetObject(gid, OpenMode.ForRead) as SampleLineGroup;\n        if (g != null && g.Name == \"MCP_Sample_lines\")\n            group = new { handle = g.Handle.ToString(), sampleLineCount = g.GetSampleLineIds().Count };\n    }\n}\nforeach (ObjectId id in CivilDoc.CorridorCollection)\n{\n    var c = Transaction.GetObject(id, OpenMode.ForRead) as Corridor;\n    if (c != null && c.Name == \"MCP_Corridor\") corridor = new { handle = c.Handle.ToString(), outOfDate = c.IsOutOfDate };\n}\nvar styles = CivilDoc.Styles;\nreturn new\n{\n    databaseFilename = Database.Filename,\n    fingerprintGuid = Database.FingerprintGuid.ToString(),\n    dbmod = System.Convert.ToInt32(Application.GetSystemVariable(\"DBMOD\")),\n    cmdnames = Application.GetSystemVariable(\"CMDNAMES\") as string,\n    surface, alignment, designProfile, group, corridor,\n    styles = new\n    {\n        profileStyle = firstName(styles.ProfileStyles),\n        profileLabelSet = firstName(styles.LabelSetStyles.ProfileLabelSetStyles),\n        sectionStyle = firstName(styles.SectionStyles),\n        codeSetStyle = firstName(styles.CodeSetStyles)\n    }\n};\n",
  "sections": "var groupHandle = \"GROUP_HANDLE\"; // smoke-param\nvar corridorHandle = \"CORRIDOR_HANDLE\"; // smoke-param\nFunc<string, ObjectId> resolve = handle => Database.GetObjectId(false, new Handle(System.Convert.ToInt64(handle, 16)), 0);\nvar group = (SampleLineGroup)Transaction.GetObject(resolve(groupHandle), OpenMode.ForRead);\nvar corridorId = resolve(corridorHandle);\nvar sampleLines = 0;\nvar sections = 0;\nvar corridorSections = 0;\nstring corridorSectionError = null;\nforeach (ObjectId id in group.GetSampleLineIds())\n{\n    var line = (SampleLine)Transaction.GetObject(id, OpenMode.ForRead);\n    sampleLines++;\n    sections += line.GetSectionIds().Count;\n    try\n    {\n        var sectionId = line.GetSectionId(corridorId);\n        if (!sectionId.IsNull && !sectionId.IsErased) corridorSections++;\n    }\n    catch (System.Exception ex) { corridorSectionError = ex.GetType().Name; }\n}\nreturn new { sampleLines, sections, corridorSections, corridorSectionError };\n",
  "crosscheck": "var corridorHandle = \"CORRIDOR_HANDLE\"; // smoke-param\nvar station = 0.0; // smoke-param\nvar corridorId = Database.GetObjectId(false, new Handle(System.Convert.ToInt64(corridorHandle, 16)), 0);\nvar corridor = (Corridor)Transaction.GetObject(corridorId, OpenMode.ForRead);\nBaseline baseline = null;\nforeach (Baseline b in corridor.Baselines) { baseline = b; break; }\nvar applied = baseline.GetAppliedAssemblyAtStation(station);\nvar points = new List<object>();\nforeach (CalculatedPoint point in applied.Points)\n{\n    var codes = new List<string>();\n    for (var i = 0; i < point.CorridorCodes.Count; i++) codes.Add(point.CorridorCodes[i]);\n    if (codes.Count == 0) continue;\n    points.Add(new { codes, offset = Math.Round(point.StationOffsetElevationToBaseline.Y, 4), elevation = Math.Round(point.XYZ.Z, 4) });\n}\nreturn new { station, count = points.Count, points };\n",
  "range": "var alignmentHandle = \"ALIGNMENT_HANDLE\"; // smoke-param\nvar profileHandle = \"PROFILE_HANDLE\"; // smoke-param\nvar which = \"WHICH\"; // smoke-param\nFunc<string, ObjectId> resolve = handle => Database.GetObjectId(false, new Handle(System.Convert.ToInt64(handle, 16)), 0);\nvar alignment = (Alignment)Transaction.GetObject(resolve(alignmentHandle), OpenMode.ForRead);\nif (which == \"pointLocation\")\n{\n    double east = 0, north = 0;\n    alignment.PointLocation(alignment.EndingStation + 1000.0, 0.0, ref east, ref north);\n    return new { east, north };\n}\nif (which == \"stationOffset\")\n{\n    double e0 = 0, n0 = 0, e1 = 0, n1 = 0, station = 0, offset = 0;\n    alignment.PointLocation(alignment.StartingStation, 0.0, ref e0, ref n0);\n    alignment.PointLocation(alignment.StartingStation + 1.0, 0.0, ref e1, ref n1);\n    // 500 units before the start, on the line of the first unit of the alignment.\n    alignment.StationOffset(e0 - 500.0 * (e1 - e0), n0 - 500.0 * (n1 - n0), ref station, ref offset);\n    return new { station, offset };\n}\nvar profile = (Profile)Transaction.GetObject(resolve(profileHandle), OpenMode.ForRead);\nreturn new { elevation = profile.ElevationAt(profile.EndingStation + 1000.0) };\n",
  "raisepvi": "var profileHandle = \"PROFILE_HANDLE\"; // smoke-param\nvar corridorHandle = \"CORRIDOR_HANDLE\"; // smoke-param\nvar delta = 0.0; // smoke-param\nFunc<string, ObjectId> resolve = handle => Database.GetObjectId(false, new Handle(System.Convert.ToInt64(handle, 16)), 0);\nvar profile = (Profile)Transaction.GetObject(resolve(profileHandle), OpenMode.ForWrite);\nvar corridor = (Corridor)Transaction.GetObject(resolve(corridorHandle), OpenMode.ForRead);\nvar outOfDateBefore = corridor.IsOutOfDate;\nvar index = profile.PVIs.Count / 2;\nvar pvi = profile.PVIs[index];\nvar before = pvi.Elevation;\npvi.Elevation = before + delta;\nreturn new { success = true, pviIndex = index, pviStation = pvi.Station, elevationBefore = before, elevationAfter = pvi.Elevation, outOfDateBefore, outOfDateInSameTransaction = corridor.IsOutOfDate };\n"
};
const smokeScript = (name) => fs.readFileSync(path.join(root, "scripts", "live-smoke", "csharp", `${name}.cs`), "utf8");

const pause = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
const steps = [];
let stopped = null;
class Stop extends Error {}

const transport = new StdioClientTransport({
  command: process.execPath,
  args: [path.join(root, "build", "index.js")],
  cwd: root,
  env: { ...process.env, LOG_LEVEL: "error", CIVIL3D_PORT: String(port) },
});
const client = new Client({ name: "civil3d-mcp-pr42-live", version: "1.0.0" });
await client.connect(transport);

async function call(name, args, timeoutMs = 300_000) {
  let raw;
  try {
    raw = await client.callTool({ name, arguments: args }, undefined, { timeout: timeoutMs, maxTotalTimeout: timeoutMs });
  } catch (error) {
    throw new Stop(`${name}: no reply (${error?.message ?? error}); outcome unknown, nothing more is sent.`);
  }
  const result = readToolResult(raw);
  if (result.isError && result.error?.outcome === "unknown") {
    throw new Stop(`${name}: ${result.error.code ?? "error"} with unknown outcome; nothing more is sent.`);
  }
  return result;
}

async function step(id, title, body) {
  if (stopped) {
    steps.push({ id, title, status: "skip", problems: [], details: {} });
    console.log(`SKIP ${id} ${title}`);
    return null;
  }
  const problems = [];
  const details = {};
  let value = null;
  try {
    value = await body({ problems, details, check: (ok, message) => { if (!ok) problems.push(message); } });
  } catch (error) {
    problems.push(error?.message ?? String(error));
    if (error instanceof Stop) stopped = error.message;
  }
  const status = problems.length ? "fail" : "pass";
  steps.push({ id, title, status, problems, details });
  console.log(`${status.toUpperCase()} ${id} ${title}${problems.length ? `: ${problems.join("; ")}` : ""}`);
  return value;
}

let expectedDrawing = null;
const guarded = (args) => ({ expectedDrawing, ...args });
const query = (args) => call("civil3d_query", guarded(args));
const execute = (args) => call("civil3d_execute", guarded({ requireClean: false, saveDrawing: false, ...args }));
const failText = (result) => `${result.error?.code ?? ""} ${result.error?.message ?? result.text}`.trim();
/** The reply of a recipe or script; a failed call or success:false becomes a thrown problem. */
function dataOf(result, what) {
  if (result.isError) throw new Error(`${what} failed: ${failText(result)}`);
  if (result.data && typeof result.data === "object" && result.data.success === false) {
    throw new Error(`${what} reported: ${result.data.error ?? "success false"}`);
  }
  return result.data;
}
const inventory = async () => dataOf(await query({ code: CS.inventory }), "inventory");
/** activeDrawing of the test instance as status reports it (no command runs in Civil 3D). */
async function statusDrawing() {
  const status = readToolResult(await client.callTool({ name: "civil3d_skills", arguments: { action: "status" } }));
  const instances = status.data?.instances ?? [];
  const instance = instances.find((item) => item.port === port) ?? instances[0];
  return { instance, drawing: instance?.activeDrawing ?? null, count: instances.length };
}
const dbmodNow = async () => (await inventory()).dbmod;
const SAVE_ONLY = "return new { success = true };";
// One short line far from the model: a real, visible change.
const ADD_LINE = `var ms = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForWrite);
var line = new Line(new Point3d(900, 1700, 0), new Point3d(905, 1700, 0));
ms.AppendEntity(line);
Transaction.AddNewlyCreatedDBObject(line, true);
return new { success = true, lineHandle = line.Handle.ToString() };`;

let site = null; // the inventory: handles of the fixture objects

// --- Target and fixture ------------------------------------------------------
await step("T0", "Target instance and drawing", async ({ details, check }) => {
  const seen = await statusDrawing();
  details.instanceCount = seen.count;
  details.pluginBuild = seen.instance?.pluginBuild ?? null;
  details.buildMatchesServer = seen.instance?.buildMatchesServer ?? null;
  details.statusDrawing = seen.drawing;
  check(seen.instance?.buildMatchesServer === true, "the plugin is not the build of this server");
  const found = dataOf(await call("civil3d_query", { code: CS.inventory }), "identity");
  if (!samePath(found?.databaseFilename, drawing)) throw new Stop(`the active drawing is ${found?.databaseFilename}, not ${drawing}`);
  expectedDrawing = { databaseFilename: found.databaseFilename, fingerprintGuid: found.fingerprintGuid };
  details.inventory = found;
});
if (!expectedDrawing && !stopped) stopped = "no target";

await step("T1", "Fixture: add what the smoke run did not finish", async ({ details, check }) => {
  let now = await inventory();
  details.before = { designProfile: !!now.designProfile, group: !!now.group, corridor: !!now.corridor };
  if (!now.surface || !now.alignment) throw new Stop("the drawing has no MCP_Ground surface or MCP_Centerline alignment; run the smoke test first");
  details.added = [];
  if (!now.designProfile) {
    const result = await execute({
      saveDrawing: true,
      skill: "create_design_profile_from_pvis",
      params: {
        alignmentHandle: now.alignment.handle,
        profileName: NAMES.designProfile,
        profileStyleName: now.styles.profileStyle,
        profileLabelSetName: now.styles.profileLabelSet,
        pviData: designPvis(now.alignment.startStation, now.alignment.endStation),
      },
      description: "PR42 live: design profile",
    });
    dataOf(result, "design profile");
    details.added.push({ what: "designProfile", dbmodAfter: result.receipt?.dbmodAfter, extraSaves: result.receipt?.extraSaves ?? null });
    now = await inventory();
  }
  if (!now.group) {
    const result = await execute({
      saveDrawing: true,
      skill: "create_sample_lines",
      params: {
        alignmentHandle: now.alignment.handle,
        groupName: NAMES.sampleLineGroup,
        leftWidth: 30,
        rightWidth: 30,
        interval: 20,
        sampledSources: [[now.surface.handle, now.styles.sectionStyle ?? ""]],
      },
      description: "PR42 live: sample lines",
    });
    dataOf(result, "sample lines");
    details.added.push({ what: "sampleLines", dbmodAfter: result.receipt?.dbmodAfter, extraSaves: result.receipt?.extraSaves ?? null });
    now = await inventory();
  }
  if (!now.corridor) {
    const result = await execute({
      saveDrawing: true,
      code: fillScript(smokeScript("create_corridor"), {
        alignmentHandle: now.alignment.handle,
        profileHandle: now.designProfile.handle,
        assemblyName: NAMES.assembly,
        corridorName: NAMES.corridor,
        assemblyX: 900,
        assemblyY: 2150,
      }),
      description: "PR42 live: corridor",
    });
    const made = dataOf(result, "corridor");
    details.added.push({ what: "corridor", dbmodAfter: result.receipt?.dbmodAfter, extraSaves: result.receipt?.extraSaves ?? null, subassemblyWarning: made?.subassemblyWarning ?? null });
    if (made?.subassemblyWarning) throw new Stop(`the corridor has no subassembly (${made.subassemblyWarning}); the recipe cases need one`);
    now = await inventory();
  }
  site = now;
  details.site = now;
  check(!!(now.designProfile && now.group && now.corridor), "the fixture is still incomplete");
  if (!(now.designProfile && now.group && now.corridor)) throw new Stop("fixture incomplete");
});

// --- Status: modified mark and active command -------------------------------
await step("S1", "Status after a save: dbmod as the drawing has it, no command", async ({ details, check }) => {
  const saved = await execute({ saveDrawing: true, code: SAVE_ONLY, description: "PR42 live: save" });
  dataOf(saved, "save");
  details.receipt = { saved: saved.receipt?.saved, dbmodAfter: saved.receipt?.dbmodAfter, extraSaves: saved.receipt?.extraSaves ?? null, settledClean: saved.receipt?.settledClean ?? null };
  await pause(2000);
  const seen = (await statusDrawing()).drawing;
  const real = await dbmodNow();
  await pause(1000);
  const again = (await statusDrawing()).drawing;
  details.status = seen;
  details.statusAfterQuery = again;
  details.dbmodByQuery = real;
  check(Number.isInteger(seen?.dbmod), `status dbmod is ${JSON.stringify(seen?.dbmod)}, not a whole number`);
  check(again?.dbmod === real, `status dbmod ${again?.dbmod} differs from DBMOD ${real} read in Civil 3D`);
  check(seen?.activeCommand === null, `status activeCommand is ${JSON.stringify(seen?.activeCommand)}, not null`);
  check(samePath(seen?.databaseFilename, drawing), "status names another drawing");
});
await step("S2", "Status after an unsaved change: dbmod is not 0", async ({ details, check }) => {
  const result = await execute({ code: ADD_LINE, description: "PR42 live: unsaved line" });
  dataOf(result, "unsaved change");
  details.receiptDbmodAfter = result.receipt?.dbmodAfter;
  await pause(2000);
  const seen = (await statusDrawing()).drawing;
  const real = await dbmodNow();
  details.status = seen;
  details.dbmodByQuery = real;
  check(Number.isInteger(seen?.dbmod) && seen.dbmod !== 0, `status dbmod is ${JSON.stringify(seen?.dbmod)} after an unsaved change`);
  check(real !== 0, `DBMOD read in Civil 3D is ${real} after an unsaved change`);
  check(seen?.activeCommand === null, `status activeCommand is ${JSON.stringify(seen?.activeCommand)}, not null`);
});
await step("S3", "Status after saving again: dbmod follows", async ({ details, check }) => {
  const saved = await execute({ saveDrawing: true, code: SAVE_ONLY, description: "PR42 live: save" });
  dataOf(saved, "save");
  details.receipt = { saved: saved.receipt?.saved, dbmodAfter: saved.receipt?.dbmodAfter, extraSaves: saved.receipt?.extraSaves ?? null };
  await pause(2000);
  const real = await dbmodNow();
  await pause(1000);
  const seen = (await statusDrawing()).drawing;
  details.status = seen;
  details.dbmodByQuery = real;
  check(seen?.dbmod === real, `status dbmod ${seen?.dbmod} differs from DBMOD ${real} read in Civil 3D`);
  details.cleanAfterSave = real === 0;
});

// --- Hint for a station or point outside the range --------------------------
const HINT = /station or point outside the object's range/;
for (const [id, which, title] of [
  ["H1", "pointLocation", "Alignment.PointLocation beyond the end"],
  ["H2", "stationOffset", "Alignment.StationOffset for a point before the start"],
  ["H3", "elevationAt", "Profile.ElevationAt beyond the end"],
]) {
  await step(id, `Hint: ${title}`, async ({ details, check }) => {
    const result = await query({
      code: fillScript(CS.range, { alignmentHandle: site.alignment.handle, profileHandle: site.designProfile.handle, which }),
    });
    details.isError = result.isError;
    details.code = result.error?.code ?? null;
    details.message = String(result.error?.message ?? result.text ?? "").slice(0, 600);
    details.hint = result.error?.hint ?? null;
    details.data = result.isError ? null : result.data;
    const all = JSON.stringify([result.error ?? null, result.text ?? ""]);
    check(result.isError, "Civil 3D did not throw for this input");
    if (result.isError) check(HINT.test(all), "the error has no out-of-range hint");
  });
}

// --- corridor_points_by_code -------------------------------------------------
const points = async (params) => dataOf(await query({ skill: "corridor_points_by_code", params: { corridorHandle: site.corridor.handle, ...params } }), "corridor_points_by_code");
const dbmodBeforeReads = stopped ? null : await dbmodNow().catch(() => null);
const all = await step("P1", "Every built station, no filter", async ({ details, check }) => {
  const data = await points({});
  details.summary = { baseline: data.baseline, corridorOutOfDate: data.corridorOutOfDate, builtStationRange: data.builtStationRange, stationsRead: data.stationsRead, itemsListed: data.itemsListed, pointCodesFound: data.pointCodesFound, stationsWithoutAssembly: data.stationsWithoutAssembly };
  details.firstRow = data.rows?.[0] ?? null;
  check(data.stationsRead >= 3, `only ${data.stationsRead} stations read`);
  check((data.pointCodesFound ?? []).length > 0, "no point codes found");
  check(data.rows.every((row) => row.points.length > 0), "a station has no coded point");
  check(data.rows.every((row) => typeof row.profileElevation === "number"), "a station has no profileElevation");
  check(data.itemLimitReached === false, "the item limit was reached");
  check(data.rows.some((row) => row.points.some((point) => point.offset < 0)) && data.rows.some((row) => row.points.some((point) => point.offset > 0)), "points are not on both sides");
  return data;
});
await step("P2", "Code filter and one side", async ({ details, check }) => {
  // The code carried by the fewest points, so that the filter really removes something.
  const tally = new Map();
  for (const row of all.rows) for (const point of row.points) for (const code of point.codes) tally.set(code, (tally.get(code) ?? 0) + 1);
  const code = [...tally.entries()].sort((a, b) => a[1] - b[1] || a[0].localeCompare(b[0]))[0][0];
  const data = await points({ pointCodes: [code], side: "left" });
  details.code = code;
  details.itemsListed = data.itemsListed;
  details.firstRow = data.rows?.[0] ?? null;
  const listed = data.rows.flatMap((row) => row.points);
  check(listed.length > 0, "nothing listed");
  check(listed.every((point) => point.codes.some((item) => item.toLowerCase() === code.toLowerCase())), "a listed point lacks the code");
  check(listed.every((point) => point.offset <= 0.000001), "a listed point is on the right side");
  const expected = all.rows.flatMap((row) => row.points).filter((point) => point.codes.includes(code) && point.offset <= 0.000001).length;
  check(listed.length === expected, `${listed.length} points listed, ${expected} expected from the unfiltered read`);
  check(data.pointCodesFound.length === all.pointCodesFound.length, "pointCodesFound was narrowed by the filter");
});
await step("P3", "Listed stations: a built one, one within the tolerance, one between two built stations", async ({ details, check }) => {
  const built = all.rows.map((row) => row.station);
  const a = built[1];
  const between = Math.round(((built[1] + built[2]) / 2) * 1000) / 1000;
  const data = await points({ stations: [a + 0.01, between], stationSnapTolerance: 0.02 });
  details.requested = [a + 0.01, between];
  details.stationsRead = data.stationsRead;
  details.rows = data.rows.map((row) => ({ station: row.station, requestedStation: row.requestedStation, points: row.points.length }));
  details.stationsNotBuilt = data.stationsNotBuilt;
  check(data.stationsRead === 1 && Math.abs(data.rows[0].station - a) < 0.0001, "the station within the tolerance was not read at the built station");
  check(data.stationsNotBuilt.length === 1, "the station between two built ones is not reported as not built");
  const gap = data.stationsNotBuilt[0] ?? {};
  check(Math.abs(gap.stationBefore - built[1]) < 0.0001 && Math.abs(gap.stationAfter - built[2]) < 0.0001, "stationBefore/stationAfter are not the neighbouring built stations");
});
await step("P4", "Shapes with area", async ({ details, check }) => {
  const station = all.rows[1].station;
  const data = await points({ stations: [station], includeShapes: true });
  details.shapes = data.rows[0]?.shapes ?? null;
  check(Array.isArray(data.rows[0]?.shapes), "no shapes list");
  check((data.rows[0]?.shapes ?? []).some((shape) => shape.area > 0), "no shape with an area (the stock lane has pavement shapes)");
});
await step("P5", "Same points as an independent read of that station", async ({ details, check }) => {
  const row = all.rows[Math.floor(all.rows.length / 2)];
  const own = dataOf(await query({ code: fillScript(CS.crosscheck, { corridorHandle: site.corridor.handle, station: row.station }) }), "independent read");
  const key = (point) => `${point.offset.toFixed(4)}|${point.elevation.toFixed(4)}|${[...point.codes].sort().join(",")}`;
  const mine = [...new Set(row.points.map(key))].sort();
  const theirs = [...new Set(own.points.map(key))].sort();
  details.station = row.station;
  details.recipeCount = mine.length;
  details.independentCount = theirs.length;
  details.onlyInRecipe = mine.filter((item) => !theirs.includes(item)).slice(0, 5);
  details.onlyInIndependent = theirs.filter((item) => !mine.includes(item)).slice(0, 5);
  check(mine.length > 0 && JSON.stringify(mine) === JSON.stringify(theirs), "the recipe and the independent read differ");
});
await step("P6", "The reads left the drawing as it was", async ({ details, check }) => {
  const after = await dbmodNow();
  details.dbmodBefore = dbmodBeforeReads;
  details.dbmodAfter = after;
  check(after === dbmodBeforeReads, `DBMOD went from ${dbmodBeforeReads} to ${after} during read-only recipes`);
});

// --- rebuild_corridors -------------------------------------------------------
const rebuild = (params, switches = {}) => execute({ skill: "rebuild_corridors", params, description: "PR42 live: rebuild", ...switches });
await step("R2", "An up-to-date corridor is left alone by default", async ({ details, check }) => {
  const result = await rebuild({});
  const data = dataOf(result, "default run");
  details.data = data;
  details.changes = result.receipt?.changes?.modified?.byType ?? null;
  if (site.corridor.outOfDate) { details.note = "the corridor was out of date, so it was rebuilt"; return; }
  check(data.rebuiltCount === 0, `rebuiltCount is ${data.rebuiltCount}`);
  check((data.skippedUpToDate ?? []).includes(NAMES.corridor), "the corridor is not in skippedUpToDate");
});
await step("R3", "A handle that is not a corridor is refused", async ({ details, check }) => {
  const result = await rebuild({ corridorHandles: [site.alignment.handle] });
  details.data = result.data ?? result.text;
  check(!result.isError && result.data?.success === false, "not refused with success false");
  check(/does not resolve to a corridor/.test(result.data?.error ?? ""), "the error does not say what is wrong");
});
const raised = await step("R4", "Raise a design profile PVI: the corridor goes out of date", async ({ details, check }) => {
  const result = await execute({
    code: fillScript(CS.raisepvi, { profileHandle: site.designProfile.handle, corridorHandle: site.corridor.handle, delta: 0.25 }),
    description: "PR42 live: raise a PVI",
  });
  const data = dataOf(result, "raise PVI");
  details.data = data;
  await pause(2000);
  const now = await inventory();
  details.outOfDateAfter = now.corridor.outOfDate;
  const stale = await points({});
  details.recipeSaysOutOfDate = stale.corridorOutOfDate;
  check(Math.abs(data.elevationAfter - data.elevationBefore - 0.25) < 0.0001, "the PVI was not raised by 0.25");
  // Not a fault of the recipe if Civil 3D rebuilds on its own; recorded, and R5 then forces the rebuild.
  details.note = now.corridor.outOfDate ? "out of date, as expected" : "Civil 3D does not mark the corridor out of date (automatic rebuild?)";
  check(stale.corridorOutOfDate === now.corridor.outOfDate, "corridor_points_by_code reports another out-of-date state than the corridor");
  return { outOfDate: now.corridor.outOfDate, stale };
});
await step("R5", "Rebuild, saved: up to date again and the sections follow the profile", async ({ details, check }) => {
  const result = await rebuild(raised.outOfDate ? {} : { corridorHandles: [site.corridor.handle], onlyOutOfDate: false }, { saveDrawing: true, backup: true });
  const data = dataOf(result, "rebuild");
  details.data = data;
  details.receipt = { committed: result.receipt?.committed, saved: result.receipt?.saved, dbmodAfter: result.receipt?.dbmodAfter, extraSaves: result.receipt?.extraSaves ?? null, backupPath: result.receipt?.backupPath ?? null, modified: result.receipt?.changes?.modified?.byType ?? null };
  const one = data.corridors?.[0] ?? {};
  check(data.rebuiltCount === 1, `rebuiltCount is ${data.rebuiltCount}`);
  if (raised.outOfDate) check(one.wasOutOfDate === true, "wasOutOfDate is not true");
  check(one.outOfDateAfter === false, "outOfDateAfter is not false");
  check(one.builtStationsAfter > 0 && one.builtStationsAfter === one.builtStationsBefore, "built station counts differ or are 0");
  check((data.corridorsStillOutOfDate ?? []).length === 0, "corridorsStillOutOfDate is not empty");
  check(result.receipt?.committed === true && result.receipt?.saved === true, "the receipt does not say committed and saved");
  check(typeof result.receipt?.backupPath === "string" && fs.existsSync(result.receipt.backupPath), "no backup copy");
  const fresh = await points({});
  const middle = Math.floor(fresh.rows.length / 2);
  const was = raised.stale.rows[middle];
  const is = fresh.rows[middle];
  details.middleStation = is.station;
  details.profileElevation = { before: was.profileElevation, after: is.profileElevation };
  const maxZ = (row) => Math.max(...row.points.map((point) => point.elevation));
  details.highestPoint = { before: maxZ(was), after: maxZ(is) };
  check(fresh.corridorOutOfDate === false, "corridor_points_by_code still reports out of date");
  check(is.profileElevation > was.profileElevation + 0.01, "the profile elevation at the middle station did not rise");
  if (raised.outOfDate) check(maxZ(is) > maxZ(was) + 0.01, "the corridor points at the middle station did not rise with the profile");
});

await step("R6", "Preview of a forced rebuild keeps nothing", async ({ details, check }) => {
  const before = await dbmodNow();
  const result = await rebuild({ corridorHandles: [site.corridor.handle], onlyOutOfDate: false }, { preview: true });
  const data = dataOf(result, "preview");
  details.data = data;
  details.receipt = { preview: result.receipt?.preview, committed: result.receipt?.committed, saved: result.receipt?.saved, leftAfterPreview: result.receipt?.leftAfterPreview ?? null };
  await pause(1500);
  const after = await dbmodNow();
  details.dbmod = { before, after };
  check(data.rebuiltCount === 1, `rebuiltCount is ${data.rebuiltCount}`);
  check(data.corridors?.[0]?.builtStationsAfter > 0 && data.corridors[0].builtStationsAfter === data.corridors[0].builtStationsBefore, "built station counts differ or are 0");
  check(result.receipt?.preview === true && result.receipt?.committed !== true, "the receipt does not say preview, not committed");
  check(after === before, `DBMOD went from ${before} to ${after} after a preview`);
});

// --- set_sample_line_group_sources -------------------------------------------
const sources = (params, switches = {}) => execute({ skill: "set_sample_line_group_sources", params: { sampleLineGroupHandle: site.group.handle, ...params }, description: "PR42 live: sources", ...switches });
const sectionCount = async () => dataOf(await query({ code: fillScript(CS.sections, { groupHandle: site.group.handle, corridorHandle: site.corridor.handle }) }), "section count");
const listed = await step("G1", "List the sources in a preview", async ({ details, check }) => {
  const before = await dbmodNow();
  const result = await sources({}, { preview: true });
  const data = dataOf(result, "list");
  details.data = data;
  await pause(1500);
  const after = await dbmodNow();
  details.dbmod = { before, after };
  const surface = data.sources.find((item) => item.handle === site.surface.handle);
  const corridor = data.sources.find((item) => item.handle === site.corridor.handle);
  check(data.changedCount === 0, "something was changed without rows");
  check(surface?.sampled === true, "the ground surface is not listed as sampled");
  check(!!corridor && corridor.type === "Corridor", "the corridor is not listed as a Corridor source");
  check(after === before, `DBMOD went from ${before} to ${after} after a preview`);
  return { corridor, count: await sectionCount() };
});
await step("G2", "A style that does not exist is refused before any change", async ({ details, check }) => {
  const result = await sources({ sources: [[site.corridor.handle, "no such style 42"]] });
  details.data = result.data ?? result.text;
  check(!result.isError && result.data?.success === false, "not refused with success false");
  check(/code set style does not exist/.test(result.data?.error ?? ""), "the error does not name the code set style");
  const again = dataOf(await sources({}, { preview: true }), "list");
  check(again.sources.find((item) => item.handle === site.corridor.handle)?.sampled === listed.corridor.sampled, "the corridor source changed although the call was refused");
});
const target = listed ? !listed.corridor.sampled : true; // first the opposite of what the drawing has
await step("G3", `Switch the corridor source ${target ? "on" : "off"}, saved`, async ({ details, check }) => {
  const result = await sources({ sources: [[site.corridor.handle, ""]], sampled: target }, { saveDrawing: true, backup: true });
  const data = dataOf(result, "switch");
  details.changed = data.changed;
  details.receipt = { committed: result.receipt?.committed, saved: result.receipt?.saved, dbmodAfter: result.receipt?.dbmodAfter, extraSaves: result.receipt?.extraSaves ?? null, added: result.receipt?.changes?.added?.byType ?? null, erased: result.receipt?.changes?.erased?.byType ?? null };
  const one = data.changed?.[0] ?? {};
  check(data.changedCount === 1 && one.sampledBefore === !target && one.sampledAfter === target, "the reply does not show the switch");
  check(result.receipt?.committed === true && result.receipt?.saved === true, "the receipt does not say committed and saved");
  await pause(2000);
  const count = await sectionCount();
  details.sections = { before: listed.count, after: count };
  // One corridor section per sample line appears (or goes): seen in the list of all sections or by asking for the corridor's section.
  const step = (target ? 1 : -1) * count.sampleLines;
  const byList = count.sections - listed.count.sections === step;
  const bySource = count.corridorSections - listed.count.corridorSections === step;
  check(byList || bySource, `sections went ${listed.count.sections} -> ${count.sections}, corridor sections ${listed.count.corridorSections} -> ${count.corridorSections}; one ${target ? "more" : "fewer"} per sample line (${count.sampleLines}) expected`);
  const again = dataOf(await sources({}, { preview: true }), "list");
  const corridor = again.sources.find((item) => item.handle === site.corridor.handle);
  details.styleAfter = corridor?.style ?? null;
  check(corridor?.sampled === target, "a second listing does not show the new state");
});
await step("G4", "A section style for a corridor source is refused (it takes a code set style)", async ({ details, check }) => {
  if (!site.styles.sectionStyle) { details.note = "the drawing has no section style"; return; }
  const codeSets = site.styles.codeSetStyle;
  const result = await sources({ sources: [[site.corridor.handle, site.styles.sectionStyle]] });
  details.data = result.data ?? result.text;
  details.sectionStyle = site.styles.sectionStyle;
  details.codeSetStyle = codeSets;
  // Only meaningful when no code set style carries the same name.
  if (result.data?.success === true) { details.note = "a code set style of the same name exists; nothing proven"; return; }
  check(/code set style does not exist/.test(result.data?.error ?? ""), "the error does not name the code set style");
});
await step("G5", `Switch the corridor source ${target ? "off" : "on"} again, saved`, async ({ details, check }) => {
  const result = await sources({ sources: [[site.corridor.handle, ""]], sampled: !target }, { saveDrawing: true });
  const data = dataOf(result, "switch back");
  details.changed = data.changed;
  details.receipt = { committed: result.receipt?.committed, saved: result.receipt?.saved, dbmodAfter: result.receipt?.dbmodAfter, extraSaves: result.receipt?.extraSaves ?? null };
  await pause(2000);
  const count = await sectionCount();
  details.sections = count;
  check(data.changed?.[0]?.sampledAfter === !target, "the reply does not show the switch");
  check(count.sections === listed.count.sections && count.corridorSections === listed.count.corridorSections, `sections ${count.sections} / corridor sections ${count.corridorSections}; as at the start expected (${listed.count.sections} / ${listed.count.corridorSections})`);
});

// --- Active command in status (last: it leaves LINE waiting) -----------------
await step("A1", "Queue a LINE command that waits for input", async ({ details, check }) => {
  const result = await execute({ code: `Document.SendStringToExecute("_.LINE 0,0 ", true, false, false); return new { queued = true };`, description: "PR42 live: queue LINE" });
  details.error = result.error ?? null;
  check(!result.isError, `queuing failed: ${failText(result)}`);
  await pause(4000);
});
await step("A2", "Status names the waiting command without sending anything to Civil 3D", async ({ details, check }) => {
  const seen = (await statusDrawing()).drawing;
  details.status = seen;
  check(typeof seen?.activeCommand === "string" && /LINE/i.test(seen.activeCommand), `status activeCommand is ${JSON.stringify(seen?.activeCommand)}`);
  check(Number.isInteger(seen?.dbmod), "status dbmod is missing while a command waits");
});

await client.close().catch(() => {});
const counts = { pass: 0, fail: 0, skip: 0 };
for (const item of steps) counts[item.status]++;
const report = { ok: counts.fail === 0 && counts.skip === 0, counts, stopped, port, drawing, work, steps };
const reportPath = path.win32.join(work, "pr42-report.json");
fs.writeFileSync(reportPath, `${JSON.stringify(report, null, 2)}\n`, "utf8");
console.log(`\n${report.ok ? "PASS" : "FAIL"}: ${counts.pass} pass, ${counts.fail} fail, ${counts.skip} skipped`);
console.log(`Report: ${reportPath}`);
process.exitCode = report.ok ? 0 : 1;
