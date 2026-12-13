import { z } from "zod";

const GUID_BODY =
  "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}";
const GUID_PATTERN = new RegExp(
  `^(?:[0-9a-fA-F]{32}|${GUID_BODY}|\\{${GUID_BODY}\\}|\\(${GUID_BODY}\\))$`
);

export const expectedDrawingSchema = z
  .object({
    databaseFilename: z.string().describe(
      "Full active path. Empty only if unnamed."
    ),
    fingerprintGuid: z.string().regex(GUID_PATTERN).describe(
      "Fingerprint of that same database."
    ),
  })
  .strict()
  .describe("Active drawing from status or identity query. Checked before execution.");
