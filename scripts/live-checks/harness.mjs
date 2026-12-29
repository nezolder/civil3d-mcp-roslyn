// What the live checks of this folder have in common: arguments, the C# bodies as files, calls
// through this checkout's built server, steps with a result, and the report. A step that fails is
// recorded and the next one runs. A call with an unknown outcome stops the run; nothing is sent
// again. Used by corridor-target-kinds.mjs, field-log-gaps.mjs, large-design-checks.mjs,
// missing-subassembly-files.mjs, real-model-checks.mjs, style-components.mjs and view-only-changes.mjs; the older checks
// carry their own copy.
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/client";
import { StdioClientTransport } from "@modelcontextprotocol/client/stdio";
import { isFixturePath, NAMES, readToolResult, samePath, StopRun } from "../live-smoke/lib.mjs";

export { StopRun };

const repositoryRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "..");
export const STAMP = new Date().toISOString().replace(/[-:T]/g, "").slice(0, 14);

/** C# for a handle that is given as text. */
export const ID = `ObjectId Id(string handle) => Database.GetObjectId(false, new Handle(System.Convert.ToInt64(handle, 16)), 0);
`;
/** The names of the first styles of the drawing and the handle of the smoke test's ground surface. */
export const STYLES = ["query", `string First(IEnumerable<ObjectId> ids) => ids.Select(id => Transaction.GetObject(id, OpenMode.ForRead)).OfType<Autodesk.Civil.DatabaseServices.Styles.StyleBase>().Select(s => s.Name).FirstOrDefault();
var styles = CivilDoc.Styles;
return new
{
    alignmentStyle = First(styles.AlignmentStyles.Cast<ObjectId>()), alignmentLabelSet = First(styles.LabelSetStyles.AlignmentLabelSetStyles.Cast<ObjectId>()),
    profileStyle = First(styles.ProfileStyles.Cast<ObjectId>()), profileLabelSet = First(styles.LabelSetStyles.ProfileLabelSetStyles.Cast<ObjectId>()),
    surfaceStyle = First(styles.SurfaceStyles.Cast<ObjectId>()),
    surface = CivilDoc.GetSurfaceIds().Cast<ObjectId>().Select(id => (Autodesk.Civil.DatabaseServices.Surface)Transaction.GetObject(id, OpenMode.ForRead))
        .Where(s => s.Name == "$surface").Select(s => s.Handle.ToString()).FirstOrDefault()
};`];

/** Puts the values in place of $name; a longer name goes first, so $station does not take a part of $stations. */
export const fill = (text, values) => Object.entries(values).sort(([a], [b]) => b.length - a.length)
  .reduce((body, [name, value]) => body.replaceAll(`$${name}`, String(value)), text);

export const near = (a, b, tolerance) => typeof a === "number" && typeof b === "number" && Math.abs(a - b) <= tolerance;
export const same = (a, b) => JSON.stringify(a) === JSON.stringify(b);
export const round3 = (value) => Math.round(value * 1000) / 1000;
const literal = (value) => (typeof value !== "number" ? String(value) : Number.isInteger(value) ? `${value}.0` : String(value));
/** Rows as C# tuples; numbers become doubles, texts go in as they are. */
export const tuples = (rows) => rows.map((row) => `(${row.map(literal).join(", ")})`).join(", ");
export const doubles = (values) => values.map(literal).join(", ");
export const pause = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

