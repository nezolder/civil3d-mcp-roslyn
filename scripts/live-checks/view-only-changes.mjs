#!/usr/bin/env node
// Live check of what a zoom, a pan, another window layout or another tab does to DBMOD, and of the
// writes that are let through after them, through this checkout's built server, in a throwaway
// drawing that the live smoke test made.
//
//   npm run build
//   node scripts/live-checks/view-only-changes.mjs --port <port> --drawing <mcp_smoke*.dwg> [--out <folder>] [--only marks,viewport,writes]
//   node scripts/live-checks/view-only-changes.mjs --bodies <folder>   (only writes the C# bodies, for the check in tests/skills)
//
// It sends Civil 3D's own commands, as a person would type them, and saves the throwaway drawing
// before each one, so that DBMOD shows that command alone.
//
//   M  marks: the value after each command in model space and after a change of the tab
//   V  viewport: a zoom or a pan inside an unlocked viewport of a sheet changes its scale or place, which is content, and
//      DBMOD says only 16 or 24 about it; a write is refused inside it, on the sheet and back in model space
//   W  writes: after a zoom in model space a write, a backup, a preview, a failed script and an undo go on; with a line
//      drawn by hand they are refused; a zoom right after a save causes no second save (needs a plugin with this rule)
import { parseArguments, pause, runCheck, same, STAMP } from "./harness.mjs";

const NAME = "view-only-changes";
const PREFIX = `MCP_View_${STAMP}`;
/** What the plugin lets a write through with on the Model tab. */
const viewOnly = (mark) => mark === 0 || mark === 16;

const BODIES = {
  // Runs when the query that queues it has ended: to the plugin it is somebody else's command.
  queue: ["query", `Document.SendStringToExecute("$command", true, false, false);
return true;`],
  state: ["query", `var sheets = new List<object>();
foreach (DBDictionaryEntry entry in (DBDictionary)Transaction.GetObject(Database.LayoutDictionaryId, OpenMode.ForRead))
{
    var layout = (Layout)Transaction.GetObject(entry.Value, OpenMode.ForRead);
    if (layout.ModelType) continue;
    foreach (ObjectId id in (BlockTableRecord)Transaction.GetObject(layout.BlockTableRecordId, OpenMode.ForRead))
        if (Transaction.GetObject(id, OpenMode.ForRead) is Autodesk.AutoCAD.DatabaseServices.Viewport port)
            sheets.Add(new { layout = layout.LayoutName, order = layout.TabOrder, handle = port.Handle.ToString(), number = port.Number, locked = port.Locked,
                scale = port.CustomScale, height = port.ViewHeight, x = port.ViewCenter.X, y = port.ViewCenter.Y });
}
var space = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForRead);
return new
{
    dbmod = System.Convert.ToInt32(Application.GetSystemVariable("DBMOD")),
    tab = (string)Application.GetSystemVariable("CTAB"), viewport = System.Convert.ToInt32(Application.GetSystemVariable("CVPORT")),
    lines = space.Cast<ObjectId>().Count(id => id.ObjectClass.Name == "AcDbLine"), sheets
};`],
  // Not with Cast<DBDictionaryEntry>(): it compiles, but LINQ gets the dictionary's untyped entries and the cast fails.
  layouts: ["query", `var sheets = new List<Layout>();
foreach (DBDictionaryEntry entry in (DBDictionary)Transaction.GetObject(Database.LayoutDictionaryId, OpenMode.ForRead))
    if (Transaction.GetObject(entry.Value, OpenMode.ForRead) is Layout layout && !layout.ModelType) sheets.Add(layout);
return sheets.OrderBy(layout => layout.TabOrder).Select(layout => layout.LayoutName).ToArray();`],
  lines: ["query", `var space = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForRead);
return space.Cast<ObjectId>().Count(id => id.ObjectClass.Name == "AcDbLine");`],
  save: ["write", "return new { settle = true };"],
  line: ["write", `var space = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForWrite);
var line = new Line(new Point3d(900, $y, 0), new Point3d(950, $y, 0));
space.AppendEntity(line);
Transaction.AddNewlyCreatedDBObject(line, true);
return line.Handle.ToString();`],
  failing: ["write", `var space = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForWrite);
var line = new Line(new Point3d(900, 1990, 0), new Point3d(950, 1990, 0));
space.AppendEntity(line);
Transaction.AddNewlyCreatedDBObject(line, true);
throw new InvalidOperationException("$prefix: meant to fail");`],
  // The zoom runs when the write's own command has ended, so between its save and the look one second later.
  lineAndZoom: ["write", `var space = (BlockTableRecord)Transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForWrite);
var line = new Line(new Point3d(900, 1980, 0), new Point3d(950, 1980, 0));
space.AppendEntity(line);
Transaction.AddNewlyCreatedDBObject(line, true);
Document.SendStringToExecute("_.ZOOM 0.8x ", true, false, false);
return line.Handle.ToString();`],
};

