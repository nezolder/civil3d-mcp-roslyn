export type Civil3dErrorCategory =
  | "validation"
  | "connection"
  | "transport"
  | "timeout"
  | "compilation"
  | "policy"
  | "drawing"
  | "execution"
  | "unknown";

export type Civil3dErrorSource = "node" | "transport" | "plugin";
export type Civil3dErrorOutcome = "not_started" | "reported_error" | "unknown";

export interface StructuredCivil3dError {
  code: string;
  category: Civil3dErrorCategory;
  message: string;
  source: Civil3dErrorSource;
  outcome: Civil3dErrorOutcome;
  retryable: false;
}

export class Civil3dMcpError extends Error {
  readonly code: string;
  readonly category: Civil3dErrorCategory;
  readonly source: Civil3dErrorSource;
  readonly outcome: Civil3dErrorOutcome;

  constructor(
    code: string,
    message: string,
    category: Civil3dErrorCategory,
    source: Civil3dErrorSource,
    outcome: Civil3dErrorOutcome
  ) {
    super(message);
    this.name = "Civil3dMcpError";
    this.code = code;
    this.category = category;
    this.source = source;
    this.outcome = outcome;
  }

  toStructuredError(): StructuredCivil3dError {
    return {
      code: this.code,
      category: this.category,
      message: this.message,
      source: this.source,
      outcome: this.outcome,
      retryable: false,
    };
  }
}

const CIVIL3D_ERROR_CODE = /^CIVIL3D\.[A-Z0-9_]+$/;

function classifyPluginCode(code: string): {
  category: Civil3dErrorCategory;
  outcome: Civil3dErrorOutcome;
} {
  switch (code) {
    case "CIVIL3D.INVALID_INPUT":
    case "CIVIL3D.WRITE_REJECTED":
      return { category: "validation", outcome: "reported_error" };
    case "CIVIL3D.SANDBOX_VIOLATION":
      return { category: "policy", outcome: "reported_error" };
    case "CIVIL3D.COMPILATION_ERROR":
      return { category: "compilation", outcome: "reported_error" };
    case "CIVIL3D.NO_DRAWING":
      return { category: "drawing", outcome: "reported_error" };
    case "CIVIL3D.API_LOOKUP_UNAVAILABLE":
    case "CIVIL3D.RESULT_UNAVAILABLE":
      return { category: "execution", outcome: "reported_error" };
    case "CIVIL3D.DRAWING_GUARD_REQUIRED":
    case "CIVIL3D.DRAWING_MISMATCH":
      return { category: "drawing", outcome: "not_started" };
    case "CIVIL3D.SAVE_PATH_REQUIRED":
    case "CIVIL3D.DRAWING_READ_ONLY":
    case "CIVIL3D.DRAWING_NOT_CLEAN":
    case "CIVIL3D.DRAWING_FILE_UNREADABLE":
      return { category: "drawing", outcome: "not_started" };
    case "CIVIL3D.UNDO_REFUSED":
      // Something else happened after the write, so Undo was not started.
      return { category: "drawing", outcome: "not_started" };
    case "CIVIL3D.BACKUP_FAILED":
      // Raised before the document lock: the script never ran.
      return { category: "execution", outcome: "not_started" };
    case "CIVIL3D.UNAUTHORIZED":
      // Refused by the listener before anything was looked at or run.
      return { category: "connection", outcome: "not_started" };
    case "CIVIL3D.DRAWING_GUARD_INVALID":
      return { category: "validation", outcome: "not_started" };
    case "CIVIL3D.IDEMPOTENCY_CONFLICT":
    case "CIVIL3D.IDEMPOTENCY_IN_PROGRESS":
    case "CIVIL3D.IDEMPOTENCY_COMPLETED":
    case "CIVIL3D.IDEMPOTENCY_UNCERTAIN":
      return { category: "execution", outcome: "not_started" };
    case "CIVIL3D.COMMIT_UNCERTAIN":
      return { category: "execution", outcome: "unknown" };
    case "CIVIL3D.COMMAND_CONTEXT_TIMEOUT":
      return { category: "timeout", outcome: "not_started" };
    case "CIVIL3D.TIMEOUT":
      // The plugin raises this inside the transaction, before any commit, so
      // the script's changes were rolled back: a definite, reported outcome.
      return { category: "timeout", outcome: "reported_error" };
    case "CIVIL3D.REQUEST_TOO_LARGE":
      return { category: "transport", outcome: "not_started" };
    case "CIVIL3D.RESPONSE_TOO_LARGE":
    case "CIVIL3D.TRANSPORT_ERROR":
      return { category: "transport", outcome: "unknown" };
    case "CIVIL3D.TRANSACTION_FAILED":
    case "CIVIL3D.SAVE_FAILED":
    case "CIVIL3D.RESULT_SERIALIZATION_FAILED":
      return { category: "execution", outcome: "reported_error" };
    default:
      return { category: "execution", outcome: "reported_error" };
  }
}

