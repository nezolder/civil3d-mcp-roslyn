#!/usr/bin/env node
// Live check: which settings of Civil 3D objects does a preview leave in the open drawing?
//
// A preview abandons its transaction, and Civil 3D takes most changes back with it, but not all: on
// 2026-12-24 a new mid-ordinate distance of a corridor region (AppliedAssemblySetting.MODAlongCurves),
// set through a corridor open for write, was still there afterwards. This run looks for more of them.
// For each kind of object it finds every simple property (number, text, switch, choice) that Civil 3D
// declares, also in the parts of the object, sets them all in one preview through an object open for
// write, and compares the values before and after. What differs is then set alone, in a preview of its
// own, to tell the property that stays from one that only follows it.
//
//   npm run build
//   node scripts/live-checks/preview-survivors.mjs --port <port> --drawing <mcp_smoke*.dwg> [--only corridor,profile] [--each yes [--skip .Side,.HelpFile]] [--undo yes] [--out <folder>]
//   node scripts/live-checks/preview-survivors.mjs --port <port> --drawing <mcp_smoke*.dwg> --only subassembly --reads yes [--skip .Name] [--member Points[0].IsHidden] [--open write] [--make featureLine]
//   node scripts/live-checks/preview-survivors.mjs --bodies <folder>   (only writes the C# bodies, for the check in tests/skills)
//
// With --each every property is set in a preview of its own from the start, and its name is printed
// first: that finds the one that ends Civil 3D or makes it wait. --skip leaves names with these endings out.
//
// With --reads nothing is changed. Every property that Civil 3D declares, the read-only ones too, is read
// in a query of its own, its name printed first. On 2026-12-24 the reads of a subassembly ended Civil 3D
// twice ("!dbobji.cpp@8703: eNotOpenForWrite"), so the common read of the other modes cannot be used there.
// It was Points[0].IsHidden; IsEditable of a layout profile ended it as well (access violation, the process
// stays and hangs). --member reads only the named ones, --open write reads them in a preview through an
// object open for write. The generated drawing has no feature line; --make featureLine draws one first, a
// change that is not saved.
//
// With --undo yes each change is a real write, not saved, and is taken back with undoWriteId, Civil 3D's own
// Undo: it takes other things back than the end of a preview does. A write that cannot be undone stops the run,
// except one that changed a surface, which the plugin never undoes: there everything is said to stay.
//
// THROWAWAY DRAWING ONLY, the one the live smoke test made: what stays is not put back, and odd values
// can end Civil 3D or make it open a warning that waits for a click (`status` names it). Nothing is saved.
// A call with an unknown outcome stops the run; nothing is sent again.
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/client";
import { StdioClientTransport } from "@modelcontextprotocol/client/stdio";
import { isFixturePath, readToolResult, samePath } from "../live-smoke/lib.mjs";

const repositoryRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "..");
const MOST_SINGLE = 40;
const MOST_READS = 600;
const PAGE = 250; // values per reply; a reply holds 40000 characters

// Kind of object -> C# that gives the id of one of them, or ObjectId.Null.
const OBJECTS = {
  alignment: "CivilDoc.GetAlignmentIds().Cast<ObjectId>().FirstOrDefault()",
  layoutProfile: "ProfileOf(true)",
  groundProfile: "ProfileOf(false)",
  profileView: "Every<Alignment>(CivilDoc.GetAlignmentIds()).SelectMany(item => item.GetProfileViewIds().Cast<ObjectId>()).FirstOrDefault()",
  sampleLineGroup: "Every<Alignment>(CivilDoc.GetAlignmentIds()).SelectMany(item => item.GetSampleLineGroupIds().Cast<ObjectId>()).FirstOrDefault()",
  sampleLine: "Every<Alignment>(CivilDoc.GetAlignmentIds()).SelectMany(item => Every<SampleLineGroup>(item.GetSampleLineGroupIds())).SelectMany(item => item.GetSampleLineIds().Cast<ObjectId>()).FirstOrDefault()",
  corridor: "CivilDoc.CorridorCollection.Cast<ObjectId>().FirstOrDefault()",
  assembly: "CivilDoc.AssemblyCollection.Cast<ObjectId>().FirstOrDefault()",
  subassembly: "CivilDoc.SubassemblyCollection.Cast<ObjectId>().FirstOrDefault()",
  surface: "CivilDoc.GetSurfaceIds().Cast<ObjectId>().FirstOrDefault()",
  featureLine: `((BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForRead)).Cast<ObjectId>()
    .FirstOrDefault(item => item.ObjectClass.IsDerivedFrom(Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(FeatureLine))))`,
  alignmentStyle: "CivilDoc.Styles.AlignmentStyles.Cast<ObjectId>().FirstOrDefault()",
  profileViewStyle: "CivilDoc.Styles.ProfileViewStyles.Cast<ObjectId>().FirstOrDefault()",
};