const options = parseArguments({ name: NAME, groups: ["marks", "viewport", "writes"], bodies: BODIES, sample: { prefix: PREFIX, command: "_.ZOOM _E ", y: "1900" } });

await runCheck({ name: NAME, bodies: BODIES, options, prefix: PREFIX, ground: false }, async (live) => {
  const wants = (group) => options.groups.includes(group);
  const send = async (command) => {
    await live.read("queue", { command });
    await pause(1500);
  };
  const state = () => live.read("state");
  /** Saves until DBMOD is 0, so that the next value belongs to the next command alone. */
  const clean = async () => {
    for (let round = 0; round < 3; round++) {
      await live.write({ code: live.code("save"), requireClean: false }, "save before the next command");
      if ((await live.dbmod()) === 0) return;
    }
    throw new Error("the drawing did not stay clean");
  };
  /** DBMOD after one command on a clean drawing. */
  const markOf = async (command) => {
    await clean();
    await send(command);
    return live.dbmod();
  };
  const facts = (reply) => ({ error: reply.error?.code, data: reply.isError ? undefined : reply.data, dbmodBefore: reply.receipt?.dbmodBefore, dbmodAfter: reply.receipt?.dbmodAfter,
    committed: reply.receipt?.committed, saved: reply.receipt?.saved, backup: Boolean(reply.receipt?.backupPath), settle: reply.receipt?.saveSettle });

  const line = (y) => live.code("line", { y });
  const guarded = { requireClean: true, saveDrawing: true };
  const refused = (args = {}) => live.refused({ ...guarded, ...args, code: line(1960) }, /DRAWING_NOT_CLEAN/, "must be refused");

  const layouts = await live.read("layouts");
  await send("_.MODEL ");

  if (wants("marks")) {
    for (const [id, command] of [["M1 zoom to the extents", "_.ZOOM _E "], ["M2 zoom by a factor", "_.ZOOM 0.5x "], ["M3 pan", "_.-PAN 0,0 10,10 "]])
      await live.step(id, async () => { const mark = await markOf(command); return [viewOnly(mark) && mark !== 0, { mark }]; });
    for (const [id, command] of [["M4 regen", "_.REGEN "], ["M5 two windows", "_.-VPORTS 2 _V "], ["M6 one window", "_.-VPORTS _SI "],
      ["M7 turned coordinate system", "_.UCS _Z 10 "], ["M8 world coordinate system", "_.UCS _W "], ["M9 view from above", "_.-VIEW _TOP "],
      ["M10 a sheet", `_.-LAYOUT _S ${layouts[0]}\\n`], ["M11 the same sheet again", "_.REGEN "], ["M12 back to model space", "_.MODEL "],
      ["M13 the sheet, seen before", `_.-LAYOUT _S ${layouts[0]}\\n`], ["M14 back again", "_.MODEL "]])
      await live.note(id, async () => { const mark = await markOf(command); const now = await state(); return { mark, tab: now.tab, viewport: now.viewport }; });
  }

  if (wants("viewport")) {
    await send(`_.-LAYOUT _S ${layouts[0]}\\n`);
    await send("_.-VPORTS 20,20 180,120 ");
    const made = await state();
    // Number 1 is the sheet itself; the newest viewport has the highest handle.
    const port = made.sheets.filter((item) => item.layout === layouts[0] && item.number !== 1)
      .sort((a, b) => Number.parseInt(b.handle, 16) - Number.parseInt(a.handle, 16))[0];
    const read = async () => { const now = await state(); return { ...now, sheets: undefined, port: now.sheets.find((item) => item.handle === port?.handle) }; };
    await live.need("V1 an unlocked viewport on a sheet", async () => [Boolean(port) && port.locked === false, { layout: layouts[0], port }]);
    const inside = async (id, command) => live.step(id, async () => {
      await send("_.MSPACE ");
      await clean();
      const before = await read();
      // The scale or the place on the sheet changes: content, so a write is refused wherever it comes from.
      const places = {};
      for (const [place, step] of [["inside", command], ["sheet", "_.PSPACE "], ["model", "_.MODEL "]]) {
        await send(step);
        const at = await read();
        const write = await refused();
        places[place] = { dbmod: at.dbmod, tab: at.tab, viewport: at.viewport, refused: write.ok, moved: !same(before.port, at.port), port: at.port };
      }
      await send(`_.-LAYOUT _S ${layouts[0]}\\n`);
      return [before.dbmod === 0 && Object.values(places).every((at) => at.refused && at.moved), { before: before.port, ...places }];
    });
    await inside("V2 a zoom inside it", "_.ZOOM 2x ");
    await inside("V3 a pan inside it", "_.-PAN 0,0 5,5 ");
    await live.note("V4 entering and leaving it", async () => {
      await clean();
      await send("_.MSPACE ");
      const entered = await live.dbmod();
      await send("_.PSPACE ");
      return { entered, left: await live.dbmod() };
    });
    await live.step("V5 a zoom on the sheet itself", async () => {
      const mark = await markOf("_.ZOOM 0.9x ");
      const write = await refused();
      return [mark !== 0 && write.ok, { mark, write }];
    });
    await send("_.MODEL ");
  }

  if (wants("writes")) {
    const looked = async () => {
      const mark = await markOf("_.ZOOM 0.9x ");
      if (!viewOnly(mark) || mark === 0) throw new Error(`DBMOD is ${mark} after a zoom, so this case says nothing`);
      return mark;
    };
    let count = await live.read("lines");

    await live.step("W1 a saved write after a zoom", async () => {
      const mark = await looked();
      const reply = await live.execute({ ...guarded, code: line(1900) }, "a line after a zoom");
      const [open, file] = [await live.read("lines"), await live.readFile("lines")];
      const pass = !reply.isError && reply.receipt.dbmodBefore === mark && reply.receipt.saved === true && viewOnly(reply.receipt.dbmodAfter) && open === count + 1 && file === open;
      count = open;
      return [pass, { ...facts(reply), open, file }];
    });
    await live.step("W2 a backup after a zoom", async () => {
      const mark = await looked();
      const reply = await live.execute({ backup: true, backupDirectory: options.out, saveDrawing: true, code: line(1910) }, "a line with a backup after a zoom");
      count = await live.read("lines");
      return [!reply.isError && reply.receipt.dbmodBefore === mark && Boolean(reply.receipt.backupPath) && reply.receipt.saved === true, facts(reply)];
    });
    for (const [id, args] of [["W3 a preview after a zoom, then the write", { preview: true, code: line(1920) }], ["W4 a failed script after a zoom, then the write", { code: live.code("failing") }]])
      await live.step(id, async () => {
        const mark = await looked();
        const tried = await live.execute({ ...guarded, ...args }, "a trial after a zoom");
        const reply = await live.execute({ ...guarded, code: line(1920) }, "the write after the trial");
        const open = await live.read("lines");
        const pass = tried.receipt?.committed === false && tried.receipt.dbmodBefore === mark && tried.receipt.dbmodAfter === mark && !reply.isError && reply.receipt.saved === true && open === count + 1;
        count = open;
        return [pass, { tried: facts(tried), reply: facts(reply) }];
      });
    await live.step("W5 an undo after a zoom", async () => {
      const made = await live.commit({ ...guarded, requireClean: false, code: line(1930) }, "a line to undo");
      await send("_.ZOOM 1.1x ");
      const before = await live.dbmod();
      const undone = await live.undo(made.receipt.writeId, guarded);
      return [viewOnly(before) && undone.ok && undone.saved === true && (await live.read("lines")) === count, { before, ...undone }];
    });
    await live.step("W6 a zoom right after the save", async () => {
      await clean();
      const reply = await live.execute({ ...guarded, code: live.code("lineAndZoom") }, "a line, a save and a zoom");
      count = await live.read("lines");
      // The compact receipt leaves saveSettle out when the drawing was clean at the first look.
      return [!reply.isError && reply.receipt.saved === true && reply.receipt.dbmodAfter !== 0 && viewOnly(reply.receipt.dbmodAfter) && reply.receipt.saveSettle === undefined, facts(reply)];
    });
    await live.step("W7 a zoom and a line drawn by hand", async () => {
      await looked();
      await send("_.LINE 900,1950 950,1950  ");
      const [write, preview] = [await refused(), await refused({ preview: true })];
      return [write.ok && preview.ok && (await live.read("lines")) === count + 1, { write, preview, mark: await live.dbmod() }];
    });
    await clean();
  }
});
