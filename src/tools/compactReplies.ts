import * as path from "path";
import type { InstanceStatus, LastWrite, OpenDrawing } from "../utils/ConnectionManager.js";

/**
 * Shorter forms of the replies the server itself shapes: status, the write
 * receipt and api_lookup. Every reply stays in the assistant's context for
 * the rest of a session, so fields it does not act on (time stamps, ports,
 * process ids, the file size, data repeated from the request) are left out.
 * The fields a decision rests on are always kept: the drawing identity, the
 * running operation, the build match, the plugin's features, and the
 * receipt's committed, saved, dbmodBefore, dbmodAfter, backupPath and changes.
 * A DBMOD with any bit other than 1 (objects) comes with its meaning spelled
 * out (dbmodMeaning, dbmodBeforeMeaning, dbmodAfterMeaning), so that a
 * view-only mark is not taken for unsaved objects and the other way round.
 */

// ---------------------------------------------------------------------------
// status

interface FullStatus {
  server: {
    version: string;
    commit: string;
    dirty: boolean | null;
    skillCount: number;
    runByNameCount: number;
    resultFiles?: boolean;
    [key: string]: unknown;
  };
  instances: InstanceStatus[];
  warnings: string[];
  guide: string;
}

/**
 * The status as the assistant needs it: which instance, which drawing,
 * whether something runs, whether the builds match and what the plugin can
 * do. `view: "full"` keeps the whole reply for tools and diagnostics.
 */
export function compactStatus(status: FullStatus): Record<string, unknown> {
  const server = status.server;
  return {
    server: {
      version: server.version,
      commit: server.commit,
      // Only a build from a folder with uncommitted changes is called out.
      ...(server.dirty === true ? { dirty: true } : {}),
      skillCount: server.skillCount,
      runByNameCount: server.runByNameCount,
      // Said only when off: then SaveTable answers inline and nothing is written.
      ...(server.resultFiles === false ? { resultFiles: false } : {}),
    },
    instances: status.instances.map(compactInstance),
    warnings: status.warnings,
    guide: status.guide,
  };
}

function compactInstance(instance: InstanceStatus): Record<string, unknown> {
  const compact: Record<string, unknown> = { instanceId: instance.instanceId };
  // A matching build needs no detail; a different or unknown one is shown in full.
  if (instance.buildMatchesServer !== true) compact.pluginBuild = instance.pluginBuild;
  compact.buildMatchesServer = instance.buildMatchesServer;
  // The plugin is built for .NET 8; a Civil 3D update can run it on a later one.
  if (instance.runtime && !instance.runtime.startsWith(".NET 8.")) compact.runtime = instance.runtime;
  if (instance.authorized === false) compact.authorized = false;
  if (instance.tokenRequired === false) compact.tokenRequired = false;
  compact.activeDrawingKnown = instance.activeDrawingKnown;

  const open = instance.openDrawings;
  const activeEntry = open?.find((drawing) => drawing.isActive);
  const active = instance.activeDrawing;
  const activeMeaning = active ? unusualDbmod(active.dbmod) : undefined;
  compact.activeDrawing = active
    ? {
        ...withoutEmptyPrompt(active),
        ...(activeMeaning ? { dbmodMeaning: activeMeaning } : {}),
        ...(activeEntry?.isReadOnly === true ? { isReadOnly: true } : {}),
      }
    : active;
  // The active drawing is already above; only the others are listed again.
  if (open) compact.otherOpenDrawings = open.filter((drawing) => !drawing.isActive).map(compactOpenDrawing);
  if (instance.openDrawingsTruncated) compact.openDrawingsTruncated = true;

  // Said only when there is something to say.
  if (instance.blockingWindow) compact.blockingWindow = instance.blockingWindow;
  if (instance.notResponding) compact.notResponding = true;
  if (instance.lastWrite) compact.lastWrite = compactLastWrite(instance.lastWrite);

  compact.operationInProgress = instance.operationInProgress;
  if (instance.operationInProgress && instance.authorized !== false) {
    for (const field of ["currentOperation", "operationStage", "operationElapsedMs", "stageElapsedMs"] as const) {
      if (instance[field] !== undefined) compact[field] = instance[field];
    }
  }
  compact.queueDepth = instance.queueDepth;
  if (instance.writeStatus) compact.writeStatus = instance.writeStatus;
  compact.features = instance.features;
  return compact;
}

function withoutEmptyPrompt(drawing: NonNullable<InstanceStatus["activeDrawing"]>): Record<string, unknown> {
  const { commandPrompt, ...rest } = drawing;
  return commandPrompt ? { ...rest, commandPrompt } : rest;
}

/** What undoWriteId needs, and the reason only when the write cannot be undone any more. */
function compactLastWrite(write: LastWrite): Record<string, unknown> {
  return {
    writeId: write.writeId,
    ...(write.description ? { description: write.description } : {}),
    undoable: write.undoable,
    ...(write.reason ? { reason: write.reason } : {}),
  };
}

function compactOpenDrawing(drawing: OpenDrawing): Record<string, unknown> {
  return {
    databaseFilename: drawing.databaseFilename,
    fingerprintGuid: drawing.fingerprintGuid,
    ...(drawing.isReadOnly === true ? { isReadOnly: true } : {}),
  };
}

// ---------------------------------------------------------------------------
// receipt

interface DrawingIdentity {
  databaseFilename: string;
  fingerprintGuid: string;
}