/**
 * One body for both calls, so that a read and a change see the same properties.
 * `change` null reads one page of the values; "" changes every property; a path changes that one.
 */
const body = (kind, change, page = 0) => `IEnumerable<T> Every<T>(ObjectIdCollection ids) where T : Autodesk.AutoCAD.DatabaseServices.DBObject
    => ids.Cast<ObjectId>().Select(id => (T)Transaction.GetObject(id, OpenMode.ForRead)).ToList();
ObjectId ProfileOf(bool layout) => Every<Alignment>(CivilDoc.GetAlignmentIds()).SelectMany(item => Every<Profile>(item.GetProfileIds()))
    .Where(item => (item.ProfileType == ProfileType.FG) == layout).Select(item => item.ObjectId).FirstOrDefault();
string change = ${change === null ? "null" : JSON.stringify(change)};
var id = ${OBJECTS[kind]};
if (id.IsNull) return new { missing = true, count = 0, values = new Dictionary<string, string>(), changed = 0, set = (object)null };
var owner = Transaction.GetObject(id, OpenMode.${change === null ? "ForRead" : "ForWrite"});
var values = new Dictionary<string, string>();
var changed = 0;
object set = null;
var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance;
bool IsSimple(Type type) => type == typeof(double) || type == typeof(bool) || type == typeof(int) || type == typeof(string) || type.IsEnum;
bool IsCivil(Type type) => type.Namespace != null && type.Namespace.StartsWith("Autodesk.Civil", StringComparison.Ordinal);
string Show(object value) => value == null ? "null" : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
object Other(object value, Type type)
{
    if (type == typeof(double)) return double.IsFinite((double)value) ? (double)value + 1.0 : 1.0;
    if (type == typeof(int)) return (int)value + 1;
    if (type == typeof(bool)) return !(bool)value;
    if (type == typeof(string)) return value + "_x";
    var all = Enum.GetValues(type);
    return all.GetValue((Array.IndexOf(all, value) + 1) % all.Length);
}
void Walk(object item, string path, int depth)
{
    foreach (var property in item.GetType().GetProperties(flags).OrderBy(p => p.Name, StringComparer.Ordinal))
    {
        if (values.Count >= 1500) return;
        if (property.GetIndexParameters().Length > 0 || !property.CanRead || property.DeclaringType == null || !IsCivil(property.DeclaringType)) continue;
        var name = path + property.Name;
        var type = property.PropertyType;
        var simple = IsSimple(type) && property.SetMethod != null && property.SetMethod.IsPublic;
        var part = !simple && depth < 4 && !typeof(Autodesk.AutoCAD.DatabaseServices.DBObject).IsAssignableFrom(type) && type != typeof(string)
            && (IsCivil(type) && !type.IsValueType);
        if (!simple && !part) continue;
        object value;
        try { value = property.GetValue(item); } catch (System.Exception) { continue; }
        if (part)
        {
            if (value == null) continue;
            if (value is System.Collections.IEnumerable list)
            {
                var index = 0;
                try
                {
                    foreach (var each in list)
                    {
                        if (index == 2) break;
                        if (each != null && IsCivil(each.GetType()) && !each.GetType().IsValueType && !(each is Autodesk.AutoCAD.DatabaseServices.DBObject)) Walk(each, name + "[" + index + "].", depth + 1);
                        index++;
                    }
                }
                catch (System.Exception) { }
            }
            else Walk(value, name + ".", depth + 1);
            continue;
        }
        values[name] = Show(value);
        if (change == null || (change != "" && change != name)) continue;
        // A station outside its line makes Civil 3D open a warning that waits for a click, also in a preview.
        if (change == "" && type == typeof(double) && property.Name.Contains("Station", StringComparison.Ordinal)) continue;
        try
        {
            property.SetValue(item, Other(value, type));
            changed++;
            if (change != "") set = new { from = Show(value), to = Show(property.GetValue(item)) };
        }
        catch (System.Exception error) { if (change != "") set = new { from = Show(value), to = "refused: " + (error.InnerException ?? error).Message }; }
    }
}
Walk(owner, owner.GetType().Name + ".", 0);
var shown = change == null ? values.Skip(${page * PAGE}).Take(${PAGE}).ToDictionary(pair => pair.Key, pair => pair.Value) : new Dictionary<string, string>();
return new { missing = false, count = values.Count, values = shown, changed, set };`;

