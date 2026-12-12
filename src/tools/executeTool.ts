import { McpServer } from "@modelcontextprotocol/server";
import { performance } from "node:perf_hooks";
import { z } from "zod";
import { withApplicationConnection } from "../utils/ConnectionManager.js";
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
  resolveScriptCode,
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
import { compactReceipt } from "./compactReplies.js";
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
const idempotencyKeySchema = z
  .string()
  .min(1)
  .max(128)
  .regex(/^[A-Za-z0-9._:-]+$/)
  .optional()
  .describe(
    "Optional opaque session key. Reuse it only to manually reconcile an uncertain outcome; use a new key for an intentional new write."
  );

/** Leads from the tool description to the working order (docs/USAGE.md). */
const EXECUTE_GUIDE_POINTER =
  "Before the first write, call civil3d_skills with action 'status' and read civil3d_skills action 'guide' " +
  "with topic 'writing'; after any error or timeout read topic 'errors' before sending anything again, " +
  "and never resend a write whose outcome is unknown. ";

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
 */
export function registerExecuteTool(server: McpServer, options: ScriptSourceOptions = {}) {
  const resultFiles = resultFilesEnabled();
  server.registerTool(
    "civil3d_execute",
    {
      description:
    "Execute C# code in Civil 3D with write access. The code runs inside a committed transaction. " +
      EXECUTE_GUIDE_POINTER +
      "Available globals: Document, CivilDoc, Database, Transaction, Editor. " +
      "Common Civil 3D and AutoCAD namespaces are auto-imported. Return a value to get results back as JSON. " +
      "The script rules of civil3d_query apply. " +
      "Use this for operations that MODIFY the drawing (create, edit, delete objects). " +
      "expectedDrawing must come from a prior read-only identity query. " +
      "Instead of code you can pass skill and params to run a skill whose run_by_name is true. " +
      "To persist the drawing file, set saveDrawing=true; do not call Database.SaveAs or queue QSAVE from the C# code. " +
      "Safety switches: requireClean=true refuses a drawing with unsaved changes, backup=true first copies the saved DWG, " +
      "preview=true runs the same call without keeping anything (no commit, no save, no backup) and reports what it would change. " +
      "The reply has a second text block {\"receipt\": {...}} with DBMOD before/after, preview, committed, saved, the file time, the backup path " +
      "and changes: the objects the write added, modified and erased, counted by type and listed by handle and name, " +
      "read back from the drawing after the commit. So no separate checks are needed around a write. " +
      "Fields that do not apply are left out; the drawing is named only when it differs from expectedDrawing. " +
      "To open another drawing or bring it to the front, run skill switch_drawing: the switch happens after the call " +
      "and the receipt's drawingSwitch names the drawing active afterwards; never set MdiActiveDocument or open " +
      "drawings from the code.",
    inputSchema: {
      code: z.string().optional().describe(
        "C# code to execute. Has access to Document, CivilDoc, Database, Transaction, Editor. " +
          "Example: var id = TinSurface.Create(Database, \"MySurface\"); return new { success = true };"
      ),
      skill: skillNameSchema,
      params: skillParamsSchema,
      description: z.string().optional().describe(
        "Optional one-line summary of the change. It is shown on the Civil 3D command line and kept " +
          "in the local write journal, so write it for the person at the computer."
      ),
      expectedDrawing: expectedDrawingSchema,
      instanceId: instanceIdSchema,
      idempotencyKey: idempotencyKeySchema,
      saveDrawing: z
        .boolean()
        .optional()
        .describe(
          "When true, save the currently named DWG after the write transaction commits and wait for completion. " +
            "Use this instead of Database.SaveAs or Document.SendStringToExecute(\"QSAVE\") in code. " +
            "An unsaved drawing must first be named in Civil 3D. " +
            "If Civil 3D marks the drawing modified again right after the save, the plugin saves again (at most three times); " +
            "the receipt's saveSettle says how that went (left out when the first save already left it clean)."
        ),
      requireClean: z
        .boolean()
        .optional()
        .describe(
          "When true, run only if the drawing has no unsaved changes (DBMOD=0); otherwise nothing runs " +
            "(CIVIL3D.DRAWING_NOT_CLEAN). Defaults to the value of backup."
        ),
      backup: z
        .boolean()
        .optional()
        .describe(
          "When true, copy the saved DWG file to a time-stamped backup before the script runs; the receipt " +
            "returns its path. Needs a named drawing, and a clean one unless requireClean is explicitly false. " +
            "A file unchanged since its last copy is not copied again (receipt backupReused), and after a new copy " +
            "the plugin thins its own older copies of that drawing in that folder (receipt backupThinning)."
        ),
      preview: z
        .boolean()
        .optional()
        .describe(
          "When true, run the script with write access but abandon its transaction: nothing is committed, saved " +
            "or backed up, and idempotencyKey is not used up. The receipt's changes block lists what the script " +
            "would add, modify and erase, and rolledBack says that nothing stayed behind. Handles of new objects " +
            "in the result do not exist afterwards. Use it before a large or unfamiliar write, then repeat the " +
            "same call without preview."
        ),
      changeItems: z
        .number()
        .int()
        .min(0)
        .max(100)
        .optional()
        .describe(
          "How many objects the receipt's changes block lists by handle and name in each of its added, " +
            "modified and erased groups (default 10; 0 leaves only the counts by type)."
        ),
      backupDirectory: z
        .string()
        .optional()
        .describe(
          "Absolute folder for the backup copy (only with backup=true). Default: the CIVIL3D_MCP_BACKUP_DIR " +
            "setting of Civil 3D, else %LOCALAPPDATA%\\Civil3dMcpRoslyn\\backups."
        ),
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
      let code: string;
      try {
        code = resolveScriptCode(args, "civil3d_execute", options);
      } catch (error) {
        return createStructuredToolErrorResult(error, "Execution failed: ");
      }
      const audit = createOperationAuditContext("civil3d_execute", code, performance.now());
      const usesWriteSafety =
        args.requireClean === true || args.backup === true || args.backupDirectory !== undefined;
      const requiredFeatures = [
        ...(usesWriteSafety ? [WRITE_SAFETY_FEATURE] : []),
        ...(args.preview === true ? [PREVIEW_FEATURE] : []),
        ...(args.changeItems !== undefined ? [CHANGE_LIST_FEATURE] : []),
        ...(code.includes("ActivateDrawingAfterCall") ? [DRAWING_SWITCH_FEATURE] : []),
        ...(/\bRejectWrite\s*\(/.test(code) ? ["rejectWrite"] : []),
        ...(usesSaveTable(code) ? [RESULT_FILES_FEATURE] : []),
      ];
      let receipt: Record<string, unknown> | undefined;
      let rejection: unknown;
      let images: ResultImage[] = [];
      let apiNotes: ApiNote[] = [];
      try {
        const commandResult = await withApplicationConnection(
          async (client) =>
            await client.sendCommand(
              "executeCode",
              {
                code,
                readOnly: false,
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
                ...(resultFiles ? { resultFiles: true } : {}),
              },
              benchmarkTrace,
              commandWaitMs(
                args.saveDrawing ? SAVE_COMMAND_TIMEOUT_MS : COMMAND_TIMEOUT_MS,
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
              text: JSON.stringify(result) ?? "null",
            },
            ...(receipt
              ? [{ type: "text" as const, text: JSON.stringify({ receipt }) }]
              : []),
            ...apiNotesContentBlocks(apiNotes),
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
        // A refusal or failure that reached the drawing still reports its state,
        // for example that a write was committed although the save failed.
        const normalResult =
          receipt || rejection !== undefined || apiNotes.length > 0
            ? {
                ...errorResult,
                content: [
                  ...errorResult.content,
                  ...(receipt ? [{ type: "text" as const, text: JSON.stringify({ receipt }) }] : []),
                  ...(rejection !== undefined ? [{ type: "text" as const, text: JSON.stringify({ rejection }) }] : []),
                  ...apiNotesContentBlocks(apiNotes),
                ],
                structuredContent: {
                  ...errorResult.structuredContent,
                  ...(receipt ? { receipt } : {}),
                  ...(rejection !== undefined ? { rejection } : {}),
                  ...(apiNotes.length > 0 ? { apiNotes } : {}),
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