/**
 * The receipt without what the caller already knows or does not act on:
 * the drawing block when it names the drawing the call asked for in
 * expectedDrawing, the file size, empty (null) fields, `preview` and
 * `backupReused` when false, and a `saveSettle` block that found the drawing
 * clean without an extra save. Anything unusual stays: another drawing, a
 * reused backup, an extra save, a stopped settle step.
 */
export function compactReceipt(
  receipt: Record<string, unknown>,
  expectedDrawing: DrawingIdentity | undefined
): Record<string, unknown> {
  const compact: Record<string, unknown> = {};
  for (const [key, value] of Object.entries(receipt)) {
    if (value === undefined || (value === null && key !== "committed")) continue;
    if (key === "fileBytes") continue;
    if ((key === "preview" || key === "backupReused") && value === false) continue;
    if (key === "drawing" && expectedDrawing && sameDrawing(value, expectedDrawing)) continue;
    if (key === "saveSettle" && isQuietSettle(value)) continue;
    compact[key] = value;
    if (key === "dbmodBefore" || key === "dbmodAfter") {
      const meaning = unusualDbmod(value);
      if (meaning) compact[`${key}Meaning`] = meaning;
    }
  }
  return compact;
}

// ---------------------------------------------------------------------------
// DBMOD

/** The bits of the DBMOD system variable, as AutoCAD documents them. */
const DBMOD_BITS: ReadonlyArray<readonly [number, string]> = [
  [1, "objects"],
  [4, "variables"],
  [8, "window"],
  [16, "view"],
  [32, "fields"],
];

/**
 * What a nonzero DBMOD says has changed since the last save, for example
 * "view" for 16 or "objects, view" for 17. Only bit 1 means drawing objects
 * changed; a list of changed objects that is empty does not make the other
 * bits go away. Undefined for 0 and for anything that is not a whole number.
 */
export function describeDbmod(value: unknown): string | undefined {
  if (typeof value !== "number" || !Number.isSafeInteger(value) || value <= 0) return undefined;
  const parts: string[] = [];
  let rest = value;
  for (const [bit, name] of DBMOD_BITS) {
    if ((rest & bit) !== 0) {
      parts.push(name);
      rest &= ~bit;
    }
  }
  for (let bit = 1; rest !== 0 && bit <= 0x40000000; bit *= 2) {
    if ((rest & bit) !== 0) {
      parts.push(`bit ${bit}`);
      rest &= ~bit;
    }
  }
  return parts.join(", ");
}

/** The meaning of a DBMOD that is more than the plain object mark 1; 0 and 1 need none. */
function unusualDbmod(value: unknown): string | undefined {
  return value === 1 ? undefined : describeDbmod(value);
}

/** Same comparison as the plugin's guard: path case-insensitive, fingerprint as a GUID. */
export function sameDrawing(value: unknown, expected: DrawingIdentity): boolean {
  if (typeof value !== "object" || value === null) return false;
  const actual = value as Record<string, unknown>;
  if (typeof actual.databaseFilename !== "string" || typeof actual.fingerprintGuid !== "string") return false;
  const actualGuid = normalizeGuid(actual.fingerprintGuid);
  return (
    normalizePath(actual.databaseFilename) === normalizePath(expected.databaseFilename) &&
    actualGuid !== null &&
    actualGuid === normalizeGuid(expected.fingerprintGuid)
  );
}

function normalizePath(value: string): string {
  if (value === "") return "";
  const normalized = path.win32.normalize(value).toLowerCase();
  return normalized.length > 3 ? normalized.replace(/\\+$/, "") : normalized;
}

function normalizeGuid(value: string): string | null {
  const hex = value.replace(/[{}()-]/g, "").toLowerCase();
  return /^[0-9a-f]{32}$/.test(hex) ? hex : null;
}

function isQuietSettle(value: unknown): boolean {
  if (typeof value !== "object" || value === null) return false;
  const settle = value as Record<string, unknown>;
  return (
    settle.clean === true &&
    settle.extraSaves === 0 &&
    settle.stopped === undefined &&
    settle.saveError === undefined
  );
}

// ---------------------------------------------------------------------------
// api_lookup

interface ApiLookupItem {
  assembly: string;
  type: string;
  member?: string | null;
}

/**
 * Members grouped under their type, so that the assembly and the full type
 * name are written once per type instead of once per member. The order is the
 * plugin's ranking: a type appears where its first match ranked, its members
 * in rank order. A group without members is a match on the type itself.
 * A reply of another shape (another plugin build) is passed on unchanged.
 */
export function groupApiLookup(result: unknown): unknown {
  if (typeof result !== "object" || result === null) return result;
  const reply = result as Record<string, unknown>;
  const items = reply.results;
  if (!Array.isArray(items) || !items.every(isApiLookupItem)) return result;

  const groups = new Map<string, { assembly: string; type: string; members: string[] }>();
  for (const item of items) {
    const key = `${item.assembly}\u0000${item.type}`;
    let group = groups.get(key);
    if (!group) {
      group = { assembly: item.assembly, type: item.type, members: [] };
      groups.set(key, group);
    }
    if (typeof item.member === "string") group.members.push(item.member);
  }

  const { results: _results, ...rest } = reply;
  return {
    ...rest,
    types: [...groups.values()].map((group) =>
      group.members.length > 0 ? group : { assembly: group.assembly, type: group.type }
    ),
  };
}

function isApiLookupItem(value: unknown): value is ApiLookupItem {
  if (typeof value !== "object" || value === null) return false;
  const item = value as Record<string, unknown>;
  return (
    typeof item.assembly === "string" &&
    typeof item.type === "string" &&
    (item.member === null || item.member === undefined || typeof item.member === "string")
  );
}
