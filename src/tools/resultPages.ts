import { z } from "zod";
import { Civil3dMcpError } from "../errors/structuredError.js";
import { withApplicationConnection } from "../utils/ConnectionManager.js";

const fieldName = z.string().min(1).max(128).refine((value) => value.trim() !== "");
const range = z.strictObject({ min: z.number().optional(), max: z.number().optional() })
  .refine(({ min, max }) => min !== undefined || max !== undefined)
  .refine(({ min, max }) => min === undefined || max === undefined || min <= max);
const criterion = z.union([z.string().max(512), z.number(), z.boolean(), z.null(), range]);
const slice = z.strictObject({
  collection: fieldName.optional(),
  offset: z.number().int().min(0).max(1_000_000).optional(),
  select: z.array(fieldName).min(1).max(64).refine((items) => new Set(items).size === items.length).optional(),
  where: z.record(fieldName, criterion).refine((v) => Object.keys(v).length > 0 && Object.keys(v).length <= 8).optional(),
});

/** Use the actual reference from SaveTable or fullResult. No client file names. */
export async function readResultPage(
  args: { resultRef?: string; instanceId?: string; limit?: number; slice?: Record<string, unknown> },
  signal?: AbortSignal
): Promise<unknown> {
  const match = /^([a-f0-9]{32})\.[a-f0-9]{32}$/.exec(args.resultRef ?? "");
  const selected = slice.safeParse(args.slice ?? {});
  const limit = args.limit ?? 20;
  if (!match || (args.instanceId && args.instanceId.toLowerCase() !== match[1])) {
    throw invalid("Use an unchanged resultRef, in the original Civil 3D session.");
  }
  if (!selected.success || !Number.isInteger(limit) || limit < 1 || limit > 200) {
    throw invalid("Use limit 1..200 and slice with optional collection, offset, select and where. See guide topic results.");
  }
  return withApplicationConnection(
    (client) => client.sendCommand("readResultPage",
      { resultRef: args.resultRef, ...selected.data, limit }, undefined, undefined, signal),
    { instanceId: match[1], requiredFeatures: ["resultPages"], signal }
  );
}

function invalid(message: string) {
  return new Civil3dMcpError("CIVIL3D.INVALID_INPUT", message, "validation", "node", "not_started");
}
