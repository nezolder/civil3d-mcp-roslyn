#!/usr/bin/env node
// Finds the display component of a Civil 3D style that cannot be read. Reading the wrong one ends
// Civil 3D without an error that a script could catch, so every read is written to a log first:
// after a crash the last line of <out>/style-components.log names it. Only reads; the file given
// with --file is read from disk and never opened. Use a copy.
//
//   npm run build
//   node scripts/live-checks/style-components.mjs --port <port> --drawing <mcp_smoke*.dwg> --out <folder> --file <copy of a .dwg> [--skip "ProfileViewStyles|GetDisplayStylePlan|ProfileHatch,..."] [--only info,components,recipe]
//   node scripts/live-checks/style-components.mjs --bodies <folder>   (only writes the C# bodies, for the check in tests/skills)
//
// Start it again in a fresh Civil 3D with the component found given in --skip, to see whether more follow.
import path from "node:path";
import { parseArguments, runCheck, STYLES } from "./harness.mjs";

const NAME = "style-components";
const BODIES = {
  styles: STYLES,

  info: ["query", `var styles = CivilDoc.Styles;
return new { version = Database.OriginalFileVersion.ToString(), maintenance = Database.OriginalFileMaintenanceVersion, savedBy = Database.OriginalFileSavedByVersion.ToString(), lastSaved = Database.LastSavedAsVersion.ToString(),
    profileViews = styles.ProfileViewStyles.Cast<ObjectId>().Select(id => (Autodesk.Civil.DatabaseServices.Styles.StyleBase)Transaction.GetObject(id, OpenMode.ForRead))
        .Select(s => new { s.Name, s.DateCreated, s.DateModified, extension = !s.ExtensionDictionary.IsNull }).ToList() };`],

  components: ["query", `void Note(string text) => System.IO.File.AppendAllText(@"$log", text);
var skip = new HashSet<string>(StringComparer.Ordinal) { $skip };
var kind = typeof(Autodesk.Civil.DatabaseServices.Styles.DisplayStyle);
var read = 0;
foreach (var property in CivilDoc.Styles.GetType().GetProperties().Where(p => typeof(Autodesk.Civil.DatabaseServices.Styles.StyleCollectionBase).IsAssignableFrom(p.PropertyType)).OrderBy(p => p.Name, StringComparer.Ordinal))
{
    var list = (Autodesk.Civil.DatabaseServices.Styles.StyleCollectionBase)property.GetValue(CivilDoc.Styles);
    foreach (ObjectId id in list)
    {
        var style = (Autodesk.Civil.DatabaseServices.Styles.StyleBase)Transaction.GetObject(id, OpenMode.ForRead);
        foreach (var method in style.GetType().GetMethods().Where(m => m.ReturnType == kind).OrderBy(m => m.Name, StringComparer.Ordinal))
        {
            var inputs = method.GetParameters();
            if (inputs.Length > 1 || (inputs.Length == 1 && !inputs[0].ParameterType.IsEnum)) continue;
            foreach (var value in inputs.Length == 0 ? new object[] { "" } : Enum.GetValues(inputs[0].ParameterType).Cast<object>())
            {
                var what = property.Name + "|" + method.Name + "|" + value;
                if (skip.Contains(what)) continue;
                Note("\\n" + what + "|" + style.Name + "|");
                try
                {
                    var display = (Autodesk.Civil.DatabaseServices.Styles.DisplayStyle)method.Invoke(style, inputs.Length == 0 ? new object[0] : new[] { value });
                    Note(display == null ? "null" : "got ");
                    if (display != null) Note(display.Visible ? "visible" : "hidden");
                    read++;
                }
                catch (System.Reflection.TargetInvocationException ex) { Note("error " + ex.InnerException?.GetType().Name + " " + ex.InnerException?.Message); }
            }
        }
    }
}
Note("\\nEND");
return read;`],
};

const options = parseArguments({ name: NAME, groups: ["info", "components", "recipe"], own: { file: undefined, skip: "" }, bodies: BODIES, sample: { surface: "X", log: "C:\\x.log", skip: '"a|b|c"' } });
if (!options.file) {
  console.error("Give the drawing to read with --file.");
  process.exit(2);
}

await runCheck({ name: NAME, bodies: BODIES, options, prefix: "MCP_Style" }, async (live) => {
  const { step, note } = live;
  const inFile = async (args) => live.payload(await live.call("civil3d_query", { drawingFile: options.file, timeoutSeconds: 300, ...args }));
  if (options.groups.includes("info")) await note("I1 the file", () => inFile({ code: live.code("info") }));
  if (options.groups.includes("components"))
    await step("C1 every component, one by one", async () => {
      const read = await inFile({ code: live.code("components", { log: path.join(options.out, `${NAME}.log`), skip: options.skip.split(",").filter(Boolean).map((item) => `"${item.trim()}"`).join(", ") }) });
      return [read > 0, { read }];
    });
  // The recipe reads the same components in another order, together with the ones of the smoke drawing.
  if (options.groups.includes("recipe"))
    for (const families of [["profileView"], undefined]) await step(`R1 compare_with_template, ${families ? families[0] : "everything"}`, async () => {
      const data = await inFile({ skill: "compare_with_template", params: { templatePath: options.drawing, limit: 1, countObjects: false, ...(families ? { parts: ["civilStyles"], families } : {}) } });
      return [data.success === true, { status: data.status, totals: data.totals, unreadable: data.unreadable }];
    });
});