/** Repeatable numbers from 0 to 1 for made-up data (mulberry32). */
export function randomNumbers(seed) {
  let state = seed;
  return () => {
    state = (state + 0x6d2b79f5) | 0;
    let t = Math.imul(state ^ (state >>> 15), 1 | state);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

/**
 * Reads the arguments every check takes, --port, --drawing, --out, --only and
 * --bodies, and the check's own ones by name. With --bodies it writes the C#
 * bodies, filled with `sample`, and ends the process.
 */
export function parseArguments({ name, groups, own = {}, bodies, sample }) {
  const options = { ...own };
  const argv = process.argv.slice(2);
  for (let index = 0; index < argv.length; index += 2) {
    const key = argv[index].replace(/^--/, "");
    const value = argv[index + 1];
    if (!argv[index].startsWith("--") || value === undefined || !(["port", "drawing", "out", "only", "bodies"].includes(key) || key in own))
      throw new Error(`Unknown option ${argv[index]}`);
    options[key] = key === "port" ? Number(value) : value;
  }
  if (options.bodies) {
    fs.mkdirSync(options.bodies, { recursive: true });
    for (const [body, [kind, text]] of Object.entries(bodies)) fs.writeFileSync(path.join(options.bodies, `${kind}.${body}.passes.cs`), fill(text, sample));
    console.log(`${Object.keys(bodies).length} bodies written to ${options.bodies}`);
    process.exit(0);
  }
  if (!Number.isInteger(options.port)) throw new Error("--port is required.");
  if (!options.drawing || !isFixturePath(options.drawing)) throw new Error("--drawing must be a mcp_smoke*.dwg file.");
  options.groups = options.only ? options.only.split(",") : groups;
  const unknown = options.groups.filter((group) => !groups.includes(group));
  if (unknown.length > 0) throw new Error(`--only takes ${groups.join(", ")}.`);
  options.out ??= path.join(os.tmpdir(), `c3dmcp-${name}`, STAMP);
  fs.mkdirSync(options.out, { recursive: true });
  return options;
}

/**
 * Runs one check: `run(live)` does the steps, then the report is written and the process ends.
 * With `ground: false` the drawing need not have the smoke test's ground surface, and `live.styles` stays empty.
 */
export async function runCheck({ name, bodies, options, prefix, ground = true }, run) {
  const cases = [];
  const failed = [];
  const print = (id, result, detail) => {
    cases.push({ id, result, detail, at: new Date().toISOString() });
    console.log(`${result.toUpperCase()} ${id}: ${JSON.stringify(detail)?.slice(0, 1800)}`);
  };
  const client = new Client({ name: `civil3d-mcp-${name}`, version: "1.0.0" });
  const transport = new StdioClientTransport({
    command: process.execPath,
    args: [path.join(repositoryRoot, "build", "index.js")],
    cwd: repositoryRoot,
    env: { ...process.env, LOG_LEVEL: "error", CIVIL3D_PORT: String(options.port) },
  });

  let expectedDrawing;
  /** The reply; an error with a known outcome is returned, an unknown outcome stops the run. */
  async function call(tool, args) {
    let raw;
    try {
      raw = await client.callTool({ name: tool, arguments: args }, { timeout: 900000, maxTotalTimeout: 900000 });
    } catch (error) {
      throw new StopRun(`${tool}: no reply (${error?.message ?? error}); the outcome is unknown, nothing more is sent.`);
    }
    const hint = raw?.content?.find((block) => block?.text?.startsWith('{"recipeHint"'));
    const result = { ...readToolResult(raw), recipeHint: hint && JSON.parse(hint.text).recipeHint };
    if (result.isError && !["reported_error", "not_started"].includes(result.error?.outcome))
      throw new StopRun(`${tool}: ${result.error?.code ?? "error"} (${result.error?.outcome ?? "?"}): ${result.error?.message ?? result.text}`);
    return result;
  }
  // A reply cut for size comes as { result, truncated: [...] }; the payload is in result.
  const payload = (reply) => {
    if (reply.isError) throw new Error(`${reply.error?.code ?? "error"}: ${reply.error?.message ?? reply.text}`);
    return Array.isArray(reply.data?.truncated) && reply.data.result ? reply.data.result : reply.data;
  };
  const code = (body, values = {}) => fill(bodies[body][1], { prefix, ...values });
  const describe = (text) => `Live check ${name}: ${text}`;

  const live = {
    options, prefix, cases, print, call, payload, code,
    query: async (args) => payload(await call("civil3d_query", { expectedDrawing, ...args })),
    execute: (args, description) => call("civil3d_execute", { expectedDrawing, changeItems: 10, ...args, description: describe(description) }),
    recipe: (skill, params, extra = {}) => live.query({ skill, params, ...extra }),
    read: (body, values, extra = {}) => live.query({ code: code(body, values), ...extra }),
    /** The same body on the saved file, which is read from disk. */
    readFile: async (body, values) => payload(await call("civil3d_query", { drawingFile: options.drawing, code: code(body, values) })),
    dbmod: () => live.query({ code: 'return System.Convert.ToInt32(Application.GetSystemVariable("DBMOD"));' }),
    /** A write that must be committed and, unless told otherwise, saved. The whole reply. */
    async commit(args, description) {
      const reply = await live.execute({ saveDrawing: true, ...args }, description);
      const data = payload(reply);
      if (reply.receipt?.committed !== true || (args.saveDrawing !== false && reply.receipt?.saved !== true) || data?.success === false)
        throw new Error(`${description}: not written: ${JSON.stringify({ data, receipt: reply.receipt }).slice(0, 1500)}`);
      return { ...reply, data };
    },
    write: async (args, description) => (await live.commit(args, description)).data,
    make: (body, values, description) => live.write({ code: code(body, values) }, description),
    /** A write that must be refused without a change. */
    async refused(args, pattern, description) {
      const reply = await live.execute(args, description);
      const text = reply.isError ? `${reply.error?.code}: ${reply.error?.message}` : reply.data?.error;
      return { ok: reply.data?.success !== true && reply.receipt?.committed !== true && pattern.test(text ?? ""), text, committed: reply.receipt?.committed, writeId: reply.receipt?.writeId };
    },
    /** Takes back the last write with Civil 3D's Undo. */
    async undo(writeId, inputs = {}) {
      const started = Date.now();
      const reply = await call("civil3d_execute", { expectedDrawing, undoWriteId: writeId, description: describe("undo"), ...inputs });
      return { ok: !reply.isError && reply.receipt?.undo?.complete === true, error: reply.error?.code, message: reply.error?.message?.slice(0, 400), undo: reply.receipt?.undo,
        saved: reply.receipt?.saved, dbmodAfter: reply.receipt?.dbmodAfter, ms: Date.now() - started };
    },
    /** One step: `run` returns [pass, detail]; an error with a known outcome fails the step only. */
    async step(id, work) {
      let pass = false;
      try {
        let detail;
        [pass, detail] = await work();
        print(id, pass ? "pass" : "fail", detail);
      } catch (error) {
        if (error instanceof StopRun) throw error;
        print(id, "fail", String(error?.message ?? error));
      }
      if (!pass) failed.push(id);
      return Boolean(pass);
    },
    /** A step the rest cannot do without. */
    async need(id, work) {
      if (!(await live.step(id, work))) throw new StopRun(`${id} failed; the rest needs it.`);
    },
    /** Something Civil 3D may do either way: recorded, never a failure. */
    async note(id, work) {
      try {
        print(id, "info", await work());
      } catch (error) {
        if (error instanceof StopRun) throw error;
        print(id, "info", { error: String(error?.message ?? error) });
      }
    },
  };

  let stopped = false;
  try {
    await client.connect(transport);
    const status = payload(await call("civil3d_skills", { action: "status", view: "full" }));
    const instance = status.instances?.find((item) => item.port === options.port);
    await live.need("S1 target", async () => [Boolean(instance && samePath(instance.activeDrawing?.databaseFilename ?? "", options.drawing)),
      { server: status.server?.commit, plugin: instance?.pluginBuild?.commit, active: instance?.activeDrawing?.databaseFilename }]);
    const identity = await live.query({ code: "return new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid };" });
    await live.need("S2 identity", async () => [samePath(identity.databaseFilename, options.drawing), identity]);
    expectedDrawing = identity;
    await live.need("S2b a clean drawing", async () => {
      // A plot or an undo before this run leaves the drawing marked modified, and the first write needs a clean one.
      const before = await live.dbmod();
      if (before !== 0) await live.write({ code: "return new { settle = true };" }, "save before the check");
      const after = await live.dbmod();
      return [after === 0, { before, after }];
    });
    if (ground) {
      live.styles = await live.read("styles", { surface: NAMES.surface });
      await live.need("S3 styles and ground surface", async () => [Object.values(live.styles).every(Boolean), live.styles]);
    }
    await run(live);
    print("Z1 DBMOD at the end", "info", { dbmod: await live.dbmod() });
  } catch (error) {
    stopped = true;
    print("stop", "fail", String(error?.message ?? error));
  } finally {
    await client.close().catch(() => {});
    const report = path.join(options.out, `${name}.json`);
    fs.writeFileSync(report, JSON.stringify({ stamp: STAMP, drawing: options.drawing, port: options.port, groups: options.groups, cases }, null, 2));
    console.log(`${cases.filter((item) => item.result === "pass").length} passed, ${failed.length} failed${failed.length ? `: ${failed.join("; ")}` : ""}. Report: ${report}`);
  }
  process.exit(stopped || failed.length > 0 ? 1 : 0);
}