/**
 * What Civil 3D says when a script fails, where its own words lead the wrong
 * way or name no way out. Each came up several times in daily work.
 */
const KNOWN_CIVIL_MESSAGES: ReadonlyArray<readonly [RegExp, string]> = [
  [
    /count of TargetIds should be greater or equal to 2/i,
    "Hint: this comes from TargetToOption or UseSameSideTarget, which a corridor target only has when two or more " +
      "objects are assigned to it (UseSameSideTarget only for an offset target). Look at TargetIds.Count first, " +
      "also when reading. Recipes: corridor_target_audit reads the targets, set_corridor_region_targets sets them.",
  ],
  [
    /use ExtentsBoundariesPoints\(\) instead/i,
    "Hint: the API has no ExtentsBoundariesPoints. When the boundary's IsCorridorExtents is true, call " +
      "GetExtentsBoundaries(), which gives one Point3d[] for each closed outline; otherwise PolygonPoints().",
  ],
  [
    /Retrieve attribute failed/i,
    "Hint: Civil 3D could not give one property of an object. Seen with the names of parts, parts lists, labels and " +
      "references, most often in a drawing read with drawingFile, and with alignment entities or PVIs that the same " +
      "script had just changed. Read such a property in its own try/catch or return the handle instead of the name; " +
      "read changed geometry in the next call.",
  ],
  [
    /not remove the first or the last PVI/i,
    "Hint: Civil 3D keeps the first and the last PVI of a profile; change their station or elevation instead of " +
      "removing them. The recipe edit_design_profile_pvis edits PVIs and checks the result.",
  ],
];

/**
 * Advice added to a plugin message when it points to a known Civil 3D
 * situation. Kept on the server, so it also reaches older plugins.
 */
