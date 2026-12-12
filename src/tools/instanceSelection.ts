import { z } from "zod";

export const instanceIdSchema = z
  .string()
  .regex(/^[0-9a-fA-F]{32}$/)
  .optional()
  .describe(
    "Instance from status if ambiguous."
  );
