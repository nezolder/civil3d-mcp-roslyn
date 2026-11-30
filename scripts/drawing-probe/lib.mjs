// Drawing probe: a one-off live examination, not a test. It observes, on the
// generated drawing of the live smoke test and plain file copies of it, (1) how
// far Civil 3D data can be read from a DWG file in a side database, and whether
// catalog recipes give the same result there, and (2) what happens when a
// script opens, activates or closes another drawing from inside an MCP call.
// Nothing here touches the machine (no files, no processes); the entry script
// scripts/drawing-probe.mjs does that.

import path from "node:path";
import { readToolResult, samePath, FIXTURE_PREFIX } from "../live-smoke/lib.mjs";

export const REPORT_SCHEMA = "civil3d-mcp-drawing-probe/v1";

/** Thrown to stop the whole run; no later call is sent. */
export class StopProbe extends Error {
  constructor(reason) {
    super(reason);
    this.name = "StopProbe";
  }
}

/** A C# literal; a string becomes a verbatim string, so a Windows path is safe. */
export function csharpLiteral(value) {
  if (typeof value === "boolean") return value ? "true" : "false";
  if (typeof value === "number") {
    if (!Number.isFinite(value)) throw new Error("A script parameter must be a finite number.");
    const text = String(value);
    return /[.eE]/.test(text) ? text : `${text}.0`;
  }
  if (typeof value === "string") {
    if (/[\r\n]/.test(value)) throw new Error("A script parameter cannot hold a line break.");
    return `@"${value.replaceAll('"', '""')}"`;
  }
  throw new Error("A script parameter must be a string, a number or a boolean.");
}

/** Fills the lines marked "// probe-param"; every line and every value must be used. */
export function fillScript(source, values = {}) {
  const used = new Set();
  const filled = source.replace(
    /^(var\s+([A-Za-z_][A-Za-z0-9_]*)\s*=\s*)([^;]+)(;\s*\/\/ probe-param)$/gm,
    (line, head, name, _literal, tail) => {
      if (!Object.prototype.hasOwnProperty.call(values, name)) return line;
      used.add(name);
      return `${head}${csharpLiteral(values[name])}${tail}`;
    }
  );
  const unused = Object.keys(values).filter((name) => !used.has(name));
  if (unused.length > 0) throw new Error(`No script line for parameter(s): ${unused.join(", ")}`);
  return filled;
}

