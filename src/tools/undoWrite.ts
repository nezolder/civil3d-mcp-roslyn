import { z } from "zod";
import { Civil3dMcpError } from "../errors/structuredError.js";

/** Plugin ability behind undoWriteId. */
export const UNDO_FEATURE = "undoWrite";

export const undoWriteIdSchema = z
  .string()
  .regex(/^[0-9a-f]{32}$/i)
  .optional()
  .describe("Instead of code: undo this write, the last one here (receipt.writeId or lastWrite in status).");

/** Inputs that describe a script or its trial; an undo runs neither. */
const SCRIPT_INPUTS = [
  "code",
  "skill",
  "params",
  "preview",
  "changeItems",
  "idempotencyKey",
  "timeoutSeconds",
] as const;

/** An undo takes the drawing and the write inputs of a normal call, and nothing that belongs to a script. */
export function checkUndoInputs(args: Record<string, unknown>): void {
  const unfit = SCRIPT_INPUTS.filter((name) => args[name] !== undefined);
  if (unfit.length > 0) {
    throw invalid(`undoWriteId takes back an earlier write and runs no script; leave out ${unfit.join(", ")}.`);
  }
  if (args.expectedDrawing === undefined) {
    throw invalid("undoWriteId needs expectedDrawing, the drawing the write was made in.");
  }
}

function invalid(message: string): Civil3dMcpError {
  return new Civil3dMcpError("CIVIL3D.INVALID_INPUT", message, "validation", "node", "not_started");
}
