// Live smoke test: builds a small generated Civil 3D drawing through the MCP
// server and runs a fixed set of read and write cases on it. This module holds
// everything that does not touch the machine (no files, no processes), so that
// it can be tested without Civil 3D; scripts/live-smoke.mjs does the rest.

import path from "node:path";
import { buildEarthwork, inspectEarthwork } from "./earthwork.mjs";
import { inspectBuiltLanes, inspectRoad } from "./road-checks.mjs";

/** Prefer the requested product language only on an exact directory match.
 * Civil's /language codes and regional template packs can differ. */
export function selectStockTemplate(options, language) {
  const preferred = options.filter(o => language && o.folder.toLowerCase() === language.toLowerCase());
  if (preferred.length === 1) return preferred[0].file;
  if (options.length < 2) return options[0]?.file ?? null;
  throw new Error("Several stock templates found. Choose --template explicitly. Folders: " +
    options.map(o => o.folder).join(", "));
}

export const REPORT_SCHEMA = "civil3d-mcp-live-smoke/v1";
/** The fixture drawing's file name always starts with this; nothing else is written to. */
export const FIXTURE_PREFIX = "mcp_smoke";

export const NAMES = Object.freeze({
  surface: "MCP_Ground",
  alignment: "MCP_Centerline",
  groundProfile: "MCP_Ground_profile",
  profileView: "MCP_Profile_view",
  designProfile: "MCP_Design_profile",
  sampleLineGroup: "MCP_Sample_lines",
  assembly: "MCP_Assembly",
  corridor: "MCP_Corridor",
});

/** Origin of the generated site, in drawing units. */
const ORIGIN = Object.freeze({ x: 1000, y: 2000 });

/**
 * Ground elevation of the generated surface. A plane, so that the TIN gives
 * back exactly this value anywhere inside the grid.
 */
export function groundElevation(x, y) {
  return round3(100 + 0.015 * (x - ORIGIN.x) + 0.02 * (y - ORIGIN.y));
}

/** Grid of (x, y, z) rows, 400 x 160 drawing units, 20 apart: 21 x 9 = 189 points. */
export function surfacePoints() {
  const rows = [];
  for (let dx = 0; dx <= 400; dx += 20) {
    for (let dy = -80; dy <= 80; dy += 20) {
      const x = ORIGIN.x + dx;
      const y = ORIGIN.y + dy;
      rows.push([x, y, groundElevation(x, y)]);
    }
  }
  return rows;
}

/** The centerline polyline: three straight legs inside the surface grid. */
export function centerlineVertices() {
  return [
    [ORIGIN.x + 20, ORIGIN.y, 0],
    [ORIGIN.x + 150, ORIGIN.y + 25, 0],
    [ORIGIN.x + 260, ORIGIN.y - 10, 0],
    [ORIGIN.x + 380, ORIGIN.y + 15, 0],
  ];
}

/** Design profile PVIs (station, elevation, curve length) for an alignment of this range. */
export function designPvis(startStation, endStation) {
  const length = endStation - startStation;
  const middle = startStation + length / 2;
  return [
    [round3(startStation), 100.8, 0],
    [round3(middle), 104.2, 60],
    [round3(endStation), 106.1, 0],
  ];
}

/** Probe line segments, outside the corridor and the surface. */
export const PROBE_LINE = Object.freeze({ x1: 900, y1: 1850, x2: 960, y2: 1850 });
export const DIRTY_LINE = Object.freeze({ x1: 900, y1: 1840, x2: 960, y2: 1840 });
/** Preview of a layer and 3D polylines, also outside the corridor and the surface. */
export const PREVIEW_POLYLINES = Object.freeze({ layerName: "MCP_Preview_3d", polylineCount: 3, x0: 900, y0: 1900 });

function round3(value) {
  return Math.round(value * 1000) / 1000;
}

// ---------------------------------------------------------------------------
// C# bodies

const NAME_PATTERN = /^[\p{L}\p{N} _.\-()]{1,255}$/u;

/** A C# literal for a parameter value; strings are limited to plain names. */
export function csharpLiteral(value) {
  if (typeof value === "boolean") return value ? "true" : "false";
  if (typeof value === "number") {
    if (!Number.isFinite(value)) throw new Error("A script parameter must be a finite number.");
    const text = String(value);
    return /[.eE]/.test(text) ? text : `${text}.0`;
  }
  if (typeof value === "string") {
    if (!NAME_PATTERN.test(value)) {
      throw new Error(`A script parameter is not a plain name: ${JSON.stringify(value)}`);
    }
    return `"${value}"`;
  }
  throw new Error("A script parameter must be a string, a number or a boolean.");
}

/**
 * Fills the lines marked "// smoke-param" of a script body. Every marked line
 * must get a value and every value must find its line, so a renamed variable
 * cannot slip through.
 */
export function fillScript(source, values) {
  const used = new Set();
  const filled = source.replace(
    /^(var\s+([A-Za-z_][A-Za-z0-9_]*)\s*=\s*)([^;]+)(;\s*\/\/ smoke-param)$/gm,
    (_line, head, name, _literal, tail) => {
      if (!Object.prototype.hasOwnProperty.call(values, name)) {
        throw new Error(`Script parameter '${name}' has no value.`);
      }
      used.add(name);
      return `${head}${csharpLiteral(values[name])}${tail}`;
    }
  );
  const unused = Object.keys(values).filter((name) => !used.has(name));
  if (unused.length > 0) throw new Error(`No script line for parameter(s): ${unused.join(", ")}`);
  return filled;
}

// ---------------------------------------------------------------------------
// Civil 3D start

/** Path of the fixture drawing in the output folder. */
export function fixtureDrawingPath(outDir) {
  return path.win32.join(outDir, `${FIXTURE_PREFIX}.dwg`);
}

/**
 * Startup script for the first acad.exe start (/b): saves the new drawing at
 * once under the fixture name and quits. The run then opens that file in a
 * second start, the way a drawing is normally opened: in the first live run a
 * drawing named by SAVEAS in the same session failed its second saved write
 * (eFileAccessErr).
 */