/** Puts a prefix in front of a recipe body, keeping the body's using lines first. */
export function prefixRecipe(prefix, body) {
  const lines = body.split(/\r?\n/);
  let count = 0;
  while (count < lines.length && (/^\s*using\s+[^(].*;\s*$/.test(lines[count]) || /^\s*(\/\/.*)?$/.test(lines[count]))) count++;
  // Only hoist when a using line is really among them.
  const head = lines.slice(0, count);
  if (!head.some((line) => /^\s*using\s/.test(line))) return `${prefix}\n${body}`;
  return `${head.join("\n")}\n${prefix}\n${lines.slice(count).join("\n")}`;
}

/** The first differing places of two JSON values, as { path, normal, side }. */
export function diffJson(normal, side, limit = 12) {
  const found = [];
  const walk = (a, b, where) => {
    if (found.length >= limit) return;
    if (a === b) return;
    const bothObjects = a && b && typeof a === "object" && typeof b === "object";
    if (!bothObjects || Array.isArray(a) !== Array.isArray(b)) {
      if (typeof a === "number" && typeof b === "number" && Math.abs(a - b) < 1e-9) return;
      found.push({ path: where || "(root)", normal: a, side: b });
      return;
    }
    if (Array.isArray(a)) {
      if (a.length !== b.length) found.push({ path: `${where}.length`, normal: a.length, side: b.length });
      for (let index = 0; index < Math.min(a.length, b.length); index++) walk(a[index], b[index], `${where}[${index}]`);
      return;
    }
    for (const key of new Set([...Object.keys(a), ...Object.keys(b)])) walk(a[key], b[key], where ? `${where}.${key}` : key);
  };
  walk(normal, side, "");
  return found;
}

function isProbeFile(file) {
  const base = path.win32.basename(file ?? "").toLowerCase();
  return base.startsWith(FIXTURE_PREFIX) && base.endsWith(".dwg");
}

/**
 * Runs the probe and returns the report.
 *
 * deps.client      MCP client pinned to the test instance (callTool).
 * deps.scripts     { name: C# body } from scripts/drawing-probe/csharp.
 * deps.recipeCode  (name, params) => bound C# of a catalog recipe.
 * deps.port        the pinned port.
 * deps.drawingA    full path of the fixture drawing (active, saved).
 * deps.drawingB/C  full paths of two file copies of it (not open).
 * deps.fileExists  (path) => boolean.
 * deps.onStep      optional (report so far) => void, to save after each step.
 * deps.only        optional Set of parts to run: "side", "recipes", "switch".
 */
export async function runProbe(deps) {
  const now = deps.now ?? (() => Date.now());
  const log = deps.log ?? (() => {});
  const sleep = deps.sleep ?? ((ms) => new Promise((resolve) => setTimeout(resolve, ms)));
  const timeouts = { callMs: 150_000, riskyMs: 60_000, ...deps.timeouts };
  const parts = deps.only ?? new Set(["side", "recipes", "switch"]);
  const startedAt = now();
  const steps = [];
  let stopReason = null;
  const A = deps.drawingA;
  const B = deps.drawingB;
  const C = deps.drawingC;
  for (const file of [A, B, C]) {
    if (!isProbeFile(file)) throw new Error(`Not a ${FIXTURE_PREFIX}*.dwg file: ${file}`);
  }

  const report = () => ({
    schema: REPORT_SCHEMA,
    startedAtUtc: new Date(startedAt).toISOString(),
    durationMs: Math.round(now() - startedAt),
    port: deps.port,
    drawings: { A, B, C },
    stopReason,
    steps,
  });

  async function callTool(name, args, timeoutMs) {
    const begin = now();
    let raw;
    try {
      raw = await deps.client.callTool({ name, arguments: args }, { timeout: timeoutMs, maxTotalTimeout: timeoutMs });
    } catch (error) {
      const message = error instanceof Error ? error.message : String(error);
      throw new StopProbe(`${name}: no reply after ${Math.round(now() - begin)} ms (${message}); the outcome is unknown, nothing more is sent.`);
    }
    const result = readToolResult(raw);
    result.ms = Math.round(now() - begin);
    result.apiNotes = raw?.structuredContent?.apiNotes;
    if (result.isError && result.error?.outcome === "unknown") {
      throw new StopProbe(`${name}: ${result.error.code ?? "error"} with unknown outcome after ${result.ms} ms; nothing more is sent.`);
    }
    return result;
  }
  const script = (name, values) => fillScript(deps.scripts[name], values);
  const brief = (result) => (result.isError ? { error: result.error?.code ?? "error", outcome: result.error?.outcome, text: String(result.text).slice(0, 600), ms: result.ms } : { data: result.data, ms: result.ms });

  async function instance() {
    const result = await callTool("civil3d_skills", { action: "status" }, timeouts.callMs);
    const found = (result.data?.instances ?? []).find((item) => item.port === deps.port);
    if (!found) throw new StopProbe(`No instance on port ${deps.port} in the status reply.`);
    return found;
  }
  /** The active drawing as status reports it, after the plugin had time to look. */
  async function active(waitMs = 700) {
    await sleep(waitMs);
    const found = await instance();
    const drawing = found.activeDrawing;
    if (!found.activeDrawingKnown || !drawing) throw new StopProbe("status does not know the active drawing.");
    if (!isProbeFile(drawing.databaseFilename)) {
      throw new StopProbe(`The active drawing is not a probe drawing (${drawing.databaseFilename}); nothing more is sent.`);
    }
    return {
      expectedDrawing: { databaseFilename: drawing.databaseFilename, fingerprintGuid: drawing.fingerprintGuid },
      path: drawing.databaseFilename,
      dbmod: drawing.dbmod,
      activeCommand: drawing.activeCommand,
      operationInProgress: found.operationInProgress,
    };
  }
  const query = (expectedDrawing, code, timeoutMs = timeouts.callMs) =>
    callTool("civil3d_query", { expectedDrawing, code }, timeoutMs);
  const execute = (expectedDrawing, args, timeoutMs = timeouts.callMs) =>
    callTool("civil3d_execute", { expectedDrawing, changeItems: 20, ...args }, timeoutMs);

  async function step(id, title, body) {
    if (stopReason) {
      steps.push({ id, title, status: "skip", notes: ["the run stopped earlier"], details: {} });
      deps.onStep?.(report());
      return null;
    }
    const begin = now();
    const notes = [];
    const details = {};
    let status = "ok";
    let value = null;
    try {
      value = await body({ notes, details, fail: (message) => { status = "fail"; notes.push(message); } });
    } catch (error) {
      status = "fail";
      notes.push(error instanceof Error ? error.message : String(error));
      if (error instanceof StopProbe) stopReason = error.message;
    }
    steps.push({ id, title, status, ms: Math.round(now() - begin), notes, details });
    log(`${status.toUpperCase().padEnd(4)} ${id} ${title}${notes.length > 0 ? `: ${notes.join(" | ")}` : ""}`);
    deps.onStep?.(report());
    return status === "fail" ? null : value ?? true;
  }

  /** Saves the active probe drawing until status shows it clean, at most three times. */
  async function saveClean(details) {
    details.saves = [];
    for (let round = 1; round <= 3; round++) {
      const current = await active(1500);
      if (current.dbmod === 0) return true;
      const result = await execute(current.expectedDrawing, {
        requireClean: false,
        saveDrawing: true,
        code: script("save_only"),
        description: "MCP drawing probe: save",
      });
      details.saves.push(result.isError ? brief(result) : { saved: result.receipt?.saved, dbmodAfter: result.receipt?.dbmodAfter, saveSettle: result.receipt?.saveSettle });
      if (result.isError) return false;
    }
    return (await active(1500)).dbmod === 0;
  }

  // --- Start ---------------------------------------------------------------
  const state = { fixture: null };
  await step("T1", "Instance, active drawing and open documents", async ({ details, fail }) => {
    const found = await instance();
    details.plugin = found.pluginBuild?.commit;
    details.authorized = found.authorized;
    if (found.authorized !== true) throw new StopProbe("The plugin did not accept the server's token.");
    if (found.operationInProgress === true) throw new StopProbe("An operation is running in this instance.");
    const current = await active(0);
    details.active = current.path;
    details.dbmod = current.dbmod;
    if (!samePath(current.path, A)) throw new StopProbe(`The active drawing is not ${A}.`);
    const docs = await query(current.expectedDrawing, script("docs_list"));
    if (docs.isError) throw new StopProbe(`docs_list failed: ${docs.text}`);
    details.documents = docs.data;
    if (docs.data?.count !== 1) throw new StopProbe(`${docs.data?.count} documents are open in the instance; the probe needs the fixture alone.`);
    for (const file of [B, C]) {
      if (!deps.fileExists(file)) throw new StopProbe(`The file copy is missing: ${file}`);
    }
    if (current.dbmod !== 0 && !(await saveClean(details))) fail("the fixture did not become clean");
    const handles = await query((await active(0)).expectedDrawing, script("handles"));
    if (handles.isError) throw new StopProbe(`handles failed: ${handles.text}`);
    state.fixture = handles.data;
    details.fixture = handles.data;
  });
  if (!stopReason && !state.fixture) stopReason = "T1 failed; the later cases need it.";

  // --- Side database -------------------------------------------------------
  async function sideCompare(id, title, file, layerName, judge) {
    return step(id, title, async ({ notes, details, fail }) => {
      const current = await active();
      details.activeDuringRead = current.path;
      details.dbmodBefore = current.dbmod;
      const result = await query(current.expectedDrawing, script("side_compare", { filePath: file, layerName }));
      if (result.isError) {
        details.reply = brief(result);
        fail(`error ${result.error?.code ?? ""}: ${String(result.text).slice(0, 300)}`);
        return null;
      }
      details.ms = result.ms;
      details.reply = result.data;
      const after = await active();
      details.dbmodAfter = after.dbmod;
      details.lockFiles = [".dwl", ".dwl2"].filter((extension) => deps.fileExists(file.replace(/\.dwg$/i, extension)));
      if (result.data?.success !== true) fail(`the script reported: ${result.data?.error}`);
      if (after.dbmod !== current.dbmod) notes.push(`DBMOD of the active drawing went from ${current.dbmod} to ${after.dbmod}`);
      if ((result.data?.errorsInFile ?? []).length > 0) notes.push(`${result.data.errorsInFile.length} fact(s) could not be read from the file`);
      judge?.(result.data, { notes, fail });
      return result.data;
    });
  }

  if (parts.has("side")) {
    await sideCompare("P1", "A copy of the drawing read in a side database, compared with the open drawing", B, "", (data, { notes }) => {
      if (data.differenceCount > 0) notes.push(`${data.differenceCount} difference(s) between the file and the open drawing`);
    });
    await sideCompare("P2", "The open drawing's own file read in a side database", A, "", (data, { notes }) => {
      if (data.differenceCount > 0) notes.push(`${data.differenceCount} difference(s) between the file and the open drawing`);
    });
    const dirtyLayer = "MCP_Probe_unsaved";
    await step("P3a", "A layer made without saving", async ({ details, fail }) => {
      const current = await active();
      const result = await execute(current.expectedDrawing, {
        requireClean: false,
        code: script("ensure_layer", { layerName: dirtyLayer }),
        description: "MCP drawing probe: unsaved layer",
      });
      details.reply = brief(result);
      details.receipt = result.receipt;
      if (result.isError || result.receipt?.committed !== true) fail("the layer was not made");
    });
    await sideCompare("P3b", "File against open drawing while the layer is unsaved", A, dirtyLayer, (data, { notes, fail }) => {
      const row = (data.differences ?? []).find((item) => item.key === "layer.exists");
      if (!row || row.file !== "no" || row.open !== "yes") fail("the unsaved layer was not seen as 'open drawing only'");
      else notes.push("the side database shows the saved state: the unsaved layer is in the open drawing only");
    });
    await step("P3c", "Save, so that the drawing is clean again", async ({ details, fail }) => {
      if (!(await saveClean(details))) fail("the drawing did not become clean");
    });
    await sideCompare("P3d", "File against open drawing after the save", A, dirtyLayer, (data, { fail }) => {
      const fact = (data.fileFacts ?? []).find((line) => line.startsWith("layer.exists"));
      if (fact !== "layer.exists = yes") fail("the saved layer is not in the file");
    });
  }

  // --- Catalog recipes on a side database ----------------------------------
  if (parts.has("recipes") && !stopReason) {
    const fixture = state.fixture ?? {};
    const alignment = fixture.alignments?.[0];
    const surface = fixture.surfaces?.[0];
    const corridor = fixture.corridors?.[0];
    const design = alignment?.profiles?.find((profile) => !/surface|EG/i.test(profile.type)) ?? alignment?.profiles?.[0];
    const runs = [
      ["list_alignments", {}],
      ["list_surfaces", {}],
      ["assembly_inventory", {}],
      ["list_cogo_points", {}],
      ["pipe_network_qc", {}],
      ["data_reference_audit", {}],
      ["road_design_readiness", {}],
      ["drawing_info", {}],
    ];
    if (alignment) {
      runs.push(
        ["list_profiles", { alignmentName: alignment.name }],
        ["section_inventory", { alignmentName: alignment.name }],
        ["station_offset", { alignmentName: alignment.name, x: 1150, y: 2025 }],
        ["alignment_geometry_audit", { alignmentHandle: alignment.handle }]
      );
      if (design) {
        runs.push(["profile_elevation_at_station", {
          alignmentName: alignment.name,
          profileName: design.name,
          station: Math.round((alignment.startStation + 50) * 1000) / 1000,
        }]);
      }
    }
    if (surface) {
      runs.push(
        ["surface_elevation", { surfaceName: surface.name, x: 1200, y: 2030 }],
        ["surface_definition_summary", { surfaceName: surface.name }]
      );
    }
    if (corridor) {
      runs.push(
        ["corridor_summary", { corridorName: corridor.name }],
        ["corridor_region_inventory", { corridorHandle: corridor.handle }],
        ["corridor_applied_section", { corridorHandle: corridor.handle, station: corridor.middleStation }],
        ["corridor_points_by_code", { corridorHandle: corridor.handle }],
        ["corridor_target_audit", { corridorHandle: corridor.handle }],
        ["corridor_section_check", { corridorHandle: corridor.handle }]
      );
    }
    for (const [name, params] of runs) {
      await step(`P4.${name}`, `Recipe ${name}: open drawing against its file in a side database`, async ({ notes, details, fail }) => {
        let code;
        try {
          code = deps.recipeCode(name, params);
        } catch (error) {
          fail(`cannot bind: ${error instanceof Error ? error.message : error}`);
          return;
        }
        details.usesActiveDocument = /\b(Document|Editor)\s*\.|\bCivilApplication\b|\bApplication\s*\.|WorkingDatabase/.test(code);
        const current = await active(300);
        const normal = await query(current.expectedDrawing, code);
        details.normalMs = normal.ms;
        const side = await query(current.expectedDrawing, prefixRecipe(script("side_prefix", { probeSidePath: A }), code));
        details.sideMs = side.ms;
        const cleanup = await query(current.expectedDrawing, script("side_cleanup"));
        details.cleanup = brief(cleanup).data ?? brief(cleanup);
        if (normal.isError) {
          details.normal = brief(normal);
          fail(`the recipe failed on the open drawing: ${normal.error?.code ?? ""}`);
          return;
        }
        if (side.isError) {
          details.side = brief(side);
          fail(`the recipe failed on the side database: ${String(side.text).slice(0, 300)}`);
          return;
        }
        const differences = diffJson(normal.data, side.data);
        details.resultCharacters = JSON.stringify(normal.data ?? null).length;
        details.differences = differences;
        if (differences.length > 0) {
          notes.push(`${differences.length}${differences.length >= 12 ? "+" : ""} difference(s)`);
          details.normal = JSON.stringify(normal.data).slice(0, 1500);
          details.side = JSON.stringify(side.data).slice(0, 1500);
        }
        if (details.usesActiveDocument) notes.push("the recipe also reads through Document, Editor or Application");
        if (cleanup.isError || cleanup.data?.disposed !== 2) fail("the side database was not closed");
        if (cleanup.data?.dbmod !== 0) notes.push(`DBMOD is ${cleanup.data?.dbmod} after the side read`);
      });
    }
  }

  // --- Opening, activating and closing drawings ----------------------------
  const worked = { open: null, activate: null };
  /**
   * One doc_action call and what it left behind: the reply, the Idle note
   * (mode idle), which drawing is active afterwards and the open documents.
   */
  async function docAction(id, title, { action, mode, file, write = false, layerName = "", timeoutMs }, judge) {
    return step(id, title, async ({ notes, details, fail }) => {
      const before = await active();
      details.activeBefore = before.path;
      details.dbmodBefore = before.dbmod;
      const code = script("doc_action", { action, mode, filePath: file, layerName });
      const result = write
        ? await execute(before.expectedDrawing, {
            requireClean: true,
            saveDrawing: true,
            code,
            description: "MCP drawing probe: write, then switch",
          }, timeoutMs ?? timeouts.callMs)
        : await query(before.expectedDrawing, code, timeoutMs ?? timeouts.callMs);
      details.reply = brief(result);
      details.apiNotes = (result.apiNotes ?? []).map((note) => note.id);
      if (write) details.receipt = result.receipt;
      let idle = null;
      if (mode === "idle" && !result.isError) {
        // The handler runs once Civil 3D is idle after the call's command.
        for (let attempt = 0; attempt < 10; attempt++) {
          const current = await active(1500);
          const outcome = await query(current.expectedDrawing, script("idle_outcome"));
          idle = outcome.isError ? brief(outcome) : outcome.data;
          if (outcome.isError || outcome.data?.outcome?.pending === false) break;
        }
        details.idle = idle;
      }
      const after = await active(1500);
      details.activeAfter = after.path;
      details.dbmodAfter = after.dbmod;
      details.activeCommandAfter = after.activeCommand;
      const docs = await query(after.expectedDrawing, script("docs_list"));
      details.documents = docs.isError
        ? brief(docs)
        : (docs.data?.documents ?? []).map((doc) => ({ name: doc.name, isActive: doc.isActive, isReadOnly: doc.isReadOnly }));
      details.callOnActiveWorks = !docs.isError;
      const outcome = mode === "idle" ? idle?.outcome : result.data?.outcome;
      const open = (docs.data?.documents ?? []).find((doc) => samePath(doc.name, file));
      const reached =
        action === "close" ? !open :
        action === "activate" ? samePath(after.path, file) :
        Boolean(open);
      details.reached = reached;
      details.becameActive = samePath(after.path, file);
      if (result.isError) notes.push(`the call ended with ${result.error?.code ?? "an error"}`);
      if (outcome?.ok === false) notes.push(`Civil 3D refused: ${outcome.error}`);
      notes.push(reached ? "done" : "not done");
      judge?.({ reached, result, details, notes, fail });
      return { reached, after, result };
    });
  }

  if (parts.has("switch") && !stopReason) {
    const other = (current) => (samePath(current, A) ? B : A);

    // Open the second drawing: the gentlest way first.
    for (const mode of ["idle", "appContext", "direct"]) {
      if (worked.open || stopReason) break;
      const done = await docAction(`S1.${mode}`, `Open a second drawing (${mode})`, { action: "open", mode, file: B });
      if (done?.reached) worked.open = mode;
    }

    if (worked.open && !stopReason) {
      // Switch back and forth, once per way that runs inside or after a call.
      for (const mode of ["idle", "appContext"]) {
        if (stopReason) break;
        const current = await step(`S2.${mode}.where`, "Which drawing is active", async ({ details }) => {
          const found = await active();
          details.active = found.path;
          return found.path;
        });
        if (!current) break;
        const target = other(current);
        const done = await docAction(`S2.${mode}`, `Activate the other open drawing (${mode})`, { action: "activate", mode, file: target });
        if (done?.reached && !worked.activate) worked.activate = mode;
      }
    }

    const gentle = worked.activate ?? worked.open;
    if (worked.open && gentle && !stopReason) {
      await docAction("S3", `Open a third drawing read-only (${worked.open})`, { action: "openReadOnly", mode: worked.open, file: C }, ({ details, notes }) => {
        const row = (details.documents ?? []).find?.((doc) => samePath(doc.name, C));
        if (row) notes.push(row.isReadOnly ? "it is read-only" : "it is NOT read-only");
      });
      await docAction("S4", `Close the third drawing without saving (${gentle})`, { action: "close", mode: gentle, file: C });
    }

    // A write that switches drawings inside the call: what do the receipt and the save say?
    if (worked.activate && !stopReason) {
      const layerName = "MCP_Probe_switch";
      const ready = await step("S5a", "First drawing active and clean before the write", async ({ details, fail }) => {
        let current = await active();
        if (!samePath(current.path, A)) {
          const back = await query(current.expectedDrawing, script("doc_action", { action: "activate", mode: worked.activate, filePath: A }));
          details.back = brief(back);
          current = await active(2500);
        }
        details.active = current.path;
        if (!samePath(current.path, A)) {
          fail("the first drawing could not be made active");
          return null;
        }
        if (current.dbmod !== 0 && !(await saveClean(details))) {
          fail("the first drawing did not become clean");
          return null;
        }
        return true;
      });
      if (ready) {
        await docAction("S5b", "A write with save that switches to the other drawing inside the call (appContext)", {
          action: "activate",
          mode: "appContext",
          file: B,
          write: true,
          layerName,
        });
        for (const [id, file, label] of [["S5c", A, "first"], ["S5d", B, "second"]]) {
          await sideCompare(id, `Is the new layer in the ${label} drawing's file?`, file, layerName, (data, { notes }) => {
            const fact = (data.fileFacts ?? []).find((line) => line.startsWith("layer.exists"));
            notes.push(fact ?? "no layer fact");
          });
        }
      }
    }

    // Last, the way most likely to hold the call up: activation in the command's own context.
    if (worked.open && !stopReason) {
      const current = await step("S6.where", "Which drawing is active", async ({ details }) => {
        const found = await active();
        details.active = found.path;
        return found.path;
      });
      if (current) {
        await docAction("S6", "Activate the other open drawing in the command's own context (direct)", {
          action: "activate",
          mode: "direct",
          file: other(current),
          timeoutMs: timeouts.riskyMs,
        });
      }
    }

    await step("S7", "Final state: active drawing and open documents", async ({ details }) => {
      const current = await active();
      details.active = current.path;
      details.dbmod = current.dbmod;
      const docs = await query(current.expectedDrawing, script("docs_list"));
      details.documents = docs.isError ? brief(docs) : docs.data;
    });
  }

  return { ...report(), worked };
}

/** A readable report: one line per step, then the details as JSON. */
export function renderMarkdown(report) {
  const lines = [
    "# Drawing probe",
    "",
    `Started ${report.startedAtUtc}, ${Math.round(report.durationMs / 1000)} s, port ${report.port}.`,
    report.stopReason ? `\n**Stopped:** ${report.stopReason}\n` : "",
    "| Step | Status | ms | Notes |",
    "| --- | --- | --- | --- |",
  ];
  for (const step of report.steps) {
    lines.push(`| ${step.id} ${step.title} | ${step.status} | ${step.ms ?? ""} | ${(step.notes ?? []).join("; ").replaceAll("|", "\\|")} |`);
  }
  lines.push("", "## Details", "");
  for (const step of report.steps) {
    lines.push(`### ${step.id} ${step.title}`, "", "```json", JSON.stringify(step.details ?? {}, null, 1), "```", "");
  }
  return `${lines.join("\n")}\n`;
}