export function pluginErrorHint(code: string, message: string): string | undefined {
  if (code === "CIVIL3D.COMMAND_CONTEXT_TIMEOUT" && message.includes("takes no command until it is closed")) {
    // Behind a held operation the next call depends on how that one ended.
    if (message.includes("The operation before it")) {
      return (
        "Hint: tell the user now which window it is and what it says; they have to answer it in Civil 3D, do not press " +
        "its buttons yourself. Queue nothing more. Then find out with action 'status' and a read how the operation " +
        "before this one ended, before anything is sent again."
      );
    }
    return (
      "Hint: nothing was run. Tell the user which window it is and what it asks; they have to answer it in " +
      "Civil 3D, do not press its buttons yourself. Then send the call again once."
    );
  }
  // The message itself says what to do instead; the usual advice to use Undo by hand can end Civil 3D.
  if (code === "CIVIL3D.UNDO_REFUSED" && !message.includes("Do not press Undo")) {
    return (
      "Hint: nothing was undone. Change the drawing back with a new write, or ask the user, who can use the backup " +
      "copy or Undo in Civil 3D (Undo not past a change of a surface: that can end Civil 3D)."
    );
  }
  if (code === "CIVIL3D.COMMAND_CONTEXT_TIMEOUT" && !message.includes("C3DMCPRESET")) {
    return (
      "Hint: Civil 3D was busy: a running command, an open dialog, a data shortcut sync, or the moment " +
      "right after a save. An open dialog, such as a security prompt about loading a file from an untrusted " +
      "folder (which a command queued by an earlier script can raise), stops every call until the user " +
      "answers it in Civil 3D. Otherwise ask the user to press Esc or click into the drawing. Then send the " +
      "call again once; do not resend it in a loop."
    );
  }
  if (code === "CIVIL3D.SAVE_FAILED") {
    if (message.includes("it was not tried")) {
      return (
        "Hint: The change is in the open drawing only, and the file is as it was. Write nothing more into this drawing " +
        "and do not close it before the user has decided: closing it without saving gives up everything since the last save."
      );
    }
    const cause = /eFileAccessErr/i.test(message)
      ? " File contention is one possible cause of eFileAccessErr. Inspect Civil's command history for object or write errors." +
        " An \"error writing/closing file\" dialog can block Civil 3D: ask the user to close it. The safe way on is to" +
        " close the drawing without saving and open it again. In one reported case AUDIT with fixing errors on and a save" +
        " by hand (Ctrl+S) worked; then compare the saved file with the drawing." +
        " Do not erase objects to get the save through: after a failed save, erasing a corridor also took its alignment," +
        " profile, assembly and sample lines."
      : "";
    return (
      "Hint: The in-memory change may be absent from the file. Do not close the drawing or repeat the change." +
      cause + " Check the receipt and preserve the open drawing before arranging a save."
    );
  }
  if (code === "CIVIL3D.TRANSACTION_FAILED" && /eNotOpenForWrite/i.test(message)) {
    return (
      "Hint: eNotOpenForWrite means the script changed an object, or called a method that needs write " +
      "access, on an object opened for read. Open it with OpenMode.ForWrite in civil3d_execute; use " +
      "preview: true to try it without keeping anything."
    );
  }
  if (
    code === "CIVIL3D.TRANSACTION_FAILED" &&
    (/Autodesk\.Civil\.PointNotOnEntityException/.test(message) ||
      /System\.ArgumentException[^:]*: Value does not fall within the expected range/.test(message))
  ) {
    return (
      "Hint: with Alignment.StationOffset, Alignment.PointLocation or Profile.ElevationAt this is most often " +
      "a station or point outside the object's range. Read StartingStation and EndingStation first and skip " +
      "or clamp what lies outside; StationOffset also throws for a point that cannot be projected onto the " +
      "alignment (before its start or beyond its end), so catch the exception for such points."
    );
  }
  if (code === "CIVIL3D.TRANSACTION_FAILED") {
    const known = KNOWN_CIVIL_MESSAGES.find(([pattern]) => pattern.test(message));
    if (known) return known[1];
  }
  if (/eAtMaxReaders/.test(message)) {
    return (
      "Hint: eAtMaxReaders means an object was open for reading too many times at once. It was seen when a " +
      "profile was changed point by point in separate transactions and during large corridor writes with an " +
      "add-in loaded that reads the drawing in the background (guide topic corridors, recipe loaded_addins). " +
      "Check the receipt; do not resend the write. Change a profile in one transaction."
    );
  }
  if (code === "CIVIL3D.COMPILATION_ERROR" && /CS0118: 'Subassembly' is a namespace/.test(message)) {
    return (
      "Hint: a loaded subassembly library defines a namespace named Subassembly. Write the type in full, " +
      "Autodesk.Civil.DatabaseServices.Subassembly, and send the corrected code; nothing ran."
    );
  }
  return undefined;
}

export function civil3dErrorFromPlugin(error: unknown): Civil3dMcpError {
  const candidate =
    typeof error === "object" && error !== null
      ? (error as Record<string, unknown>)
      : undefined;
  const code =
    typeof candidate?.code === "string" && CIVIL3D_ERROR_CODE.test(candidate.code)
      ? candidate.code
      : "CIVIL3D.PLUGIN_ERROR";
  const pluginMessage =
    typeof candidate?.message === "string" && candidate.message.length > 0
      ? candidate.message
      : "Unknown error from Civil 3D plugin";
  const hint = pluginErrorHint(code, pluginMessage);
  const message = hint ? `${pluginMessage} ${hint}` : pluginMessage;
  const classification = classifyPluginCode(code);

  return new Civil3dMcpError(
    code,
    message,
    classification.category,
    "plugin",
    classification.outcome
  );
}

export function normalizeCivil3dError(error: unknown): Civil3dMcpError {
  if (error instanceof Civil3dMcpError) return error;

  return new Civil3dMcpError(
    "CIVIL3D.UNKNOWN_ERROR",
    error instanceof Error ? error.message : String(error),
    "unknown",
    "node",
    "unknown"
  );
}

export function createStructuredToolErrorResult(
  error: unknown,
  legacyPrefix = ""
) {
  const normalized = normalizeCivil3dError(error);
  return {
    content: [
      {
        type: "text" as const,
        text: `${legacyPrefix}${normalized.message}`,
      },
    ],
    structuredContent: {
      schema_version: "civil3d-mcp-error/v1",
      ok: false,
      error: normalized.toStructuredError(),
    },
    isError: true as const,
  };
}
