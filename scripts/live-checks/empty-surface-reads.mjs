#!/usr/bin/env node
// Live check: which reads of a TIN surface without points does Civil 3D survive?
//
// On 2026-12-24 a recipe that walked over GetTriangles(false) of such a surface ended Civil 3D 2025.2.6
// (AccessViolationException in TinSurfaceTriangleEnumerator.MoveNext). This check asks one thing after
// another, each in a call of its own. Found with it on the same day: only the two loops over the triangles
// end Civil 3D; every other read gives 0 or an error that a script can catch. Since then the script guard
// refuses a script that takes the triangles and nowhere asks how many there are, so these two must come
// back as refused.
//
//   npm run build
//   node scripts/live-checks/empty-surface-reads.mjs --port <port> --drawing <mcp_smoke*.dwg> [--reads general,elevation | --after vertices] [--out <folder>]
//   node scripts/live-checks/empty-surface-reads.mjs --bodies <folder>   (only writes the C# bodies, for the check in tests/skills)
//
// Every read is named before it is sent: when Civil 3D ends, the last line says which one did it. Start a
// new Civil 3D then and go on with --after <that read>.
//
// THROWAWAY DRAWING ONLY: it gets a surface MCP_Empty when it has none, which is not saved. A call with an
// unknown outcome stops the run; nothing is sent again.
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/client";
import { StdioClientTransport } from "@modelcontextprotocol/client/stdio";
import { isFixturePath, readToolResult, samePath, StopRun } from "../live-smoke/lib.mjs";

const repositoryRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "..");
const STAMP = new Date().toISOString().replace(/[-:T]/g, "").slice(0, 14);
const NAME = "MCP_Empty";
const OPEN = `var x = CivilDoc.GetSurfaceIds().Cast<ObjectId>().Select(id => Transaction.GetObject(id, OpenMode.ForRead)).OfType<TinSurface>().First(item => item.Name == "${NAME}");
var ring = new Point3dCollection(new[] { new Point3d(0, 0, 0), new Point3d(10, 0, 0), new Point3d(10, 10, 0), new Point3d(0, 10, 0), new Point3d(0, 0, 0) });
`;
// Those that only ask first, those that walk over the points and triangles last.
const READS = {
  general: "return x.GetGeneralProperties().NumberOfPoints;",
  terrain: "return x.GetTerrainProperties().SurfaceArea2D;",
  tin: "return x.GetTinProperties().NumberOfTriangles;",
  definition: "return new { entries = x.Operations.Count, breaklines = x.BreaklinesDefinition.Count, boundaries = x.BoundariesDefinition.Count };",
  elevation: "return x.FindElevationAtXY(5, 5);",
  triangleAt: "return x.FindTriangleAtXY(5, 5) == null;",
  vertexAt: "return x.FindVertexAtXY(5, 5) == null;",
  edgeAt: "return x.FindEdgeAtXY(5, 5) == null;",
  samples: "return x.SampleElevations(new Point3d(0, 0, 0), new Point3d(10, 10, 0)).Count;",
  intersection: "return x.GetIntersectionPoint(new Point3d(5, 5, 100), new Vector3d(0, 0, -1)).ToString();",
  volume: "return x.GetBoundedVolumes(ring, 0).Net;",
  inside: "return x.GetVerticesInsideBorder(ring).Count();",
  triangleCount: "return x.GetTriangles(false).Count;",
  allTriangleCount: "return x.GetTriangles(true).Count;",
  vertexCount: "return x.Vertices.Count;",
  vertices: "var n = 0; foreach (TinSurfaceVertex item in x.Vertices) n++; return n;",
  triangles: "var n = 0; foreach (TinSurfaceTriangle item in x.GetTriangles(false)) n++; return n;",
  trianglesProperty: "var n = 0; foreach (TinSurfaceTriangle item in x.Triangles) n++; return n;",
};

const REFUSED = ["triangles", "trianglesProperty"];

