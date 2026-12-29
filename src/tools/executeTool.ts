import { toolHelp } from "./toolHelp.js";
import { deliverSections } from "./sectionDelivery.js";
import { McpServer } from "@modelcontextprotocol/server";
import { performance } from "node:perf_hooks";
import { z } from "zod";
import { withApplicationConnection } from "../utils/ConnectionManager.js";
import { idempotencyKeySchema } from "../utils/writeStatus.js";
import { COMMAND_TIMEOUT_MS, readTimeoutEnvironment } from "../utils/SocketClient.js";
import { createLogger } from "../utils/logger.js";
import {
  Civil3dMcpError,
  createStructuredToolErrorResult,
  normalizeCivil3dError,
} from "../errors/structuredError.js";
import {
  BenchmarkTraceRequest,
  INVALID_BENCHMARK_METADATA_MESSAGE,
  MeasuredCommandResult,
  finalizeReturnedPayloadMeasurement,
  getBenchmarkTraceRequest,
  getOrCreateTransportFailureEvent,
  withBenchmarkEventMeta,
} from "../benchmark/liveTrace.js";
import { expectedDrawingSchema } from "./expectedDrawing.js";
import { instanceIdSchema } from "./instanceSelection.js";
import { commandWaitMs, timeoutSecondsSchema } from "./scriptTimeout.js";
import {
  ScriptSourceOptions,
  resolveScript,
  type ResolvedScript,
  skillNameSchema,
  skillParamsSchema,
} from "./scriptSource.js";
import {
  createOperationAuditContext,
  logOperationFailure,
  logOperationSuccess,
} from "../utils/operationAudit.js";
import { imageContentBlocks, readResultImages, type ResultImage } from "./resultImages.js";
import { apiNotesContentBlocks, readApiNotes, type ApiNote } from "./apiNotes.js";
import { createRecipeHints, recipeHintContentBlocks } from "./recipeHints.js";
import { compactReceipt } from "./compactReplies.js";
import { UNDO_FEATURE, checkUndoInputs, undoWriteIdSchema } from "./undoWrite.js";
import { RESULT_FILES_FEATURE, resultFilesEnabled, usesSaveTable } from "./resultFiles.js";

const log = createLogger("ExecuteTool");
/** Plugin ability behind requireClean and backup; an older plugin would ignore them. */
const WRITE_SAFETY_FEATURE = "writeSafety";
/**
 * Plugin ability behind preview. An older plugin would ignore the input and
 * commit the write, so a preview is never sent to one.
 */
const PREVIEW_FEATURE = "preview";
/** Plugin ability behind the change list in the receipt (and its changeItems input). */
const CHANGE_LIST_FEATURE = "changeList";
/** Plugin ability behind ActivateDrawingAfterCall (recipe switch_drawing). */
const DRAWING_SWITCH_FEATURE = "drawingSwitch";

/** The plugin's account of what happened to the drawing, sent next to the result. */
function readReceipt(response: Record<string, unknown>): Record<string, unknown> | undefined {
  const receipt = response.receipt;
  return typeof receipt === "object" && receipt !== null && !Array.isArray(receipt)
    ? (receipt as Record<string, unknown>)
    : undefined;
}
const SAVE_COMMAND_TIMEOUT_MS = readTimeoutEnvironment("CIVIL3D_SAVE_TIMEOUT", 600_000);
/** A save that hangs behind a window is noticed after three looks, long before the limit above. */
const SAVE_WATCH_INTERVAL_MS = 30_000;

/**
 * civil3d_execute — Executes C# code in Civil 3D with WRITE access.
 * The code runs inside a transaction that gets committed on success. Optional
 * disk saving runs only after that transaction and its document lock are closed.
 *
 * Available globals in the script:
 *   - Document (active AutoCAD document)
 *   - CivilDoc (active Civil 3D document)
 *   - Database (document database)
 *   - Transaction (active transaction — auto-committed)
 *   - Editor (document editor)
 *
 * The script can use all Civil 3D and AutoCAD namespaces (auto-imported).
 * Return a value to send it back as JSON to the AI.
 *
 * With undoWriteId it runs no script: the plugin takes back its own last write
 * with Civil 3D's Undo, or refuses when anything else happened after it.
 */
