import { toolHelp } from "./toolHelp.js";
import { deliverSections } from "./sectionDelivery.js";
import { McpServer } from "@modelcontextprotocol/server";
import { performance } from "node:perf_hooks";
import { z } from "zod";
import { withApplicationConnection } from "../utils/ConnectionManager.js";
import { COMMAND_TIMEOUT_MS } from "../utils/SocketClient.js";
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
import {
  RESULT_FILES_FEATURE,
  RESULT_FILES_RULE,
  resultFilesEnabled,
  usesSaveTable,
} from "./resultFiles.js";

const log = createLogger("QueryTool");
/** Plugin ability behind drawingFile; an older plugin would read the active drawing instead. */
const DRAWING_FILE_FEATURE = "drawingFile";

/** What the plugin says about the saved file a read looked at, or nothing. */
function readDrawingFile(response: Record<string, unknown>): Record<string, unknown> | undefined {
  const file = response.drawingFile;
  return typeof file === "object" && file !== null && !Array.isArray(file)
    ? (file as Record<string, unknown>)
    : undefined;
}

function requiredQueryFeatures(readsDrawingFile: boolean, script: ResolvedScript): string[] | undefined {
  const features = [
    ...(readsDrawingFile && !script.recipeFeatures.includes(DRAWING_FILE_FEATURE) ? [DRAWING_FILE_FEATURE] : []),
    ...(usesSaveTable(script.source) ? [RESULT_FILES_FEATURE] : []),
    ...script.recipeFeatures,
  ];
  return features.length > 0 ? features : undefined;
}

function drawingFileBlocks(file: Record<string, unknown> | undefined): Array<{ type: "text"; text: string }> {
  return file ? [{ type: "text" as const, text: JSON.stringify({ drawingFile: file }) }] : [];
}

/**
 * expectedDrawing guards the active drawing also when a file is read, although the read does not
 * look at it. Someone who changed drawings in Civil 3D meanwhile is told how to go on.
 */
function withDrawingFileAdvice(error: Civil3dMcpError, drawingFile: string | undefined): Civil3dMcpError {
  if (drawingFile === undefined || error.code !== "CIVIL3D.DRAWING_MISMATCH") return error;
  return new Civil3dMcpError(
    error.code,
    `${error.message} Hint: nothing was read. Another drawing is active in Civil 3D than the one named in ` +
      "expectedDrawing. drawingFile is read from disk whichever drawing is active, so send the read again without " +
      "expectedDrawing (use instanceId when several Civil 3D run). Before a write take the identity anew from status.",
    error.category,
    error.source,
    error.outcome
  );
}

/**
 * Guidance for the synchronous Civil command context and bounded result
 * serializer. Stated once here; civil3d_execute refers back to it.
 */
export const SCRIPT_RULES =
  "Return values, never DBObjects. Inline value limits are 40000 characters, 1000 items per collection, depth 8, " +
  "10 significant digits (use text for precision). Tuples are arrays and enums return as their names. " +
  "Check truncated, nonFinite and apiNotes.";

/** The script rules as this server states them: with the result-file rule when files are on. */
export function scriptRules(resultFiles = resultFilesEnabled()): string {
  return resultFiles ? `${SCRIPT_RULES} ${RESULT_FILES_RULE}` : SCRIPT_RULES;
}