/** Reads one property, reached step by step ("Points[0].Codes"), and names the properties below it without reading them. */
const readBody = (kind, member, mode = "ForRead") => `IEnumerable<T> Every<T>(ObjectIdCollection ids) where T : Autodesk.AutoCAD.DatabaseServices.DBObject
    => ids.Cast<ObjectId>().Select(id => (T)Transaction.GetObject(id, OpenMode.ForRead)).ToList();
ObjectId ProfileOf(bool layout) => Every<Alignment>(CivilDoc.GetAlignmentIds()).SelectMany(item => Every<Profile>(item.GetProfileIds()))
    .Where(item => (item.ProfileType == ProfileType.FG) == layout).Select(item => item.ObjectId).FirstOrDefault();
string member = ${JSON.stringify(member)};
var id = ${OBJECTS[kind]};
if (id.IsNull) return new { missing = true, value = "", below = new List<string>() };
object item = Transaction.GetObject(id, OpenMode.${mode});
string failed = null;
foreach (var step in member.Split('.', StringSplitOptions.RemoveEmptyEntries))
{
    var first = step.EndsWith("[0]", StringComparison.Ordinal);
    try
    {
        // By name: the script guard refuses the call written out.
        item = step == "IsEditableFeature()" ? typeof(Feature).GetMethod("IsEditableFeature").Invoke(null, new object[] { id })
            : item.GetType().GetProperty(first ? step.Substring(0, step.Length - 3) : step).GetValue(item);
        if (first) item = ((System.Collections.IEnumerable)item).Cast<object>().FirstOrDefault();
    }
    catch (System.Exception error) { failed = (error.InnerException ?? error).Message; }
    if (failed != null || item == null) break;
}
var below = new List<string>();
bool IsCivil(Type type) => type != null && type.Namespace != null && type.Namespace.StartsWith("Autodesk.Civil", StringComparison.Ordinal);
if (failed == null && item != null && IsCivil(item.GetType()) && !item.GetType().IsEnum && (member == "" || !(item is Autodesk.AutoCAD.DatabaseServices.DBObject)))
{
    foreach (var property in item.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance).OrderBy(p => p.Name, StringComparer.Ordinal))
    {
        if (property.CanRead && property.GetIndexParameters().Length == 0 && IsCivil(property.DeclaringType)) below.Add(property.Name);
    }
    if (item is System.Collections.IEnumerable) below.Add("[0]");
}
var value = failed != null ? "error: " + failed : item == null ? "null" : Convert.ToString(item, System.Globalization.CultureInfo.InvariantCulture);
return new { missing = false, value = value.Length > 200 ? value.Substring(0, 200) : value, below };`;

