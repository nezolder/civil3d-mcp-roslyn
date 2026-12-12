import { z } from "zod";

export const idempotencyKeySchema = z.string().min(1).max(128).regex(/^[A-Za-z0-9._:-]+$/).optional();

export interface WriteLookup {
  instanceId: string;
  idempotencyKey: string;
}

// Keep only the small set of fields retained by IdempotencyRegistry. In particular
// a missing, contradictory or older answer cannot become a negative commit result.
const reserved = z.object({
  writeId: z.string().regex(/^[0-9a-f]{32}$/i),
  drawing: z.object({
    databaseFilename: z.string().min(1).max(32767),
    fingerprintGuid: z.string().regex(/^\{[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}\}$/i),
  }),
  saveRequested: z.boolean(),
});
const finished = reserved.extend({
  saved: z.boolean().nullable(),
  hadError: z.boolean(),
  finishedAtUtc: z.iso.datetime({ offset: true }),
  dbmodAfter: z.number().int().nullable(),
  settledClean: z.boolean().nullable(),
});
const response = z.discriminatedUnion("state", [
  z.object({ state: z.literal("notRetained") }),
  reserved.extend({ state: z.literal("pending"), committed: z.null(), saved: z.null() }),
  finished.extend({ state: z.literal("committed"), committed: z.literal(true) }),
  finished.extend({ state: z.literal("uncertain"), committed: z.null() }),
]);

export type WriteStatus = z.infer<typeof response> | { state: "unavailable" };

export function readWriteStatus(value: unknown): WriteStatus {
  const parsed = response.safeParse(value);
  return parsed.success ? parsed.data : { state: "unavailable" };
}