/** The transaction rolls back. Script effects outside it can persist. */
export function registerQueryTool(server: McpServer, options: ScriptSourceOptions = {}) {
  const resultFiles = resultFilesEnabled();
  const recipeHintFor = createRecipeHints(options.skillsDirectory);
  server.registerTool(
    "civil3d_query",
    {
      description: toolHelp(
        "Read Civil 3D, preferably with a fitting recipe (skill + params), else synchronous C#. Transaction rolls back, external effects can persist. " +
        "Use civil3d_skills with action 'status' for expectedDrawing. Omit only to identify an unknown active drawing. " +
        "See action 'guide' for drawing or csharp. Summarize and filter by handle or station. " + scriptRules(resultFiles),
        "For a bootstrap query return new { Database.Filename, Database.FingerprintGuid }. " +
        "Common Civil and AutoCAD namespaces are imported. Return JSON-friendly projections of open objects. " +
        "Check the drawingFile block when reading disk and use fullResult for a large result when available."
      ),
    inputSchema: {
      code: z.string().optional().describe(
        "C# body, no await. Globals Database, Transaction, CivilDoc, Document, Editor."
      ),
      skill: skillNameSchema,
      params: skillParamsSchema,
      expectedDrawing: expectedDrawingSchema.optional(),
      drawingFile: z
        .string()
        .min(1)
        .max(1024)
        .optional()
        .describe(
          "Saved DWG or DWT path. Reads disk without Document or Editor. expectedDrawing still guards the active drawing."
        ),
      instanceId: instanceIdSchema,
      timeoutSeconds: timeoutSecondsSchema,
    },
    // Not marked read-only: the transaction is rolled back, but the script is
    // arbitrary code and can still act outside it (files, sysvars, commands).
    annotations: { title: "Civil 3D query (rolled back)", destructiveHint: false, openWorldHint: false },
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
      let script: ResolvedScript;
      try {
        script = resolveScript(args, "civil3d_query", options);
      } catch (error) {
        return createStructuredToolErrorResult(error, "Query failed: ");
      }
      const { code } = script;
      // Only a hint naming supplied initializers. An older plugin can ignore
      // it and run the very same fully bound C# used in the audit.
      const inputs = args.skill && args.params && process.env.CIVIL3D_MCP_QUERY_CACHE !== "literal"
        ? Object.keys(args.params) : [];
      const audit = createOperationAuditContext("civil3d_query", code, performance.now());
      let images: ResultImage[] = [];
      let apiNotes: ApiNote[] = [];
      let drawingFile: Record<string, unknown> | undefined;
      try {
        const commandResult = await withApplicationConnection(
          async (client) =>
            await client.sendCommand(
              "executeCode",
              {
                code,
                readOnly: true,
                ...(inputs.length > 0 ? { queryParameters: inputs } : {}),
                expectedDrawing: args.expectedDrawing,
                drawingFile: args.drawingFile,
                timeoutSeconds: args.timeoutSeconds,
                ...(resultFiles ? { resultFiles: true } : {}),
              },
              benchmarkTrace,
              commandWaitMs(COMMAND_TIMEOUT_MS, args.timeoutSeconds),
              ctx.mcpReq.signal,
              (response) => {
                images = readResultImages(response);
                drawingFile = readDrawingFile(response);
                // A catalog recipe already handles what a note would say.
                apiNotes = args.skill ? [] : readApiNotes(response);
              }
            ),
          {
            expectedDrawing: args.expectedDrawing,
            instanceId: args.instanceId,
            signal: ctx.mcpReq.signal,
            requiredFeatures: requiredQueryFeatures(args.drawingFile !== undefined, script),
          }
        );
        const result = benchmarkTrace
          ? (commandResult as MeasuredCommandResult).result
          : commandResult;
        const benchmarkEvent = benchmarkTrace
          ? (commandResult as MeasuredCommandResult).benchmarkEvent
          : undefined;

        // Pictures follow the text, in the order of their references in it.
        const normalResult = {
          content: [
            {
              type: "text" as const,
              text: JSON.stringify(deliverSections(args.skill, result)) ?? "null",
            },
            ...drawingFileBlocks(drawingFile),
            ...apiNotesContentBlocks(apiNotes),
            ...recipeHintContentBlocks(args.skill ? undefined : recipeHintFor(code, "civil3d_query")),
            ...imageContentBlocks(images),
          ],
        };
        logOperationSuccess(log, audit, performance.now());
        return withBenchmarkEventMeta(
          normalResult,
          finalizeReturnedPayloadMeasurement(benchmarkEvent, normalResult)
        );
      } catch (error) {
        const normalizedError = withDrawingFileAdvice(normalizeCivil3dError(error), args.drawingFile);
        logOperationFailure(log, audit, performance.now(), normalizedError);
        const errorResult = createStructuredToolErrorResult(normalizedError, "Query failed: ");
        // Only a script that was looked at, not a call that never reached Civil 3D.
        const recipeHint =
          args.skill || normalizedError.outcome !== "reported_error" ? undefined : recipeHintFor(code, "civil3d_query");
        // A script that failed on a saved file still says which file it read.
        const normalResult =
          apiNotes.length > 0 || drawingFile || recipeHint
            ? {
                ...errorResult,
                content: [
                  ...errorResult.content,
                  ...drawingFileBlocks(drawingFile),
                  ...apiNotesContentBlocks(apiNotes),
                  ...recipeHintContentBlocks(recipeHint),
                ],
                structuredContent: {
                  ...errorResult.structuredContent,
                  ...(drawingFile ? { drawingFile } : {}),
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