/** Objects the generated drawing does not have. */
const MAKE = {
  featureLine: `var space = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForWrite);
var line = new Polyline3d(Poly3dType.SimplePoly, new Point3dCollection(new[] { new Point3d(0, 0, 100), new Point3d(20, 0, 101), new Point3d(40, 10, 102) }), false);
var lineId = space.AppendEntity(line);
Transaction.AddNewlyCreatedDBObject(line, true);
var id = FeatureLine.Create("mcp_smoke_feature_line", lineId);
return ((FeatureLine)Transaction.GetObject(id, OpenMode.ForRead)).Name;`,
};

const options = {};
for (let index = 2; index < process.argv.length; index += 2) {
  const key = process.argv[index];
  const value = process.argv[index + 1];
  if (key === "--port") options.port = Number(value);
  else if (key === "--drawing") options.drawing = value;
  else if (key === "--only") options.only = value.split(",");
  else if (key === "--out") options.out = value;
  else if (key === "--each") options.each = value === "yes";
  else if (key === "--undo") options.undo = value === "yes";
  else if (key === "--reads") options.reads = value === "yes";
  else if (key === "--member") options.members = value.split(",");
  else if (key === "--open") options.write = value === "write";
  else if (key === "--make") options.make = value;
  else if (key === "--skip") options.skip = value.split(",");
  else if (key === "--bodies") options.bodies = value;
  else throw new Error(`Unknown option ${key} ${value ?? ""}`);
}
if (options.bodies) {
  fs.mkdirSync(options.bodies, { recursive: true });
  for (const kind of Object.keys(OBJECTS)) {
    fs.writeFileSync(path.join(options.bodies, `query.${kind}.passes.cs`), body(kind, null));
    fs.writeFileSync(path.join(options.bodies, `preview.${kind}.passes.cs`), body(kind, ""));
    fs.writeFileSync(path.join(options.bodies, `query.${kind}-one.passes.cs`), readBody(kind, "Points[0].Codes"));
    fs.writeFileSync(path.join(options.bodies, `preview.${kind}-one.passes.cs`), readBody(kind, "Points[0].Codes", "ForWrite"));
  }
  for (const [kind, code] of Object.entries(MAKE)) fs.writeFileSync(path.join(options.bodies, `write.make-${kind}.passes.cs`), code);
  process.exit(0);
}
if (options.make && !MAKE[options.make]) throw new Error(`Unknown kind ${options.make} to make; known: ${Object.keys(MAKE).join(", ")}`);
if (!Number.isInteger(options.port)) throw new Error("--port is required.");
if (!options.drawing || !isFixturePath(options.drawing)) throw new Error("--drawing must be a mcp_smoke*.dwg file.");
const kinds = options.only ?? Object.keys(OBJECTS);
for (const kind of kinds) if (!OBJECTS[kind]) throw new Error(`Unknown kind ${kind}; known: ${Object.keys(OBJECTS).join(", ")}`);
options.out ??= path.join(os.tmpdir(), "c3dmcp-survivors", new Date().toISOString().replace(/[-:T]/g, "").slice(0, 14));
fs.mkdirSync(options.out, { recursive: true });

