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

function requiredQueryFeatures(readsDrawingFile: boolean, code: string): string[] | undefined {
  const features = [
    ...(readsDrawingFile ? [DRAWING_FILE_FEATURE] : []),
    ...(usesSaveTable(code) ? [RESULT_FILES_FEATURE] : []),
  ];
  return features.length > 0 ? features : undefined;
}

function drawingFileBlocks(file: Record<string, unknown> | undefined): Array<{ type: "text"; text: string }> {
  return file ? [{ type: "text" as const, text: JSON.stringify({ drawingFile: file }) }] : [];
}

/**
 * Guidance for the synchronous Civil command context and bounded result
 * serializer. Stated once here; civil3d_execute refers back to it.
 */
export const SCRIPT_RULES =
  "Script rules: keep code synchronous; a script that uses await is rejected because it could deadlock Civil 3D. " +
  "Return primitives, strings, Guid, dates/times (ISO 8601 text), anonymous objects or your own classes/records " +
  "(public properties and fields), arrays, lists, LINQ or other sequences, tuples (as arrays), Dictionary<string,...>, " +
  "ObjectId, Handle, Point2d/3d, Vector2d/3d, Extents2d/3d; enums return as their names. " +
  "Not returnable: DBObject instances. Doubles are rounded to 10 significant digits (whole part untouched); " +
  "return a number as text when every digit matters. A result is kept below 40000 characters: a collection " +
  "keeps at most 1000 items, a longer result loses the end of its largest lists, and the reply becomes " +
  "{result, truncated: [{path, returned, total}]} (reason 'size' on a cut made for size), so narrow or page " +
  "the query for the rest. Such a reply costs about 25000 to 35000 tokens and stays in the conversation: count " +
  "and summarize first, filter in the script and return only the rows and fields the task needs. " +
  "NaN/Infinity become null and the reply becomes " +
  "{result, nonFinite: {count, paths}}; depth 8. " +
  "Other namespaces (e.g. Autodesk.Civil.DatabaseServices.Styles, Autodesk.AutoCAD.Colors, System.IO) need a using line or a full name. " +
  "Names that exist twice have a default: DBObject, Entity and ErrorStatus are the AutoCAD types, Surface and Section " +
  "the Civil 3D ones, Exception is System.Exception; write the full name for the other one. " +
  "A script still running at its time limit (120 s unless timeoutSeconds is set) is stopped and rolled back. " +
  "A block {apiNotes: [...]} after the result warns about API members the script uses that crashed or misled earlier work; " +
  "read it before trusting the result or sending the call again.";

/** The script rules as this server states them: with the result-file rule when files are on. */
export function scriptRules(resultFiles = resultFilesEnabled()): string {
  return resultFiles ? `${SCRIPT_RULES} ${RESULT_FILES_RULE}` : SCRIPT_RULES;
}

/**
 * The working order is docs/USAGE.md. A tool description is the one text every
 * client passes to the assistant, so each script tool names the first step and
 * where the rest is read.
 */
const QUERY_GUIDE_POINTER =
  "Before the first drawing call, call civil3d_skills with action 'status' to see the running instances, " +
  "their active drawing and whether an operation is running; " +
  "civil3d_skills with action 'guide' gives the working order for this server. ";

/**
 * civil3d_query — Executes C# code in Civil 3D in READ-ONLY mode.
 * The transaction is NOT committed — no changes are persisted.
 *
 * Same globals as civil3d_execute but safe for data retrieval.
 * Use this for listing objects, getting properties, analyzing data, etc.
 */
export function registerQueryTool(server: McpServer, options: ScriptSourceOptions = {}) {
  const resultFiles = resultFilesEnabled();
  server.registerTool(
    "civil3d_query",
    {
      description:
    "Execute C# code in Civil 3D in READ-ONLY mode (no changes saved). " +
      QUERY_GUIDE_POINTER +
      "Available globals: Document, CivilDoc, Database, Transaction, Editor. " +
      "Common Civil 3D and AutoCAD namespaces are auto-imported. Return a value to get results as JSON. " +
      "Use this for querying data: listing objects, getting properties, analyzing surfaces, etc. " +
      "Omit expectedDrawing only to bootstrap Database.Filename and Database.FingerprintGuid; " +
      "otherwise supply it to guard the active drawing. " +
      "Instead of code you can pass skill and params to run a read skill whose run_by_name is true. " +
      "With drawingFile the call reads a saved DWG without opening it: Database, Transaction and CivilDoc point at " +
      "that file as saved on disk, Document and Editor are not available, and a block {\"drawingFile\": {...}} " +
      "after the result names the file as read. " +
      scriptRules(resultFiles),
    inputSchema: {
      code: z.string().optional().describe(
        "C# code to query data. Has access to Document, CivilDoc, Database, Transaction, Editor. " +
          "Example: var surfaces = new List<object>(); " +
          "foreach (ObjectId id in CivilDoc.GetSurfaceIds()) { " +
          "var s = Transaction.GetObject(id, OpenMode.ForRead) as TinSurface; " +
          'surfaces.Add(new { s.Name, s.Layer }); } return surfaces;'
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
          "Full path of a saved .dwg or .dwt to read instead of the active drawing, without opening it in the " +
            "editor (also another project's drawing or a backup copy). The file is read and closed again at once; " +
            "unsaved changes of a drawing open in Civil 3D are not in it. Civil 3D still needs an open drawing to " +
            "run the call; expectedDrawing, when given, still guards that active drawing."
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
      let code: string;
      try {
        code = resolveScriptCode(args, "civil3d_query", options);
      } catch (error) {
        return createStructuredToolErrorResult(error, "Query failed: ");
      }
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
            requiredFeatures: requiredQueryFeatures(args.drawingFile !== undefined, code),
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
              text: JSON.stringify(result) ?? "null",
            },
            ...drawingFileBlocks(drawingFile),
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
        const errorResult = createStructuredToolErrorResult(error, "Query failed: ");
        // A script that failed on a saved file still says which file it read.
        const normalResult =
          apiNotes.length > 0 || drawingFile
            ? {
                ...errorResult,
                content: [
                  ...errorResult.content,
                  ...drawingFileBlocks(drawingFile),
                  ...apiNotesContentBlocks(apiNotes),
                ],
                structuredContent: {
                  ...errorResult.structuredContent,
                  ...(drawingFile ? { drawingFile } : {}),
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