export function registerExecuteTool(server: McpServer, options: ScriptSourceOptions = {}) {
  const resultFiles = resultFilesEnabled();
  const recipeHintFor = createRecipeHints(options.skillsDirectory);
  server.registerTool(
    "civil3d_execute",
    {
      description: toolHelp(
        "Edit Civil 3D, preferably with a fitting recipe (skill + params), else synchronous C#. " +
        "Use civil3d_skills with action 'status' for expectedDrawing. Read action 'guide' topic 'writing' before the first write " +
        "and topic 'errors' after any error or timeout. Defaults: requireClean=true, saveDrawing=true for a change to keep, " +
        "backup=true on the first write to a drawing in a session and before a large or risky change. " +
        "Consider preview=true for unfamiliar edits. " +
        "Check receipt for committed, saved and changes (added, modified and erased). Verify geometry by query. " +
        "Check outcome on error. Never repeat an unknown write. undoWriteId takes back the last write. " +
        "To change drawings use switch_drawing.",
        "A successful script commits after result serialization. A plain success=false value does not prevent commit. " +
        "Preview abandons the transaction but leaves external effects possible. A commit can succeed even if saving fails. " +
        "The receipt can include dbmodAfter, fileLastWriteUtc, backupPath, saveSettle and drawingSwitch. " +
        "Use saved_drawing_readback for independent checks of saved objects."
      ),
    inputSchema: {
      code: z.string().optional().describe(
        "C# as in civil3d_query. Return RejectWrite(reason, details) to abort. Never save or switch drawings in code."
      ),
      skill: skillNameSchema,
      params: skillParamsSchema,
      description: z.string().optional().describe(
        "One-line change summary shown in Civil 3D and logged locally."
      ),
      undoWriteId: undoWriteIdSchema,
      expectedDrawing: expectedDrawingSchema,
      instanceId: instanceIdSchema,
      idempotencyKey: idempotencyKeySchema.describe(
        "Unique per intended write in this session. Never replay an unknown outcome."
      ),
      saveDrawing: z
        .boolean()
        .optional()
        .describe("Save the named DWG after commit. Check receipt.saved and dbmodAfter."),
      requireClean: z
        .boolean()
        .optional()
        .describe("Refuse unsaved content (a zoom is none). Defaults to backup."),
      backup: z
        .boolean()
        .optional()
        .describe("Back up the last saved named DWG before editing."),
      preview: z
        .boolean()
        .optional()
        .describe("Trial transaction. No commit, save, backup or key consumption. New handles expire. External effects can persist."),
      changeItems: z
        .number()
        .int()
        .min(0)
        .max(100)
        .optional()
        .describe("Object sample per change group. Default 10, zero for counts only."),
      backupDirectory: z
        .string()
        .optional()
        .describe("Absolute backup folder. Requires backup=true."),
      timeoutSeconds: timeoutSecondsSchema,
    },
    annotations: {
      title: "Civil 3D execute (writes the drawing)",
      readOnlyHint: false,
      destructiveHint: true,
      idempotentHint: false,
      openWorldHint: false,
    },
    },
    async (args, ctx) => {
      let benchmarkTrace: BenchmarkTraceRequest | undefined;
      try {
        benchmarkTrace = getBenchmarkTraceRequest({ _meta: ctx.mcpReq._meta, requestId: ctx.mcpReq.id });
      } catch {
        return createStructuredToolErrorResult(
          new Civil3dMcpError(
            "CIVIL3D.INVALID_BENCHMARK_METADATA",
            INVALID_BENCHMARK_METADATA_MESSAGE,
            "validation",
            "node",
            "not_started"
          )
        );
      }
      const benchmarkFallbackStartedAt = benchmarkTrace ? performance.now() : undefined;
      const undo = args.undoWriteId !== undefined;
      let script: ResolvedScript;
      try {
        if (undo) checkUndoInputs(args);
        script = undo
          ? { code: "", source: "", recipeFeatures: [UNDO_FEATURE] }
          : resolveScript(args, "civil3d_execute", options);
      } catch (error) {
        return createStructuredToolErrorResult(error, "Execution failed: ");
      }
      const { code, source } = script;
      const audit = createOperationAuditContext("civil3d_execute", code, performance.now());
      const usesWriteSafety =
        args.requireClean === true || args.backup === true || args.backupDirectory !== undefined;
      const requiredFeatures = [
        ...(usesWriteSafety ? [WRITE_SAFETY_FEATURE] : []),
        ...(args.preview === true ? [PREVIEW_FEATURE] : []),
        ...(args.changeItems !== undefined ? [CHANGE_LIST_FEATURE] : []),
        ...(source.includes("ActivateDrawingAfterCall") ? [DRAWING_SWITCH_FEATURE] : []),
        ...(/\bRejectWrite\s*\(/.test(source) ? ["rejectWrite"] : []),
        ...(usesSaveTable(source) ? [RESULT_FILES_FEATURE] : []),
        ...script.recipeFeatures,
      ];
      let receipt: Record<string, unknown> | undefined;
      let rejection: unknown;
      let images: ResultImage[] = [];
      let apiNotes: ApiNote[] = [];
      try {
        const commandResult = await withApplicationConnection(
          async (client) =>
            await client.sendCommand(
              undo ? "undoWrite" : "executeCode",
              {
                ...(undo ? { writeId: args.undoWriteId } : { code, readOnly: false }),
                description: args.description,
                expectedDrawing: args.expectedDrawing,
                idempotencyKey: args.idempotencyKey,
                saveDrawing: args.saveDrawing,
                timeoutSeconds: args.timeoutSeconds,
                requireClean: args.requireClean,
                backup: args.backup,
                backupDirectory: args.backupDirectory,
                preview: args.preview,
                changeItems: args.changeItems,
                ...(resultFiles && !undo ? { resultFiles: true } : {}),
              },
              benchmarkTrace,
              commandWaitMs(
                // Civil 3D recomputes what depended on the write, which can take as long as a save.
                args.saveDrawing || undo ? SAVE_COMMAND_TIMEOUT_MS : COMMAND_TIMEOUT_MS,
                args.timeoutSeconds
              ),
              ctx.mcpReq.signal,
              (response) => {
                const fullReceipt = readReceipt(response);
                receipt = fullReceipt && compactReceipt(fullReceipt, args.expectedDrawing);
                const error = response.error as { code?: string; data?: unknown } | undefined;
                if (error?.code === "CIVIL3D.WRITE_REJECTED") rejection = error.data;
                images = readResultImages(response);
                // A catalog recipe already handles what a note would say.
                apiNotes = args.skill ? [] : readApiNotes(response);
              }
            ),
          {
            expectedDrawing: args.expectedDrawing,
            instanceId: args.instanceId,
            signal: ctx.mcpReq.signal,
            requiredFeatures: requiredFeatures.length > 0 ? requiredFeatures : undefined,
            saveWatchIntervalMs: args.saveDrawing && args.preview !== true ? SAVE_WATCH_INTERVAL_MS : undefined,
          }
        );
        const result = benchmarkTrace
          ? (commandResult as MeasuredCommandResult).result
          : commandResult;
        const benchmarkEvent = benchmarkTrace
          ? (commandResult as MeasuredCommandResult).benchmarkEvent
          : undefined;

        // The result keeps the first block to itself; the receipt follows in its own.
        const normalResult = {
          content: [
            {
              type: "text" as const,
              text: JSON.stringify(deliverSections(args.skill, result)) ?? "null",
            },
            ...(receipt
              ? [{ type: "text" as const, text: JSON.stringify({ receipt }) }]
              : []),
            ...apiNotesContentBlocks(apiNotes),
            ...recipeHintContentBlocks(args.skill || undo ? undefined : recipeHintFor(code, "civil3d_execute")),
            ...imageContentBlocks(images),
          ],
        };
        logOperationSuccess(log, audit, performance.now());
        return withBenchmarkEventMeta(
          normalResult,
          finalizeReturnedPayloadMeasurement(benchmarkEvent, normalResult)
        );
      } catch (error) {
        const normalizedError = normalizeCivil3dError(error);
        logOperationFailure(log, audit, performance.now(), normalizedError);
        const errorResult = createStructuredToolErrorResult(error, "Execution failed: ");
        const recipeHint =
          args.skill || undo || normalizedError.outcome !== "reported_error"
            ? undefined
            : recipeHintFor(code, "civil3d_execute");
        // A refusal or failure that reached the drawing still reports its state,
        // for example that a write was committed although the save failed.
        const normalResult =
          receipt || rejection !== undefined || apiNotes.length > 0 || recipeHint
            ? {
                ...errorResult,
                content: [
                  ...errorResult.content,
                  ...(receipt ? [{ type: "text" as const, text: JSON.stringify({ receipt }) }] : []),
                  ...(rejection !== undefined ? [{ type: "text" as const, text: JSON.stringify({ rejection }) }] : []),
                  ...apiNotesContentBlocks(apiNotes),
                  ...recipeHintContentBlocks(recipeHint),
                ],
                structuredContent: {
                  ...errorResult.structuredContent,
                  ...(receipt ? { receipt } : {}),
                  ...(rejection !== undefined ? { rejection } : {}),
                  ...(apiNotes.length > 0 ? { apiNotes } : {}),
                  ...(recipeHint ? { recipeHint } : {}),
                },
              }
            : errorResult;
        return withBenchmarkEventMeta(
          normalResult,
          finalizeReturnedPayloadMeasurement(
            benchmarkTrace && benchmarkFallbackStartedAt !== undefined
              ? getOrCreateTransportFailureEvent(
                  error,
                  benchmarkTrace,
                  code,
                  performance.now() - benchmarkFallbackStartedAt
                )
              : undefined,
            normalResult
          )
        );
      }
    }
  );
}