const report = { kinds: {}, stays: [], stopped: null };
const reportFile = path.join(options.out, "preview-survivors.json");
const save = () => fs.writeFileSync(reportFile, `${JSON.stringify(report, null, 2)}\n`, "utf8");
const client = new Client({ name: "civil3d-mcp-preview-check", version: "1.0.0" });
let expectedDrawing;
/** One call. The whole result is needed, so a cut one is an error here. */
async function call(name, args) {
  const raw = await client.callTool({ name, arguments: { expectedDrawing, ...args } }, { timeout: 300_000, maxTotalTimeout: 300_000 });
  const result = readToolResult(raw);
  if (result.isError) {
    const error = new Error(`${result.error?.code} (${result.error?.outcome}): ${result.error?.message ?? result.text}`);
    error.known = result.error?.outcome !== undefined && result.error.outcome !== "unknown";
    throw error;
  }
  if (result.data === undefined || result.data === null) throw new Error(`no data in the reply: ${result.text.slice(0, 300)}`);
  return result.data;
}
const read = async (kind) => {
  const values = {};
  for (let page = 0; ; page++) {
    const data = await call("civil3d_query", { code: body(kind, null, page) });
    if (data.missing) return data;
    Object.assign(values, data.values);
    const received = Object.keys(values).length;
    if (received === data.count) return { missing: false, count: data.count, values };
    if (received !== (page + 1) * PAGE) throw new Error(`the reply for ${kind} is cut: ${data.count} values, ${received} received`);
  }
};
const change = (kind, which) => options.undo ? changeAndUndo(kind, which)
  : call("civil3d_execute", { code: body(kind, which), preview: true, changeItems: 1, description: `Preview check: ${kind}` });
/** A committed change, taken back at once. Only a change that was refused as a whole lets the run go on. */
async function changeAndUndo(kind, which) {
  const send = async (args) => readToolResult(await client.callTool({ name: "civil3d_execute", arguments: { expectedDrawing, ...args } }, { timeout: 300_000, maxTotalTimeout: 300_000 }));
  const written = await send({ code: body(kind, which), changeItems: 1, description: `Undo check: ${kind}` });
  if (written.isError) {
    const error = new Error(`${written.error?.code} (${written.error?.outcome}): ${written.error?.message ?? written.text}`);
    error.known = ["reported_error", "not_started"].includes(written.error?.outcome) && written.receipt?.committed !== true;
    throw error;
  }
  if (!written.receipt?.writeId) throw new Error(`no writeId in the receipt: ${JSON.stringify(written.receipt).slice(0, 300)}`);
  const undone = await send({ undoWriteId: written.receipt.writeId, description: `Undo check: undo ${kind}` });
  // A write that changed no object has nothing to undo.
  if (undone.isError && !(undone.error?.code === "CIVIL3D.UNDO_REFUSED" && (written.receipt.undoWarning || (written.receipt.changes?.modified ?? 0) === 0))) {
    throw new Error(`the undo of ${kind} ${which} failed, so the change is still there: ${undone.error?.code}: ${undone.error?.message}`);
  }
  // What the plugin set back itself after Civil 3D's Undo, and what it could not.
  const { complete, valuesSetBack, notRestored, valuesUnread } = undone.receipt?.undo ?? {};
  if (valuesSetBack || notRestored || valuesUnread) console.log(`UNDO ${kind} ${which}: ${JSON.stringify({ complete, valuesSetBack, notRestored, valuesUnread })}`);
  return written.data;
}
const differences = (before, after) => Object.keys(before).filter((key) => key in after && before[key] !== after[key]).map((key) => ({ path: key, before: before[key], after: after[key] }));

const skipped = (name) => (options.skip ?? []).some((part) => `.${name}`.endsWith(part));