export function startupScript(drawingPath) {
  if (/["\r\n]/.test(drawingPath)) throw new Error("The drawing path cannot hold quotes or line breaks.");
  return ["FILEDIA", "0", "_.SAVEAS", "", `"${drawingPath}"`, "FILEDIA", "1", "_.QUIT", ""].join("\r\n");
}

/**
 * acad.exe arguments: with scriptPath a new drawing from the template running
 * the startup script, with drawing that existing file opened.
 */
export function acadArguments({ acadPath, template, profile, language, scriptPath, drawing }) {
  const args = [];
  if (drawing) {
    args.push(drawing);
  } else {
    if (template) args.push("/t", template);
    args.push("/b", scriptPath);
  }
  args.push("/ld", path.win32.join(path.win32.dirname(acadPath), "AecBase.dbx"));
  if (profile) args.push("/p", profile);
  args.push("/product", "C3D");
  if (language) args.push("/language", language);
  return args;
}

/**
 * Picks the Civil 3D instance the run talks to from a status reply: the one
 * this run started (by process id), or else the only one started after it.
 */
export function pickStartedInstance(status, processId, launchedAtMs) {
  const instances = Array.isArray(status?.instances) ? status.instances : [];
  const byProcess = instances.filter((instance) => instance.processId === processId);
  if (byProcess.length === 1) return byProcess[0];
  const newer = instances.filter((instance) => {
    const started = Date.parse(instance.startedAtUtc ?? "");
    return Number.isFinite(started) && started >= launchedAtMs - 1000;
  });
  return newer.length === 1 ? newer[0] : null;
}

export function samePath(a, b) {
  if (typeof a !== "string" || typeof b !== "string") return false;
  const norm = (value) => path.win32.normalize(value).toLowerCase();
  return norm(a) === norm(b);
}

/** Whether a drawing path can be the fixture of this run: named mcp_smoke*.dwg. */
export function isFixturePath(drawingPath, expectedPath) {
  if (typeof drawingPath !== "string" || drawingPath.length === 0) return false;
  if (expectedPath) return samePath(drawingPath, expectedPath);
  const base = path.win32.basename(drawingPath).toLowerCase();
  return base.startsWith(FIXTURE_PREFIX) && base.endsWith(".dwg");
}

// ---------------------------------------------------------------------------
// Tool results

/** Thrown to stop the whole run; no later call is sent. */
export class StopRun extends Error {
  constructor(reason) {
    super(reason);
    this.name = "StopRun";
  }
}

/** Reads a tool reply: the result, the receipt and the structured error. */
export function readToolResult(result) {
  const blocks = Array.isArray(result?.content) ? result.content : [];
  const texts = blocks.filter((block) => block?.type === "text").map((block) => block.text ?? "");
  let data;
  let receipt = result?.structuredContent?.receipt;
  let drawingFile = result?.structuredContent?.drawingFile;
  for (const [index, text] of texts.entries()) {
    let parsed;
    try {
      parsed = JSON.parse(text);
    } catch {
      continue;
    }
    if (index > 0 && parsed && typeof parsed === "object" && "receipt" in parsed) {
      receipt = receipt ?? parsed.receipt;
    } else if (index > 0 && parsed && typeof parsed === "object" && "drawingFile" in parsed) {
      drawingFile = drawingFile ?? parsed.drawingFile;
    } else if (index === 0) {
      data = parsed;
    }
  }
  return {
    isError: result?.isError === true,
    data,
    text: texts[0] ?? "",
    receipt,
    drawingFile,
    error: result?.structuredContent?.error,
  };
}

function check(condition, message, problems) {
  if (!condition) problems.push(message);
}

// ---------------------------------------------------------------------------
// The run

// Preserve the distinction between an edit, its transaction, and the disk
// save even when the caller throws before checking the reply. Count only
// what the tracker observed. Missing values are unknown, never zeros.
function writeEvidence(args, result, startedAtUtc, durationMs) {
  const r = result?.receipt;
  const changes = r?.changes;
  return {
    startedAtUtc, durationMs, operation: args.skill ?? args.description,
    errorCode: result?.error?.code, outcome: result ? result.error?.outcome : "unknown",
    preview: args.preview === true, saveRequested: args.saveDrawing === true,
    committed: r?.committed ?? null, saved: r?.saved ?? null, commitUncertain: r?.commitUncertain,
    dbmodBefore: r?.dbmodBefore ?? null, dbmodAfter: r?.dbmodAfter ?? null,
    added: changes?.added?.count ?? null, modified: changes?.modified?.count ?? null,
    erased: changes?.erased?.count ?? null, complete: changes?.complete, rolledBack: changes?.rolledBack,
    extraSaves: r?.saveSettle?.extraSaves, settledClean: r?.saveSettle?.clean, stopped: r?.saveSettle?.stopped,
  };
}

// Several sections are deliberately omitted when the installed build or stock
// subassemblies do not support them. Count against a fixed set, even after an
// early stop. A successful smoke run can cover only part of this set.
const ROAD_CONTROLS = [
  "S1b", "F7", "R5", "R10", "R11", "R11a", "R12", "R12a", "R13", "R14", "R15", "R16", "R16a",
  "R17", "R18", "R19", "W0a", "W0b", "D2", "D3", "D4", "W6a", "W8",
];

function roadCoverage(steps, earthwork) {
  const controls = earthwork ? [...ROAD_CONTROLS, "V1", "V2", "V3", "V4", "V5", "D5"] : ROAD_CONTROLS;
  const statuses = new Map(steps.map(({ id, status }) => [id, status]));
  const cases = status => controls.filter(id => statuses.get(id) === status);
  const passed = cases("pass").length;
  return {
    total: controls.length, passed, complete: passed === controls.length,
    missing: cases(undefined), skipped: cases("skip"), warnings: cases("warn"), failed: cases("fail"),
  };
}

export function roadCoverageText(coverage) {
  const lines = [`Generated road controls ${coverage.passed}/${coverage.total} passed (${coverage.complete ? "complete" : "incomplete"})`];
  for (const key of ["missing", "skipped", "warnings", "failed"]) {
    if (coverage[key].length) lines.push(`${key} ${coverage[key].join(", ")}`);
  }
  return lines.join(" · ");
}

/**
 * Runs the fixture build and the cases in a fixed order and returns the report.
 *
 * deps.client          MCP client pinned to the test instance (callTool).
 * deps.wrongTokenClient optional; an MCP client that presents a wrong token.
 * deps.scripts         { name: C# body } from scripts/live-smoke/csharp.
 * deps.fileExists      (path) => boolean, for the backup copy.
 * deps.fileStamp       (path) => modification time and size of the saved fixture or backup.
 * deps.fileDigest      (path) => promise of a SHA-256 digest, used only around the two switches.
 * deps.expectedPath    the fixture's full path when this run made it.
 * deps.port            the pinned port.
 * deps.earthwork       also build and check a TIN balance with two boundaries.
 * deps.timeouts        { callMs, writeMs }.
 * deps.now             () => ms; deps.log (line) => void.
 * deps.firstCommandWaitMs  optional; how long the first read may be asked again while Civil 3D is
 *                      still loading and cannot start a command.
 *
 * A call whose outcome is unknown (timeout, lost connection) stops the run at
 * once. No call is ever sent twice, except the one idempotency case, which
 * sends the same save on purpose and expects the refusal, and the first read
 * of S2 while a Civil 3D that was just started has not run it yet.
 */
export async function runSmoke(deps) {
  const now = deps.now ?? (() => Date.now());
  const log = deps.log ?? (() => {});
  const startedAt = now();
  const steps = [];
  const state = { instance: null, expectedDrawing: null, handles: {}, styles: {}, corridor: false, marker: null };
  let stopReason = null;
  const writes = [];

  async function callTool(client, name, args, timeoutMs) {
    const isWrite = name === "civil3d_execute";
    const begin = now();
    const record = result => writes.push(writeEvidence(args, result, new Date(begin).toISOString(), Math.round(now() - begin)));
    let raw;
    try {
      raw = await client.callTool({ name, arguments: args }, {
        timeout: timeoutMs,
        maxTotalTimeout: timeoutMs,
      });
    } catch (error) {
      const message = error instanceof Error ? error.message : String(error);
      if (isWrite) record(null);
      throw new StopRun(`${name}: no reply (${message}); the outcome is unknown, nothing more is sent.`);
    }
    const result = readToolResult(raw);
    if (isWrite) {
      record(result);
      const receipt = result.receipt;
      // Even an optional test or deliberate negative control must stop here.
      if (receipt?.commitUncertain || result.error?.code === "CIVIL3D.SAVE_FAILED" ||
          (result.isError && receipt?.committed === true) ||
          (args.saveDrawing && !args.preview && !result.isError && (receipt?.committed !== true || receipt.saved !== true)) ||
          receipt?.saveSettle?.stopped === "extraSaveFailed") {
        throw new StopRun((result.error?.code ?? receipt?.saveSettle?.stopped ?? "Unconfirmed save") +
          ": " + (result.isError ? result.text : receipt?.saveSettle?.saveError ?? "Check the write receipt") +
          " Keep the drawing open. Inspect memory and disk separately. Do not replay this write.");
      }
    }
    if (result.isError && result.error?.outcome === "unknown") {
      throw new StopRun(
        `${name}: ${result.error.code ?? "error"} with unknown outcome; nothing more is sent.`
      );
    }
    return result;
  }

  const query = (args, client = deps.client) =>
    callTool(client, "civil3d_query", args, deps.timeouts.callMs);
  const execute = (args) =>
    callTool(deps.client, "civil3d_execute", { changeItems: 20, ...args }, deps.timeouts.writeMs);
  const guarded = (args) => ({ expectedDrawing: state.expectedDrawing, ...args });
  const script = (name, values = {}) => fillScript(deps.scripts[name], values);

  async function step(id, title, body, { optional = false } = {}) {
    if (stopReason) {
      steps.push({ id, title, status: "skip", problems: [], details: { reason: "the run stopped earlier" } });
      return null;
    }
    const begin = now();
    const problems = [];
    const warnings = [];
    const details = {};
    const writeStart = writes.length;
    let value = null;
    try {
      value = await body({ problems, details, warnings });
    } catch (error) {
      if (error instanceof StopRun) {
        problems.push(error.message);
        stopReason = error.message;
      } else {
        problems.push(error instanceof Error ? error.message : String(error));
      }
    }
    if (writes.length > writeStart) details.writes = writes.slice(writeStart);
    const failed = problems.length > 0;
    const status = failed ? (optional && !stopReason ? "warn" : "fail") : warnings.length > 0 ? "warn" : "pass";
    const notes = failed ? problems : warnings;
    steps.push({ id, title, status, ms: Math.round(now() - begin), problems, warnings, details });
    log(`${status.toUpperCase().padEnd(4)} ${id} ${title}${notes.length > 0 ? `: ${notes.join(" | ")}` : ""}`);
    return failed ? null : value ?? true;
  }

  /** A step that the rest of the run depends on: its failure stops the run. */
  async function required(id, title, body) {
    const value = await step(id, title, body);
    if (value === null && !stopReason) stopReason = `${id} failed; the later cases need it.`;
    return value;
  }

  /**
   * A fixture write may leave only the window or view bits of DBMOD (8, 16)
   * after its save: no drawing content is unsaved. Seen live twice at the
   * profile view step, both times in the first run after a fresh start; a
   * later save was clean. It is a warning there, and the settle step before
   * the write cases still has to get the drawing fully clean.
   */
  const VIEW_ONLY_DBMOD = 8 | 16;
  const viewOnly = (dbmod) => Number.isInteger(dbmod) && dbmod !== 0 && (dbmod & ~VIEW_ONLY_DBMOD) === 0;

  function expectWrite(result, problems, { saved, warnings = null }) {
    if (result.isError) {
      problems.push(`error ${result.error?.code ?? ""}: ${result.text}`.trim());
      return false;
    }
    const receipt = result.receipt;
    check(receipt?.committed === true, "receipt.committed is not true", problems);
    if (saved) {
      check(receipt?.saved === true, "receipt.saved is not true", problems);
      if (warnings && viewOnly(receipt?.dbmodAfter)) {
        warnings.push(`receipt.dbmodAfter is ${receipt.dbmodAfter} (window or view changed only; content saved)`);
      } else {
        check(receipt?.dbmodAfter === 0, `receipt.dbmodAfter is ${receipt?.dbmodAfter}, not 0`, problems);
      }
    }
    if (result.data && typeof result.data === "object" && result.data.success === false) {
      problems.push(`the script reported: ${result.data.error ?? "success false"}`);
    }
    return problems.length === 0;
  }

  const writeSwitches = { requireClean: true, saveDrawing: true };
  // Civil 3D can mark the drawing modified again right after a save, when it
  // updates a new profile view or corridor on its own (first live run: DBMOD 1
  // 42 ms after a saved write had reported 0). The fixture steps therefore do
  // not ask for a clean drawing; the write cases do, after settle().
  const fixtureSwitches = { requireClean: false, saveDrawing: true };
  // File metadata is supplementary. A failed stat must never mask the
  // transaction receipt, imply a rollback or trigger a new Civil call.
  function fileStamp(path = state.expectedDrawing.databaseFilename) {
    try { return deps.fileStamp(path); }
    catch { return null; }
  }

  function changed(before, after) {
    return before == null || after == null ? null : before !== after;
  }

  const sleep = deps.sleep ?? ((ms) => new Promise((resolve) => setTimeout(resolve, ms)));

  /**
   * Saves until the drawing stays clean: a save, a short wait, a DBMOD read,
   * at most three rounds. Each save is a new, deliberate call after a known
   * outcome, never a resend of an unclear one.
   */
  async function settle(id, title) {
    return required(id, title, async ({ problems, details }) => {
      details.rounds = [];
      for (let round = 1; round <= 3; round++) {
        const result = await execute(guarded({
          requireClean: false,
          saveDrawing: true,
          code: script("save_only"),
          description: "MCP smoke: save until clean",
        }));
        if (result.isError) {
          problems.push(`save failed: ${result.error?.code ?? ""} ${result.text}`.trim());
          return;
        }
        await sleep(1500);
        const after = await query(guarded({ code: script("discover") }));
        if (after.isError) throw new Error(`DBMOD read failed: ${after.text}`);
        details.rounds.push({ saved: result.receipt?.saved, dbmodAfterSave: result.receipt?.dbmodAfter, dbmodLater: after.data?.dbmod });
        if (after.data?.dbmod === 0) return;
      }
      problems.push("the drawing did not stay clean after three saves");
    });
  }

  // --- Connection and target drawing ------------------------------------
  await required("S1", "Connection and build (status)", async ({ problems, details }) => {
    const result = await callTool(
      deps.client,
      "civil3d_skills",
      // The full form: the run matches its instance by port, process and start time.
      { action: "status", view: "full" },
      deps.timeouts.callMs
    );
    const status = result.data;
    const instance = (status?.instances ?? []).find((item) => item.port === deps.port);
    details.serverCommit = status?.server?.commit;
    details.pluginCommit = instance?.pluginBuild?.commit;
    check(instance, `no instance on port ${deps.port}`, problems);
    if (!instance) return;
    state.instance = instance;
    state.pages = status.server?.resultFiles !== false && instance.features?.includes("resultPages") === true;
    state.compareSections = state.pages && instance.features.includes("sectionComparison");
    check(instance.authorized === true, "the plugin did not accept the server's token", problems);
    check(instance.tokenRequired === true, "the plugin runs requests without a token", problems);
    check(instance.operationInProgress !== true, "an operation is running in this instance", problems);
  });

  // A development run uses a server built from a branch next to the installed
  // plugin, so differing builds are a warning here, not a stop.
  await step(
    "S1b",
    "Plugin and server from the same build",
    async ({ problems, details, warnings }) => {
      details.pluginCommit = state.instance?.pluginBuild?.commit;
      check(state.instance?.buildMatchesServer === true, "plugin and server builds differ", problems);
      details.missingFeatures = ["roadMath", "drawingFile", "rejectWrite", "writeStatus", "resultPages",
        "sectionComparison", "compactTables", "queryParameters", "corridorCodes"]
        .filter(feature => !state.instance?.features?.includes(feature));
      if (details.missingFeatures.length) warnings.push("Missing for full coverage " + details.missingFeatures.join(", "));
      if (!state.pages) warnings.push("Stored-row checks unavailable, using inline samples");
    },
    { optional: true }
  );

  await required("S2", "Target drawing identified, empty and style choices verified", async ({ problems, details }) => {
    let result = await query({ code: script("discover") });
    // A Civil 3D that was just started answers its port while it is still
    // loading, and cannot start a command yet. This is a read whose script did
    // not run, so asking again is safe; nothing else in the run is repeated.
    const firstCommandUntil = now() + (deps.firstCommandWaitMs ?? 0);
    while (result.error?.code === "CIVIL3D.COMMAND_CONTEXT_TIMEOUT" && now() < firstCommandUntil) {
      details.waitedForFirstCommand = (details.waitedForFirstCommand ?? 0) + 1;
      if (details.waitedForFirstCommand === 1) log("Civil 3D is still loading or waits for a click; asking again until it runs the first command.");
      await sleep(5_000);
      result = await query({ code: script("discover") });
    }
    if (result.isError) throw new Error(`discover failed: ${result.text}`);
    const found = result.data;
    details.drawing = found?.databaseFilename;
    details.counts = found?.counts;
    details.styles = found?.styles;
    details.drawingUnits = found?.drawingUnits;
    if (!isFixturePath(found?.databaseFilename, deps.expectedPath)) {
      throw new StopRun(
        `The active drawing (${found?.databaseFilename}) is not this run's ${FIXTURE_PREFIX}*.dwg; nothing is written.`
      );
    }
    const counts = found.counts ?? {};
    if (counts.surfaces || counts.alignments || counts.corridors || counts.assemblies) {
      throw new StopRun("The fixture drawing already holds Civil 3D objects; use a fresh one.");
    }
    if (found.dbmod !== 0) {
      throw new StopRun(`The fixture drawing has unsaved changes (DBMOD ${found.dbmod}).`);
    }
    for (const key of ["alignmentStyle", "alignmentLabelSet", "profileStyle", "profileLabelSet", "profileViewStyle", "profileViewBandSet"]) {
      check(typeof found.styles?.[key] === "string", `the drawing has no ${key}`, problems);
    }
    state.units = found.drawingUnits;
    state.styles = found.styles ?? {};
    state.expectedDrawing = {
      databaseFilename: found.databaseFilename,
      fingerprintGuid: found.fingerprintGuid,
    };
    if (problems.length) return;

    // Cross-check independently read fixture names through the same recipe
    // an agent would use. Only the disposable fixture takes the first name.
    const requiredStyles = [
      ["alignment", state.styles.alignmentStyle], ["alignmentLabelSet", state.styles.alignmentLabelSet],
      ["profile", state.styles.profileStyle], ["profileLabelSet", state.styles.profileLabelSet],
      ["profileView", state.styles.profileViewStyle], ["profileViewBandSet", state.styles.profileViewBandSet],
    ];
    const inventory = await query(guarded({ skill: "road_design_readiness", params: { requiredStyles, limit: 1 } }));
    if (inventory.isError) throw new Error(`Style inventory failed: ${inventory.text}`);
    const data = inventory.data;
    const confirmed = requiredStyles.filter(([family]) => data?.groups?.[family]?.ready === true).length;
    details.styleCheck = { mode: data?.mode, confirmed, complete: data?.complete, dbmod: data?.dbmod };
    check(data?.success === true && data.mode === "project" && data.overallReady === true && confirmed === requiredStyles.length,
      "drawing style inventory did not confirm the six fixture choices", problems);
    check(data?.dbmod === 0, "DBMOD was not zero at the style check", problems);
  });

  const hasFeature = (name) => (state.instance?.features ?? []).includes(name);
  const writeStatus = async (idempotencyKey) => {
    const instanceId = state.instance.instanceId;
    if (!instanceId) throw new Error("Missing instance ID for write lookup");
    const reply = await callTool(deps.client, "civil3d_skills",
      { action: "status", view: "full", instanceId, idempotencyKey }, deps.timeouts.callMs);
    if (reply.isError) throw new Error("Write status failed " + reply.text);
    return reply.data?.instances?.find(i => i.instanceId === instanceId && i.port === deps.port)?.writeStatus;
  };
  const status = async () => {
    const result = await callTool(deps.client, "civil3d_skills", { action: "status", view: "full" }, deps.timeouts.callMs);
    return (result.data?.instances ?? []).find((item) => item.port === deps.port) ?? null;
  };

  // Cases of the newer abilities run when the plugin reports them; an older
  // plugin gets a warning instead.
  await step(
    "S3",
    "Open drawings listed in status",
    async ({ problems, details, warnings }) => {
      if (!hasFeature("openDrawings")) {
        warnings.push("the plugin does not report openDrawings; the drawing file and switch cases are skipped too");
        return;
      }
      // A fresh look: the status of S1 can come before the plugin's first
      // look at the drawings (seen live: openDrawings empty there). The read
      // of S2 ended with one, since the plugin looks after every operation.
      const instance = await status();
      details.activeDrawingKnown = instance?.activeDrawingKnown;
      const open = instance?.openDrawings ?? [];
      details.openDrawings = open;
      check(instance?.activeDrawingKnown === true, "the plugin has not looked at the open drawings yet", problems);
      const fixture = open.find((item) => samePath(item.databaseFilename, state.expectedDrawing.databaseFilename));
      check(fixture?.isActive === true, "status does not list the fixture as the active open drawing", problems);
      check(open.filter((item) => item.isActive).length === 1, "status does not mark exactly one open drawing active", problems);
    },
    { optional: true }
  );

  // --- Fixture -------------------------------------------------------------
  await required("F1", "Ground surface (create_tin_surface)", async ({ problems, details, warnings }) => {
    const points = surfacePoints();
    const result = await execute(guarded({
      ...fixtureSwitches,
      skill: "create_tin_surface",
      params: { surfaceName: NAMES.surface, points, description: "MCP live smoke test" },
      description: "MCP smoke: ground surface",
    }));
    if (!expectWrite(result, problems, { saved: true, warnings })) return;
    state.handles.surface = result.data?.handle;
    details.handle = state.handles.surface;
    details.pointCount = result.data?.pointCount;
    check(details.pointCount === points.length, "Ground TIN point count", problems);
    details.added = result.receipt?.changes?.added?.byType;
    check(typeof state.handles.surface === "string", "no surface handle in the result", problems);
  });

  if (deps.earthwork) await buildEarthwork({
    state, required, points: surfacePoints(),
    read: (skill, params) => readControl(false, skill, params),
    write: async (skill, params, label, { problems, warnings, details }) => {
      const before = fileStamp();
      try {
        const result = await execute(guarded({ ...fixtureSwitches, skill, params, description: "MCP smoke: " + label }));
        if (expectWrite(result, problems, { saved: true, warnings })) return result.data;
      } finally {
        details.fileStampChanged = changed(before, fileStamp());
      }
    },
  });

  await required("F2", "Centerline polyline (create_polyline)", async ({ problems, warnings }) => {
    const result = await execute(guarded({
      ...fixtureSwitches,
      skill: "create_polyline",
      params: { vertices: centerlineVertices() },
      description: "MCP smoke: centerline polyline",
    }));
    if (!expectWrite(result, problems, { saved: true, warnings })) return;
    state.handles.polyline = result.data?.handle;
    check(typeof state.handles.polyline === "string", "no polyline handle in the result", problems);
  });

  await required("F3", "Alignment from the polyline (create_alignment_from_polyline)", async ({ problems, details, warnings }) => {
    const result = await execute(guarded({
      ...fixtureSwitches,
      skill: "create_alignment_from_polyline",
      params: {
        sourceHandle: state.handles.polyline,
        alignmentName: NAMES.alignment,
        alignmentStyleName: state.styles.alignmentStyle,
        alignmentLabelSetName: state.styles.alignmentLabelSet,
      },
      description: "MCP smoke: alignment",
    }));
    if (!expectWrite(result, problems, { saved: true, warnings })) return;
    state.handles.alignment = result.data?.handle;
    state.alignment = result.data;
    details.length = result.data?.length;
    details.entityCount = result.data?.entityCount;
    details.sourcePreserved = result.data?.sourcePreserved;
    details.styleMatched = result.data?.style === state.styles.alignmentStyle;
    check(details.styleMatched, "alignment style differs from the selected drawing style", problems);
    check(details.sourcePreserved && result.data?.sourceHandle === state.handles.polyline,
      "source polyline was not confirmed", problems);
    check(result.data?.entityCount === 3, `the alignment has ${result.data?.entityCount} elements, not 3`, problems);
  });

  await required("F4", "Ground profile and profile view (create_surface_profile_view)", async ({ problems, details, warnings }) => {
    const result = await execute(guarded({
      ...fixtureSwitches,
      skill: "create_surface_profile_view",
      params: {
        alignmentHandle: state.handles.alignment,
        surfaceHandle: state.handles.surface,
        profileName: NAMES.groundProfile,
        profileViewName: NAMES.profileView,
        insertionX: 1000,
        insertionY: 2300,
        profileStyleName: state.styles.profileStyle,
        profileViewStyleName: state.styles.profileViewStyle,
        profileLabelSetName: state.styles.profileLabelSet,
        bandSetStyleName: state.styles.profileViewBandSet,
      },
      description: "MCP smoke: ground profile",
    }));
    if (!expectWrite(result, problems, { saved: true, warnings })) return;
    details.added = result.receipt?.changes?.added?.byType;
    details.stylesMatched = result.data?.profile?.style === state.styles.profileStyle &&
      result.data?.profileView?.style === state.styles.profileViewStyle;
    check(details.stylesMatched, "profile or profile view style differs from the selected drawing styles", problems);
  });

  await required("F5", "Design profile (create_design_profile_from_pvis)", async ({ problems, warnings }) => {
    const result = await execute(guarded({
      ...fixtureSwitches,
      skill: "create_design_profile_from_pvis",
      params: {
        alignmentHandle: state.handles.alignment,
        profileName: NAMES.designProfile,
        profileStyleName: state.styles.profileStyle,
        profileLabelSetName: state.styles.profileLabelSet,
        pviData: designPvis(state.alignment.startStation, state.alignment.endStation),
      },
      description: "MCP smoke: design profile",
    }));
    if (!expectWrite(result, problems, { saved: true, warnings })) return;
    state.handles.designProfile = result.data?.handle;
    check(typeof state.handles.designProfile === "string", "no profile handle in the result", problems);
  });

  await required("F6", "Sample lines every 20 units (create_sample_lines)", async ({ problems, details, warnings }) => {
    const result = await execute(guarded({
      ...fixtureSwitches,
      skill: "create_sample_lines",
      params: {
        alignmentHandle: state.handles.alignment,
        groupName: NAMES.sampleLineGroup,
        leftWidth: 30,
        rightWidth: 30,
        interval: 20,
        sampledSources: [[state.handles.surface, state.styles.sectionStyle ?? ""]],
      },
      description: "MCP smoke: sample lines",
    }));
    if (!expectWrite(result, problems, { saved: true, warnings })) return;
    details.created = result.data?.createdCount ?? result.data?.created?.length;
    state.handles.lineGroup = result.data?.group?.handle;
    state.sampleCount = details.created;
  });

  await step(
    "F7",
    "Assembly and corridor (BasicLane, rebuilt)",
    async ({ problems, details, warnings }) => {
      const result = await execute(guarded({
        ...fixtureSwitches,
        code: script("create_corridor", {
          alignmentHandle: state.handles.alignment,
          profileHandle: state.handles.designProfile,
          assemblyName: NAMES.assembly,
          corridorName: NAMES.corridor,
          assemblyX: 900,
          assemblyY: 2150,
        }),
        description: "MCP smoke: corridor",
      }));
      if (!expectWrite(result, problems, { saved: true, warnings })) return;
      state.corridor = true;
      state.handles.corridor = result.data?.corridorHandle;
      state.handles.assembly = result.data?.assemblyHandle;
      state.stockLanes = !result.data?.subassemblyWarning && result.data?.subassemblies?.length === 2;
      details.subassemblies = result.data?.subassemblies;
      details.subassemblyWarning = result.data?.subassemblyWarning;
      details.outOfDate = result.data?.outOfDate;
      details.added = result.receipt?.changes?.added?.byType;
      if (result.data?.subassemblyWarning) {
        problems.push(`no stock subassembly: ${result.data.subassemblyWarning}`);
      } else check(state.stockLanes, "Expected two stock lanes for the crossfall controls", problems);
    },
    { optional: true }
  );

  // --- Reading -------------------------------------------------------------
  async function readRecipe(id, title, skill, params, verify) {
    await step(id, title, async ({ problems, details }) => {
      const result = await query(guarded({ skill, params }));
      if (result.isError) {
        problems.push(`error ${result.error?.code ?? ""}: ${result.text}`.trim());
        return;
      }
      if (result.data && typeof result.data === "object" && "error" in result.data && result.data.error) {
        problems.push(`the recipe reported: ${result.data.error}`);
        return;
      }
      verify(result.data, problems, details);
    });
  }

  await readRecipe("R1", "Drawing info (drawing_info)", "drawing_info", {}, (data, problems) => {
    check(data && typeof data === "object", "empty reply", problems);
  });
  await readRecipe("R2", "Alignments (list_alignments)", "list_alignments", {}, (data, problems) => {
    check(data?.alignments?.some((item) => item.name === NAMES.alignment), "the alignment is not listed", problems);
  });
  await readRecipe("R3", "Surfaces (list_surfaces)", "list_surfaces", {}, (data, problems) => {
    check(JSON.stringify(data).includes(NAMES.surface), "the surface is not listed", problems);
  });
  await readRecipe("R4", "Profiles (list_profiles)", "list_profiles", { alignmentName: NAMES.alignment }, (data, problems) => {
    const text = JSON.stringify(data);
    check(text.includes(NAMES.groundProfile), "the ground profile is not listed", problems);
    check(text.includes(NAMES.designProfile), "the design profile is not listed", problems);
  });
  await readRecipe("R5", "Last sample line by group handle (section_inventory)", "section_inventory", {
    alignmentHandle: state.handles.alignment, groupHandle: state.handles.lineGroup,
    lineOffset: state.sampleCount - 1, limit: 1,
  }, (data, problems, details) => {
    details.total = data?.total;
    const last = data?.sampleLines?.[0];
    check(data?.total >= 10 && data.total === state.sampleCount && data.groupTotal === 1 &&
      data.groups?.[0]?.handle === state.handles.lineGroup && data.returned === 1 && data.nextLineOffset == null &&
      last?.groupHandle === state.handles.lineGroup && last.alignmentHandle === state.handles.alignment &&
      typeof last.stationKey === "string" && last.stationKey.length && Number.isFinite(Number(last.stationKey)) && last.sectionCount > 0,
      "wrong group, sample count, last station or missing ground section", problems);
  });
  const probe = { x: 1200, y: 2030 };
  await readRecipe("R6", "Ground elevation at a point (surface_elevation)", "surface_elevation", { surfaceName: NAMES.surface, ...probe }, (data, problems, details) => {
    const expected = groundElevation(probe.x, probe.y);
    details.elevation = data?.elevation;
    details.expected = expected;
    check(Math.abs((data?.elevation ?? NaN) - expected) < 0.001, `elevation ${data?.elevation}, expected ${expected}`, problems);
  });
  await readRecipe("R7", "Design elevation at the start (profile_elevation_at_station)", "profile_elevation_at_station", {
    alignmentName: NAMES.alignment,
    profileName: NAMES.designProfile,
    station: state.alignment?.startStation ?? 0,
  }, (data, problems, details) => {
    details.elevation = data?.elevation;
    check(Math.abs((data?.elevation ?? NaN) - 100.8) < 0.001, `elevation ${data?.elevation}, expected 100.8`, problems);
  });
  const [first, second] = centerlineVertices();
  await readRecipe("R8", "Station and offset of a vertex (station_offset)", "station_offset", {
    alignmentName: NAMES.alignment,
    x: second[0],
    y: second[1],
  }, (data, problems, details) => {
    const expected = (state.alignment?.startStation ?? 0) + Math.hypot(second[0] - first[0], second[1] - first[1]);
    details.station = data?.station;
    details.offset = data?.offset;
    check(Math.abs((data?.station ?? NaN) - expected) < 0.01, `station ${data?.station}, expected ${round3(expected)}`, problems);
    check(Math.abs(data?.offset ?? NaN) < 0.01, `offset ${data?.offset}, expected 0`, problems);
  });
  if (state.corridor) {
    await readRecipe("R9", "Corridor (corridor_summary)", "corridor_summary", { corridorName: NAMES.corridor }, (data, problems, details) => {
      const text = JSON.stringify(data);
      details.outOfDate = data?.corridors?.find(c => c.handle === state.handles.corridor)?.isOutOfDate;
      details.summary = text.length > 400 ? `${text.slice(0, 400)}...` : text;
      check(text.includes(NAMES.corridor), "the corridor is not listed", problems);
    });
  }

  async function readControl(saved, skill, params) {
    const result = await query(guarded({ skill, params, ...(saved ? { drawingFile: state.backupPath } : {}) }));
    // surface_volume has named measurements and no success field.
    if (result.isError || result.data?.error || (skill !== "surface_volume" && result.data?.success !== true))
      throw new Error(skill + " failed " + (result.data?.error ?? result.text.slice(0, 400)));
    if (saved && !samePath(result.drawingFile?.path, state.backupPath))
      throw new Error(skill + " did not report the expected backup");
    return result.data;
  }

  async function checkEarthwork(saved) {
    await required(saved ? "D5" : "V5", "Whole and bounded volumes (" + (saved ? "saved" : "active") + ")", async ({ details }) => {
      await inspectEarthwork({ state, read: (skill, params) => readControl(saved, skill, params), details });
      const result = await query(guarded({ code: script("discover") }));
      if (result.isError || result.data?.dbmod !== 0 || result.data.counts?.surfaces !== 3 ||
          !samePath(result.data.databaseFilename, state.expectedDrawing.databaseFilename))
        throw new StopRun("Could not confirm a clean active fixture with three surfaces after the volume reads");
    });
  }

  async function checkRoad(saved, inspect = inspectRoad) {
    if (!hasFeature("roadMath") || !state.alignment || stopReason) return;
    await inspect({
      state, step, saved, samePath, ground: groundElevation, vertices: centerlineVertices(),
      pvis: designPvis(state.alignment.startStation, state.alignment.endStation),
      read: (skill, params) => readControl(saved, skill, params),
      page: async (resultRef, slice, limit) => {
        const result = await callTool(deps.client, "civil3d_skills",
          { action: "result", resultRef, slice, limit }, deps.timeouts.callMs);
        if (result.isError) throw new Error("Snapshot page failed " + result.text);
        return result.data;
      },
    });
  }
  await checkRoad(false);

  await settle("W0", "Saved and still clean before the write cases");
  if (deps.earthwork) await checkEarthwork(false);

  if (hasFeature("rejectWrite")) {
    await required("W0a", "Invalid profile refused before commit and save", async ({ problems, details }) => {
      const profileName = NAMES.designProfile + "_Rejected";
      const idempotencyKey = "smoke-rejection-" + startedAt;
      const path = state.expectedDrawing.databaseFilename;
      const before = deps.fileStamp(path);
      const result = await execute(guarded({
        ...writeSwitches, idempotencyKey, skill: "create_design_profile_from_pvis",
        params: {
          alignmentHandle: state.handles.alignment, profileName, profileStyleName: state.styles.profileStyle,
          profileLabelSetName: state.styles.profileLabelSet, pviData: [[state.alignment.startStation, 100, 0]],
        },
        description: "MCP smoke: reject a single PVI",
      }));
      const receipt = result.receipt;
      Object.assign(details, { code: result.error?.code, committed: receipt?.committed, saved: receipt?.saved,
        dbmod: receipt?.dbmodAfter, sameFileStamp: before === deps.fileStamp(path) });
      check(result.isError && result.error?.code === "CIVIL3D.WRITE_REJECTED" &&
        result.error.outcome === "reported_error", "Expected a recipe-level refusal", problems);
      check(receipt?.committed === false && receipt.saved === false && receipt.changes?.rolledBack === true,
        "Expected an explicit rollback receipt without commit or save", problems);
      check(details.dbmod === 0 && details.sameFileStamp, "A rejected write changed the drawing or the saved file", problems);
      if (problems.length) return;
      const after = await query(guarded({ skill: "list_profiles", params: { alignmentName: NAMES.alignment } }));
      check(!after.isError && after.data?.profiles?.length === 2 && !after.data.truncated &&
        !JSON.stringify(after.data.profiles).includes(profileName), "Unexpected profile after refusal", problems);
      if (hasFeature("writeStatus")) {
        details.key = (await writeStatus(idempotencyKey))?.state;
        check(details.key === "notRetained", "A rejected write kept its reservation", problems);
      }
    });
  }

  // R12 supplies the independently identified baseline on a stock lane.
  if (state.baseline && hasFeature("roadMath") && hasFeature("rejectWrite")) {
    await required("W0b", "Recheck the crossing plan and refuse changed inputs", async ({ problems, details, warnings }) => {
      const { corridor, lineGroup } = state.handles;
      check(corridor && lineGroup && state.baseline, "Missing corridor, group or baseline identity", problems);
      if (problems.length) return;
      const path = state.expectedDrawing.databaseFilename;
      const stamp = deps.fileStamp(path);
      async function plan(label, overrides = {}) {
        const reply = await execute(guarded({
          skill: "add_sample_line_stations_to_corridor", preview: true, requireClean: true,
          params: { corridorHandle: corridor, sampleLineGroupHandle: lineGroup, baselineGuid: state.baseline,
            planOnly: true, planLimit: 2, ...overrides },
          description: "MCP smoke: crossing plan " + label,
        }));
        const r = reply.receipt;
        check(r?.preview === true && r.committed === false && r.saved === false &&
          r.changes?.rolledBack === true && r.dbmodAfter === 0 && stamp === deps.fileStamp(path),
          label + " did not leave the preview drawing clean and unsaved", problems);
        return reply;
      }
      const { data, isError } = await plan("first");
      Object.assign(details, { crossings: data?.stationPlanCount, planned: data?.stationsPlanned,
        projections: data?.failedProjections, key: data?.planKeyStatus });
      check(!isError && data?.planOnly === true && data.stationsAdded === 0 && data.rebuilt === false &&
        data.stationPlanCount >= 10 && data.nextPlanOffset === 2 &&
        data.stationPlan?.length === 2 && data.stationPlan.every(row => row.baselineGuid === state.baseline) &&
        data.source?.sampleLineGroupHandle === lineGroup && data.target?.corridorHandle === corridor,
        "Missing sample crossings or wrong plan identities", problems);
      if (problems.length) return;
      if (data.planKeyStatus === "incomplete" && !data.planKey && data.failedProjections > 0) {
        warnings.push("Some projected vertices are unavailable. No reusable crossing key issued.");
      } else {
        check(data.planKeyStatus === "captured" && /^[a-f0-9]{64}$/i.test(data.planKey), "No crossing plan key", problems);
        if (problems.length) return;
        const next = await plan("second", { expectedPlanKey: data.planKey, planOffset: 2 });
        check(!next.isError && next.data?.planKeyStatus === "same" && next.data.planKey === data.planKey &&
          next.data.stationPlan?.length === 2 && next.data.stationPlan[0].stationKey !== data.stationPlan[0].stationKey,
          "The same plan failed to verify on the next page", problems);
      }
      if (problems.length) return;
      const changed = await plan("changed", { expectedPlanKey: data.planKey ?? "0".repeat(64), descriptionPrefix: "Changed " });
      check(changed.isError && changed.error?.code === "CIVIL3D.WRITE_REJECTED", "Accepted a changed crossing plan", problems);
    });
  }

  // --- Writing -------------------------------------------------------------
  const probeValues = (line, marker, fail) => ({
    alignmentHandle: state.handles.alignment,
    marker,
    ...line,
    failAfterChange: fail,
  });
  const readProbe = async (line) => {
    const result = await query(guarded({
      code: script("probe_read", { alignmentHandle: state.handles.alignment, ...line }),
    }));
    if (result.isError) throw new Error(`readback failed: ${result.text}`);
    return result.data;
  };

  await required("W1", "Preview: nothing stays, the drawing stays clean", async ({ problems, details }) => {
    const result = await execute(guarded({
      ...writeSwitches,
      backup: true,
      preview: true,
      code: script("probe_write", probeValues(PROBE_LINE, "smoke-preview", false)),
      description: "MCP smoke: preview",
    }));
    if (result.isError) {
      problems.push(`error ${result.error?.code ?? ""}: ${result.text}`.trim());
      return;
    }
    const receipt = result.receipt ?? {};
    const changes = receipt.changes ?? {};
    details.changes = { added: changes.added?.byType, modified: changes.modified?.byType, rolledBack: changes.rolledBack };
    check(receipt.preview === true, "receipt.preview is not true", problems);
    check(receipt.committed === false, "receipt.committed is not false", problems);
    check(receipt.saved !== true, "a preview saved the drawing", problems);
    check(!receipt.backupPath, "a preview made a backup", problems);
    check(changes.rolledBack === true, "changes.rolledBack is not true", problems);
    check(changes.added?.byType?.Line === 1, "the preview does not list the one new line", problems);
    check((changes.modified?.count ?? 0) >= 1, "the preview does not list the changed alignment", problems);
    check(receipt.dbmodAfter === 0, `dbmodAfter is ${receipt.dbmodAfter}, not 0`, problems);
    const after = await readProbe(PROBE_LINE);
    details.after = after;
    check(after.lines === 0, `${after.lines} probe lines stayed in the drawing`, problems);
    check(after.description !== "smoke-preview", "the alignment description stayed changed", problems);
    check(after.dbmod === 0, `DBMOD is ${after.dbmod} after the preview`, problems);
  });

  await required("W2", "Real write with save and backup", async ({ problems, details }) => {
    state.marker = `smoke-${new Date(startedAt).toISOString().slice(0, 19).replace(/[:T]/g, "-")}`;
    const result = await execute(guarded({
      ...writeSwitches,
      backup: true,
      code: script("probe_write", probeValues(PROBE_LINE, state.marker, false)),
      description: "MCP smoke: real write",
    }));
    if (!expectWrite(result, problems, { saved: true })) return;
    const receipt = result.receipt ?? {};
    const changes = receipt.changes ?? {};
    details.backupPath = receipt.backupPath;
    state.backupPath = receipt.backupPath;
    details.saveSettle = receipt.saveSettle;
    details.changes = { added: changes.added?.byType, modified: changes.modified?.byType };
    check(typeof receipt.backupPath === "string" && deps.fileExists(receipt.backupPath), "the backup copy is missing", problems);
    check(changes.added?.byType?.Line === 1, "the receipt does not list the one new line", problems);
    check(
      (changes.added?.items ?? []).some((item) => item.handle === result.data?.lineHandle),
      "the receipt does not name the new line's handle",
      problems
    );
    check((changes.modified?.byType?.Alignment ?? 0) >= 1, "the receipt does not list the changed alignment", problems);
    const after = await readProbe(PROBE_LINE);
    details.after = after;
    state.dbmodAfterSavedWrite = after.dbmod;
    check(after.lines === 1, `${after.lines} probe lines, expected 1`, problems);
    check(after.description === state.marker, "the alignment description was not kept", problems);
  });

  // The alignment has a profile view, profiles, sample lines and a corridor
  // hanging on it. Civil 3D updates those after the command, so the drawing
  // can be modified again right after the save (seen live). Reported apart,
  // as a warning: it is Civil 3D behaviour a caller has to live with.
  await step(
    "W2b",
    "Still clean right after a saved write to an object with dependents",
    async ({ problems, details }) => {
      details.dbmod = state.dbmodAfterSavedWrite;
      check(
        state.dbmodAfterSavedWrite === 0,
        "Civil 3D marked the drawing modified again right after the save (dependent objects updated after the command)",
        problems
      );
    },
    { optional: true }
  );
  await settle("W2c", "Saved and still clean before the next requireClean write");

  // The backup of W2 was copied before its write, so it has no probe line:
  // a read that finds none there and one in the active drawing read the file.
  if (hasFeature("drawingFile") && state.backupPath) {
    await step("D1", "Read the backup file without opening it (drawingFile)", async ({ problems, details }) => {
      const result = await query(guarded({
        drawingFile: state.backupPath,
        code: script("probe_read", { alignmentHandle: state.handles.alignment, ...PROBE_LINE }),
      }));
      if (result.isError) {
        problems.push(`error ${result.error?.code ?? ""}: ${result.text}`.trim());
        return;
      }
      details.file = result.drawingFile;
      details.read = { lines: result.data?.lines, databaseFilename: result.data?.databaseFilename };
      check(samePath(result.drawingFile?.path, state.backupPath), "the reply does not name the backup file", problems);
      check(result.drawingFile?.openInThisCivil === false, "the reply does not say that the file is not open", problems);
      check(samePath(result.data?.databaseFilename, state.backupPath), "the script's Database is not the backup file", problems);
      check(result.data?.lines === 0, `${result.data?.lines} probe lines in the backup, expected 0 (copied before the write)`, problems);
      check(result.data?.description !== state.marker, "the backup holds the description of the later write", problems);
      const info = await query(guarded({ drawingFile: state.backupPath, skill: "drawing_info" }));
      if (info.isError) throw new Error(`drawing_info on the file failed: ${info.text}`);
      details.info = info.data?.drawing;
      check(info.data?.drawing?.source === "saved file (drawingFile)", "drawing_info does not say it read the file", problems);
      check(info.data?.objectCounts?.alignments === 1, "drawing_info finds no alignment in the backup", problems);
      const active = await readProbe(PROBE_LINE);
      details.active = active;
      check(active.lines === 1 && active.dbmod === 0, "the active drawing is not as before the file read", problems);
    });
    await checkRoad(true);
    if (deps.earthwork) await checkEarthwork(true);
  }

  await step("W3", "Failing script: rolled back, the drawing stays clean", async ({ problems, details }) => {
    const result = await execute(guarded({
      ...writeSwitches,
      code: script("probe_write", probeValues(PROBE_LINE, "smoke-failed", true)),
      description: "MCP smoke: planned failure",
    }));
    details.code = result.error?.code;
    details.outcome = result.error?.outcome;
    details.changes = result.receipt?.changes;
    check(result.isError, "the failing script was reported as success", problems);
    check(result.error?.outcome === "reported_error", `outcome ${result.error?.outcome}, expected reported_error`, problems);
    check(result.receipt?.committed !== true, "the failed write was committed", problems);
    check(result.receipt?.changes?.rolledBack === true, "changes.rolledBack is not true", problems);
    const after = await readProbe(PROBE_LINE);
    details.after = after;
    check(after.lines === 1, `${after.lines} probe lines, expected 1`, problems);
    check(after.description === state.marker, "the alignment description changed", problems);
    check(after.dbmod === 0, `DBMOD is ${after.dbmod} after the failed script`, problems);
  });

  await required("W4", "Write without save: the drawing becomes modified", async ({ problems, details }) => {
    const result = await execute(guarded({
      requireClean: true,
      code: script("probe_write", probeValues(DIRTY_LINE, state.marker, false)),
      description: "MCP smoke: write without save",
    }));
    if (!expectWrite(result, problems, { saved: false })) return;
    details.dbmodAfter = result.receipt?.dbmodAfter;
    check(result.receipt?.saved !== true, "the write saved without saveDrawing", problems);
    check((result.receipt?.dbmodAfter ?? 0) !== 0, "DBMOD stayed 0 after an unsaved write", problems);
  });

  await step("W5", "requireClean refuses a modified drawing", async ({ problems, details }) => {
    const result = await execute(guarded({
      ...writeSwitches,
      code: script("save_only"),
      description: "MCP smoke: refusal expected",
    }));
    details.code = result.error?.code;
    details.outcome = result.error?.outcome;
    check(result.error?.code === "CIVIL3D.DRAWING_NOT_CLEAN", `code ${result.error?.code}, expected CIVIL3D.DRAWING_NOT_CLEAN`, problems);
    check(result.error?.outcome === "not_started", `outcome ${result.error?.outcome}, expected not_started`, problems);
  });

  const idempotencyKey = `mcp-smoke-${startedAt}`;
  await required("W6", "Save: the drawing is clean again", async ({ problems, details }) => {
    const result = await execute(guarded({
      requireClean: false,
      saveDrawing: true,
      idempotencyKey,
      code: script("save_only"),
      description: "MCP smoke: save",
    }));
    if (!expectWrite(result, problems, { saved: true })) return;
    details.changes = result.receipt?.changes?.added?.count ?? 0;
    state.saveWriteId = result.receipt?.writeId;
  });

  if (hasFeature("writeStatus")) {
    await required("W6a", "Write status agrees with the save receipt", async ({ problems, details }) => {
      const stored = await writeStatus(idempotencyKey);
      Object.assign(details, { state: stored?.state, saved: stored?.saved, hadError: stored?.hadError });
      check(stored?.state === "committed" && stored.committed === true && stored.saved === true &&
        stored.saveRequested === true && stored.hadError === false, "Missing or inconsistent retained save outcome", problems);
      check(Boolean(state.saveWriteId) && state.saveWriteId === stored?.writeId,
        "Status and receipt refer to different writes", problems);
      const fingerprint = value => value?.replace(/[{}]/g, "").toLowerCase();
      check(samePath(stored?.drawing?.databaseFilename, state.expectedDrawing.databaseFilename) &&
        fingerprint(stored?.drawing?.fingerprintGuid) === fingerprint(state.expectedDrawing.fingerprintGuid),
        "Write status identified a different drawing", problems);
    });
  }

  await step("W7", "Same idempotency key again: not run", async ({ problems, details }) => {
    const result = await execute(guarded({
      requireClean: false,
      saveDrawing: true,
      idempotencyKey,
      code: script("save_only"),
      description: "MCP smoke: save",
    }));
    details.code = result.error?.code;
    check(result.error?.code === "CIVIL3D.IDEMPOTENCY_COMPLETED", `code ${result.error?.code}, expected CIVIL3D.IDEMPOTENCY_COMPLETED`, problems);
    check(result.error?.outcome === "not_started", `outcome ${result.error?.outcome}, expected not_started`, problems);
  });

  if (state.corridor) {
    await settle("W7b", "Saved and still clean before the corridor rebuild");
    await required("W8", "Corridor rebuild with save", async ({ problems, details }) => {
      const result = await execute(guarded({
        ...writeSwitches,
        code: script("rebuild_corridor", { corridorHandle: state.handles.corridor }),
        description: "MCP smoke: corridor rebuild",
      }));
      if (!expectWrite(result, problems, { saved: true })) return;
      details.modified = result.receipt?.changes?.modified?.byType;
      details.outOfDate = result.data?.outOfDate;
      check(result.data?.success === true && details.outOfDate === false, "Rebuild did not report a current corridor", problems);
    });
  }

  if (state.corridor) await settle("W9", "Saved and still clean after the corridor rebuild");

  if (state.corridor && state.stockLanes && hasFeature("corridorCodes")) await checkRoad(false, inspectBuiltLanes);

  // A 3D polyline brings parts the drawing makes by itself (vertices, an end
  // marker). A field test saw a preview of such polylines reported as not
  // rolled back although they were gone, which left the drawing modified.
  await step("W10", "Preview of a layer and 3D polylines: nothing stays, the drawing stays clean", async ({ problems, details }) => {
    const result = await execute(guarded({
      ...writeSwitches,
      preview: true,
      code: script("preview_polylines", PREVIEW_POLYLINES),
      description: "MCP smoke: preview of 3D polylines",
    }));
    if (result.isError) {
      problems.push(`error ${result.error?.code ?? ""}: ${result.text}`.trim());
      return;
    }
    const receipt = result.receipt ?? {};
    const changes = receipt.changes ?? {};
    details.changes = {
      added: changes.added?.byType,
      rolledBack: changes.rolledBack,
      leftAfterPreview: changes.leftAfterPreview,
      leftTypes: changes.leftTypes,
    };
    check(result.data?.success === true, `the script reported: ${result.data?.error ?? "success false"}`, problems);
    check(receipt.committed === false, "receipt.committed is not false", problems);
    check(changes.rolledBack === true, `changes.rolledBack is not true (left: ${JSON.stringify(changes.leftTypes ?? changes.leftAfterPreview)})`, problems);
    check(changes.added?.byType?.Polyline3d === PREVIEW_POLYLINES.polylineCount, "the preview does not list the new 3D polylines", problems);
    check(receipt.dbmodAfter === 0, `dbmodAfter is ${receipt.dbmodAfter}, not 0`, problems);
    const after = await query(guarded({
      code: script("preview_polylines_read", { layerName: PREVIEW_POLYLINES.layerName }),
    }));
    if (after.isError) throw new Error(`readback failed: ${after.text}`);
    details.after = after.data;
    check(after.data?.layerExists === false, "the preview layer stayed in the drawing", problems);
    check(after.data?.polylines === 0, `${after.data?.polylines} 3D polylines stayed in the drawing`, problems);
    check(after.data?.dbmod === 0, `DBMOD is ${after.data?.dbmod} after the preview`, problems);
  });

  // --- Guards ----------------------------------------------------------------
  await step("G1", "Wrong target drawing: nothing runs", async ({ problems, details }) => {
    const wrong = {
      databaseFilename: state.expectedDrawing.databaseFilename.replace(/\.dwg$/i, "_masik.dwg"),
      fingerprintGuid: state.expectedDrawing.fingerprintGuid,
    };
    const result = await query({ expectedDrawing: wrong, code: "return 1;" });
    details.code = result.error?.code;
    check(result.error?.code === "CIVIL3D.DRAWING_MISMATCH", `code ${result.error?.code}, expected CIVIL3D.DRAWING_MISMATCH`, problems);
    check(result.error?.outcome === "not_started", `outcome ${result.error?.outcome}, expected not_started`, problems);
  });

  if (deps.wrongTokenClient) {
    await step("G2", "Wrong session token: nothing runs", async ({ problems, details }) => {
      const result = await query(guarded({ code: "return 1;" }), deps.wrongTokenClient);
      details.code = result.error?.code;
      check(result.error?.code === "CIVIL3D.UNAUTHORIZED", `code ${result.error?.code}, expected CIVIL3D.UNAUTHORIZED`, problems);
      check(result.error?.outcome === "not_started", `outcome ${result.error?.outcome}, expected not_started`, problems);
    });
  }

  // DBMOD belongs to a particular drawing at a particular point in time.
  // Keep the original reading before the counts for older report readers.
  const validDbmod = value => Number.isInteger(value) && value >= 0;
  function inventoryMarks(found) {
    const marks = { entry: found?.dbmodAtEntry, beforeCounts: found?.dbmod, afterInventory: found?.dbmodAfterInventory };
    if (!Object.values(marks).every(validDbmod)) throw new Error("Missing DBMOD during the fixture inventory");
    return marks;
  }

  let beforeSwitchCounts;
  await required("E1", "Final state", async ({ problems, details }) => {
    const result = await query(guarded({ code: script("discover") }));
    if (result.isError) throw new Error(`final read failed: ${result.text}`);
    const found = result.data;
    beforeSwitchCounts = details.counts = found?.counts;
    details.dbmodTrace = inventoryMarks(found);
    check(Object.values(details.dbmodTrace).every(value => value === 0), "Nonzero DBMOD during the final inventory", problems);
    check(samePath(found?.databaseFilename, state.expectedDrawing.databaseFilename) &&
      found.fingerprintGuid === state.expectedDrawing.fingerprintGuid, "the active drawing changed", problems);
    check(found?.counts?.surfaces === (deps.earthwork ? 3 : 1) && found?.counts?.alignments === 1, "surface or alignment count is off", problems);
    check(found?.counts?.corridors === (state.corridor ? 1 : 0), "corridor count is off", problems);
  });

  // --- Switching drawings (last: it changes the active drawing) ------------
  if (hasFeature("drawingSwitch") && state.backupPath) {
    const switchTo = (filePath, expectedDrawing, description) =>
      execute({ expectedDrawing, skill: "switch_drawing", params: { filePath }, description });
    // A status request reads the plugin's snapshot without running a drawing
    // command. It may have been refreshed since activation. Never attribute a
    // cached reading to the fixture just because a copy shares its fingerprint.
    async function fixtureMark(warnings, phase) {
      const current = await status();
      if (state.instance.instanceId && current?.instanceId !== state.instance.instanceId)
        throw new StopRun("Cannot confirm the original Civil instance while checking the fixture");
      const active = current?.activeDrawing;
      if (!state.instance.instanceId || current?.activeDrawingKnown !== true || !active ||
          !samePath(active.databaseFilename, state.expectedDrawing.databaseFilename) ||
          !active.fingerprintGuid || active.fingerprintGuid !== state.expectedDrawing.fingerprintGuid ||
          !validDbmod(active.dbmod)) {
        warnings.push(`No confirmed fixture DBMOD in status ${phase} the read. Using guarded inventory readings.`);
        return null;
      }
      return { dbmod: active.dbmod, observedAtUtc: active.observedAtUtc ?? null };
    }
    function checkSource(result, expected, problems) {
      // The command and its receipt belong to the source even on a successful switch.
      check(samePath(result.data?.callRanIn, expected.databaseFilename), "Wrong switch source", problems);
      const written = result.receipt?.drawing;
      check(!written || (samePath(written.databaseFilename, expected.databaseFilename) &&
        written.fingerprintGuid === expected.fingerprintGuid), "The receipt identifies another drawing", problems);
      check(result.receipt?.saved === false, "Expected saved=false for a switch", problems);
      const changes = result.receipt?.changes;
      check(["added", "modified", "erased"].every(key => changes?.[key]?.count === 0) &&
        changes?.complete === true, "Could not confirm an empty switch change list", problems);
    }
    async function fileEvidence(file) {
      const stamp = fileStamp(file);
      try { return { stamp, digest: await deps.fileDigest(file) }; }
      catch { return { stamp, digest: null }; }
    }
    let fixtureBefore, backupBefore;
    const switched = await step("X1", "Open the backup read-only (switch_drawing)", async ({ problems, details }) => {
      fixtureBefore = await fileEvidence(state.expectedDrawing.databaseFilename);
      backupBefore = await fileEvidence(state.backupPath);
      const result = await switchTo(state.backupPath, state.expectedDrawing, "MCP smoke: open the backup read-only");
      if (!expectWrite(result, problems, { saved: false })) return null;
      const report = result.receipt?.drawingSwitch ?? {};
      details.drawingSwitch = report;
      details.changes = result.receipt?.changes;
      checkSource(result, state.expectedDrawing, problems);
      check(report.done === true, `the switch was not done (${report.error ?? "no error"})`, problems);
      check(report.opened === true, "the backup was not opened", problems);
      check(samePath(report.activeDrawing?.databaseFilename, state.backupPath), "the backup is not the active drawing", problems);
      check(report.activeDrawing?.isReadOnly === true, "the backup was not opened read-only", problems);
      check(!!report.activeDrawing?.fingerprintGuid, "Missing backup fingerprint", problems);
      return { databaseFilename: report.activeDrawing?.databaseFilename, fingerprintGuid: report.activeDrawing?.fingerprintGuid };
    });
    if (switched) {
      await step("X2", "Status lists both drawings, the backup active", async ({ problems, details }) => {
        const instance = await status();
        const open = instance?.openDrawings ?? [];
        details.openDrawings = open;
        const backup = open.find((item) => samePath(item.databaseFilename, state.backupPath));
        const fixture = open.find((item) => samePath(item.databaseFilename, state.expectedDrawing.databaseFilename));
        check(backup?.isActive === true && backup?.isReadOnly === true, "the backup is not listed as active and read-only", problems);
        check(fixture && fixture.isActive === false, "the fixture is not listed as open in the background", problems);
        check(samePath(instance?.activeDrawing?.databaseFilename, state.backupPath), "activeDrawing is not the backup", problems);
      });
      await required("X3", "Back to the fixture (switch_drawing)", async ({ problems, details }) => {
        const result = await switchTo(state.expectedDrawing.databaseFilename, switched, "MCP smoke: back to the fixture");
        if (!expectWrite(result, problems, { saved: false })) return;
        const report = result.receipt?.drawingSwitch ?? {};
        details.drawingSwitch = report;
        checkSource(result, switched, problems);
        check(report.activeDrawing?.fingerprintGuid === state.expectedDrawing.fingerprintGuid,
          "The switch back reported the wrong fixture fingerprint", problems);
        check(report.done === true && report.opened === false, `the switch back did not finish (${report.error ?? "no error"})`, problems);
        check(samePath(report.activeDrawing?.databaseFilename, state.expectedDrawing.databaseFilename), "the fixture is not active again", problems);
      });
      await step("X4", "Check the fixture after it became active again", async ({ problems, warnings, details }) => {
        const inspect = async () => {
          const result = await query(guarded({ code: script("discover") }));
          if (result.isError) throw new Error(`read failed: ${result.text}`);
          const found = result.data;
          if (!samePath(found?.databaseFilename, state.expectedDrawing.databaseFilename) ||
              !found.fingerprintGuid || found.fingerprintGuid !== state.expectedDrawing.fingerprintGuid)
            throw new Error("The fixture identity changed after switching back");
          details.counts = found.counts;
          check(beforeSwitchCounts && Object.entries(beforeSwitchCounts).every(([k, v]) => found.counts?.[k] === v),
            "Fixture counts changed after switching back", problems);
          return inventoryMarks(found);
        };
        // One cached status on either side of the existing guarded read.
        // No extra write, activation, clean-up or request to save.
        const trace = {};
        details.dbmodTrace = trace;
        trace.beforeRead = await fixtureMark(warnings, "before");
        trace.initial = await inspect();
        details.dbmod = trace.initial.beforeCounts;
        trace.afterRead = await fixtureMark(warnings, "after");
        const samples = { beforeRead: trace.beforeRead?.dbmod, ...trace.initial, afterRead: trace.afterRead?.dbmod };
        const first = Object.keys(samples).find(key => samples[key] > 0);
        if (first) {
          trace.firstNonzero = first;
          details.waitMs = 1500;
          await sleep(details.waitMs);
          trace.later = await inspect();
          details.dbmodLater = trace.later.beforeCounts;
          warnings.push(`First nonzero DBMOD at ${first} (${samples[first]}). After ${details.waitMs} ms: ${details.dbmodLater} before counts. No save requested.`);
        }
        const fixtureAfter = await fileEvidence(state.expectedDrawing.databaseFilename);
        const backupAfter = await fileEvidence(state.backupPath);
        details.fileStampChanged = changed(fixtureBefore.stamp, fixtureAfter.stamp);
        details.backupStampChanged = changed(backupBefore.stamp, backupAfter.stamp);
        details.fileContentChanged = changed(fixtureBefore.digest, fixtureAfter.digest);
        details.backupContentChanged = changed(backupBefore.digest, backupAfter.digest);
        check(details.fileContentChanged !== true, "Fixture file content changed during switching", problems);
        check(details.backupContentChanged !== true, "Backup file content changed during switching", problems);
        if (details.fileContentChanged == null || details.backupContentChanged == null)
          warnings.push("Could not compare both DWG file digests");
        check(details.fileStampChanged !== true, "Fixture file metadata changed during switching", problems);
        check(details.backupStampChanged !== true, "Backup file metadata changed during switching", problems);
        if (details.fileStampChanged == null || details.backupStampChanged == null)
          warnings.push("Could not compare both DWG file stamps");
      });
    }
  }

  const counts = { pass: 0, warn: 0, fail: 0, skip: 0 };
  for (const item of steps) counts[item.status] += 1;
  return {
    schema: REPORT_SCHEMA,
    startedAtUtc: new Date(startedAt).toISOString(),
    durationMs: Math.round(now() - startedAt),
    drawing: state.expectedDrawing?.databaseFilename ?? null,
    port: deps.port,
    ok: counts.fail === 0 && counts.skip === 0 && !stopReason,
    stopped: stopReason,
    counts,
    roadChecks: roadCoverage(steps, deps.earthwork),
    steps,
  };
}

// ---------------------------------------------------------------------------
// Report

const STATUS_LABEL = { pass: "pass", warn: "warning", fail: "FAIL", skip: "skipped" };

export function renderMarkdown(report, extra = {}) {
  const lines = [];
  lines.push("# MCP live smoke test");
  lines.push("");
  lines.push(`- Result: **${report.ok ? "pass" : "FAIL"}** (${report.counts.pass} pass, ${report.counts.warn} warning, ${report.counts.fail} fail, ${report.counts.skip} skipped)`);
  if (report.roadChecks) lines.push(`- ${roadCoverageText(report.roadChecks)}`);
  if (report.stopped) lines.push(`- Stopped: ${report.stopped}`);
  lines.push(`- Drawing: \`${report.drawing ?? "-"}\``);
  lines.push(`- Port: ${report.port}; started: ${report.startedAtUtc}; duration: ${(report.durationMs / 1000).toFixed(1)} s`);
  for (const [key, value] of Object.entries(extra)) lines.push(`- ${key}: ${value}`);
  lines.push("");
  lines.push("| Case | What | Status | Time (s) | Notes |");
  lines.push("| --- | --- | --- | --- | --- |");
  for (const item of report.steps) {
    const note = (item.problems.length > 0 ? item.problems : item.warnings ?? []).join("; ").replace(/\|/g, "/").replace(/\r?\n/g, " ");
    const evidence = item.details?.writes?.at(-1);
    const outcome = evidence && item.status !== "pass"
      ? " [committed=" + (evidence.committed ?? "?") + ", saved=" + (evidence.saved ?? "?") +
        ", DBMOD " + (evidence.dbmodBefore ?? "?") + " → " + (evidence.dbmodAfter ?? "?") +
        ", added/modified/erased " + [evidence.added, evidence.modified, evidence.erased].map(n => n ?? "?").join("/") + "]"
      : "";
    const seconds = typeof item.ms === "number" ? (item.ms / 1000).toFixed(1) : "-";
    lines.push(`| ${item.id} | ${item.title} | ${STATUS_LABEL[item.status]} | ${seconds} | ${note}${outcome} |`);
  }
  lines.push("");
  return lines.join("\n");
}
