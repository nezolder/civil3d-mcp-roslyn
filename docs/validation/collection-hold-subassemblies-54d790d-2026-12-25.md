# The hold in a drawing without an automatic corridor: live checks (54d790d, 2026-12-25)

On a Windows PC with Civil 3D 2025.2.6 in Hungarian, server and plugin both installed from `54d790d`. It continues the
[record on `3680de4`](collection-hold-3680de4-2026-12-25.md), where the plugin held the garbage collection only in a drawing
with a corridor that rebuilds automatically. The drawings are of the same kind: the generated drawing of the
[live smoke test](../LIVE_SMOKE.md), and local copies of a designed street model whose original was neither opened in
Civil 3D nor changed.

| Script | Drawing | Result |
| --- | --- | --- |
| Whole smoke test, twice | generated | 60 passed, 1 known warning (X4), both times |
| `automatic-corridors`, all parts | generated | 13 passed, none failed |
| Own scripts, series of writes as on `3680de4` | model copy, its largest corridor | 16 writes in 2 new sessions, no crash and no hang |

## When the plugin holds

- The journal of the smoke test, whose only corridor rebuilds on request: nothing held for the six writes before the
  drawing had a subassembly, held for the write that made the first one and for every later one whose script ran.
- Part `hold` of `automatic-corridors`, read from the plugin's own process: held after own code that wrote, was
  previewed or failed, and after a write with every automatic rebuild switched off; not after a query.

## What it costs, and how far it reaches

- The second smoke run took as long as the one on `3680de4`, where nothing was held (53.7 seconds), and so did each of
  its writes. In the first run three calls were slower, a save 10.5 seconds instead of 1.1; that did not come back.
- 512 MB can be too little for a large model. After the first write of one session .NET had collected 34 times before
  the next call began, although the journal says the collection was held: Civil 3D had used the amount up in its own
  rebuild. It did not crash. In the two sessions with own code on `3680de4` the hold lasted from call to call.
- Two calls on the model copy took 5 and 10 seconds longer than the same calls otherwise do. The cause was not found.
  It is not the wider condition: this model has automatic corridors, so the earlier build held there as well.

## Not proven

- That the hold prevents the crash it was widened for. That one was seen once, in another drawing with imported
  Subassembly Composer parts, and was not repeated here with or without the hold. No script here imported
  such a part.
- A model whose own rebuild uses more than the 512 MB: the rest of that rebuild runs without the hold.
- A rebuild that the script itself calls, too little memory in Civil 3D, long sessions, the time after an Undo: as in
  the record on `3680de4`.