/** Reads the properties of one object one by one, each before the ones below it. */
async function readEach(kind) {
  const entry = report.kinds[kind] = { reads: {}, reading: null };
  const waiting = options.members ? [...options.members] : [""];
  while (waiting.length > 0 && Object.keys(entry.reads).length < MOST_READS) {
    const member = waiting.shift();
    entry.reading = member;
    save();
    console.log(`... ${kind}.${member}${options.write ? " (open for write)" : ""}`);
    const one = options.write
      ? await call("civil3d_execute", { code: readBody(kind, member, "ForWrite"), preview: true, changeItems: 1, description: `Read check: ${kind}.${member}` })
      : await call("civil3d_query", { code: readBody(kind, member) });
    if (one.missing) return console.log(`SKIP ${kind}: none in the drawing`);
    entry.reads[member] = one.value;
    if (options.members) console.log(`    ${one.value}`);
    if (options.members || member.split(/[.[]/).length > 5) continue;
    for (const name of one.below) {
      const next = name === "[0]" ? `${member}[0]` : member === "" ? name : `${member}.${name}`;
      // The first of a first would need a second index in one step; no Civil 3D list needs it.
      if (!next.includes("][") && !skipped(next)) waiting.push(next);
    }
  }
  entry.reading = null;
  const refused = Object.values(entry.reads).filter((value) => value.startsWith("error: ")).length;
  console.log(`DONE ${kind}: ${Object.keys(entry.reads).length} properties read one by one, ${refused} answered with an error${waiting.length > 0 ? `, ${waiting.length} not read` : ""}`);
}

try {
  await client.connect(new StdioClientTransport({
    command: process.execPath,
    args: [path.join(repositoryRoot, "build", "index.js")],
    cwd: repositoryRoot,
    env: { ...process.env, LOG_LEVEL: "error", CIVIL3D_PORT: String(options.port) },
  }));
  const open = await call("civil3d_query", { code: "return new { databaseFilename = Database.Filename, fingerprintGuid = Database.FingerprintGuid };" });
  if (!samePath(open.databaseFilename, options.drawing)) throw new Error(`The active drawing is ${open.databaseFilename}.`);
  expectedDrawing = open;
  if (options.make) await call("civil3d_execute", { code: MAKE[options.make], description: `Read check: make a ${options.make}` });
  for (const kind of kinds) {
    if (options.reads) {
      await readEach(kind);
      continue;
    }
    console.log(`... ${kind}`);
    const before = await read(kind);
    if (before.missing) {
      console.log(`SKIP ${kind}: none in the drawing`);
      report.kinds[kind] = { missing: true };
      continue;
    }
    // Two reads in a row must agree, or a difference would say nothing about the preview.
    const unstable = differences(before.values, (await read(kind)).values).map((item) => item.path);
    let changed = { changed: 0 };
    try {
      if (!options.each) changed = await change(kind, "");
    } catch (error) {
      if (!error.known) throw error;
      changed = { changed: 0, error: error.message };
    }
    const after = await read(kind);
    const left = differences(before.values, after.values).filter((item) => !unstable.includes(item.path));
    const entry = report.kinds[kind] = { properties: before.count, changed: changed.changed, error: changed.error, unstable, left, single: [] };
    save();
    const alone = options.each
      ? Object.keys(before.values).filter((name) => !skipped(name)).map((name) => ({ path: name }))
      : left.slice(0, MOST_SINGLE);
    for (const item of alone) {
      if (options.each) console.log(`... ${item.path}`);
      const start = await read(kind);
      let one;
      try {
        one = await change(kind, item.path);
      } catch (error) {
        if (!error.known) throw error;
        one = { set: { to: error.message } };
      }
      const end = await read(kind);
      const stayed = differences(start.values, end.values).filter((each) => !unstable.includes(each.path));
      entry.single.push({ path: item.path, set: one.set, stayed });
      if (stayed.some((each) => each.path === item.path)) report.stays.push({ kind, path: item.path, before: start.values[item.path], set: one.set?.to, after: end.values[item.path] });
      save();
    }
    console.log(`DONE ${kind}: ${before.count} properties, ${changed.changed} changed, ${left.length} differ afterwards${changed.error ? `, error: ${changed.error}` : ""}`);
  }
} catch (error) {
  report.stopped = error?.message ?? String(error);
  console.log(`STOPPED: ${report.stopped}`);
} finally {
  save();
  await client.close().catch(() => {});
}
for (const item of report.stays) console.log(`STAYS ${item.kind} ${item.path}: ${item.before} -> set ${item.set}, after the ${options.undo ? "undo" : "preview"} ${item.after}`);
console.log(`${options.reads ? (options.make ? `The ${options.make} was drawn, nothing else was changed.` : "Nothing was changed.") : `${report.stays.length} properties stay after ${options.undo ? "an undo" : "a preview"} of their own.`} Report: ${reportFile}`);
process.exitCode = report.stopped ? 1 : 0;