const options = {};
for (let index = 2; index < process.argv.length; index += 2) {
  const [key, value] = [process.argv[index], process.argv[index + 1]];
  if (key === "--port") options.port = Number(value);
  else if (["--drawing", "--out", "--reads", "--after", "--bodies"].includes(key) && value) options[key.slice(2)] = value;
  else throw new Error(`Unknown option ${key} ${value ?? ""}`);
}
if (options.bodies) {
  fs.mkdirSync(options.bodies, { recursive: true });
  for (const [name, text] of Object.entries(READS)) fs.writeFileSync(path.join(options.bodies, `query.${name}.${REFUSED.includes(name) ? "refused" : "passes"}.cs`), OPEN + text);
  process.exit(0);
}
if (!Number.isInteger(options.port)) throw new Error("--port is required.");
if (!options.drawing || !isFixturePath(options.drawing)) throw new Error("--drawing must be a mcp_smoke*.dwg file.");
const all = Object.keys(READS);
const reads = options.reads?.split(",") ?? all.slice(options.after ? all.indexOf(options.after) + 1 : 0);
if ([...reads, options.after ?? all[0]].some((name) => !READS[name])) throw new Error(`Known reads: ${all.join(", ")}.`);
options.out ??= path.join(os.tmpdir(), "c3dmcp-empty-surface", STAMP);
fs.mkdirSync(options.out, { recursive: true });

const report = [];
const print = (id, detail) => {
  report.push({ id, detail });
  fs.writeFileSync(path.join(options.out, `empty-surface-reads-${STAMP}.json`), `${JSON.stringify(report, null, 2)}\n`, "utf8");
  console.log(`${id}: ${JSON.stringify(detail)}`);
};
const client = new Client({ name: "civil3d-mcp-empty-surface-reads", version: "1.0.0" });
let expectedDrawing;
/** A reply; an unknown outcome ends the run. */
async function call(name, args) {
  let raw;
  try {
    raw = await client.callTool({ name, arguments: { expectedDrawing, ...args } }, { timeout: 180_000, maxTotalTimeout: 180_000 });
  } catch (error) {
    throw new StopRun(`${name}: no reply (${error?.message ?? error}); the outcome is unknown, nothing more is sent.`);
  }
  const result = readToolResult(raw);
  if (result.isError && !["reported_error", "not_started"].includes(result.error?.outcome)) throw new StopRun(`${name}: ${result.error?.code} (${result.error?.outcome}): ${result.error?.message}`);
  return result;
}
const must = async (name, args) => {
  const result = await call(name, args);
  if (result.isError || result.data?.success === false) throw new StopRun(`${name}: ${result.error?.message ?? JSON.stringify(result.data)}`);
  return result.data;
};

try {
  await client.connect(new StdioClientTransport({
    command: process.execPath, args: [path.join(repositoryRoot, "build", "index.js")], cwd: repositoryRoot,
    env: { ...process.env, LOG_LEVEL: "error", CIVIL3D_PORT: String(options.port) },
  }));
  const open = await must("civil3d_query", { code: "return new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid };" });
  if (!samePath(open.databaseFilename, options.drawing)) throw new StopRun(`The active drawing is ${open.databaseFilename}.`);
  expectedDrawing = open;
  const names = await must("civil3d_query", { code: "return CivilDoc.GetSurfaceIds().Cast<ObjectId>().Select(id => ((Autodesk.Civil.DatabaseServices.Surface)Transaction.GetObject(id, OpenMode.ForRead)).Name).ToList();" });
  if (!names.includes(NAME)) {
    await must("civil3d_execute", { code: `return TinSurface.Create("${NAME}", CivilDoc.Styles.SurfaceStyles[0]).Handle.ToString();`, description: "Empty surface reads: the surface" });
  }
  for (const name of reads) {
    console.log(`... ${name}`);
    const reply = await call("civil3d_query", { code: OPEN + READS[name] });
    print(name, reply.isError ? { code: reply.error.code, error: reply.error.message.slice(0, 240) } : { value: reply.data });
  }
} catch (error) {
  print("STOPPED", String(error?.message ?? error));
  process.exitCode = 1;
} finally {
  await client.close().catch(() => {});
}
console.log(`Report: ${options.out}`);
