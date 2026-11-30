# Reading a saved drawing and switching drawings: live smoke run (f79c6b6, 2026-11-30)

The live test of the `drawingFile` input of `civil3d_query`, the `switch_drawing` recipe and the
`openDrawings` list of `status`, after the probe recorded in
`drawing-probe-ee1db63-2026-11-30.md`.

## Setup

- Civil 3D 2025, metric profile, Windows with regional format hu-HU.
- Server and plugin both built at f79c6b6 (case `S1b` passed). The candidate plugin replaced the
  installed one for the run; the installed bundle was copied aside first and put back afterwards
  (see the end).
- `npm run smoke:live -- --start-civil`: Civil 3D was started by the run on a new generated
  drawing (`mcp_smoke.dwg`). No click was needed.
- The commits after f79c6b6 change tests, the smoke runner and documentation only, not the plugin
  or the server.

## Result

42 cases: **40 passed, 2 warnings, 0 failed**, exit code 0.

Passed: S1, S1b, S2, F1–F7, R1–R9, W0, W1, W2, W2b, W2c, D1, W3–W7, W7b, W8, W9, W10, G1, G2, E1,
X1, X2, X3. Warnings: S3, X4.

| Case | What it showed |
| --- | --- |
| D1 | `civil3d_query` with `drawingFile` set to the backup the plugin made before the real write (`W2`): the reply's `drawingFile` block named that file, `openInThisCivil` false, state "saved file as it is on disk", 1.23 MB, read in 123 ms. The script's `Database` was the backup: 0 probe lines in it (copied before the write), 1 in the open drawing. `drawing_info` with `drawingFile` said `source: "saved file (drawingFile)"` and counted the one alignment. The active drawing stayed at `DBMOD` 0. |
| X1 | `switch_drawing` on the backup: receipt `drawingSwitch` with `openReadOnly` true, `done` true, `opened` true, `alreadyActive` false, 1111 ms; `activeDrawing` was the backup with `isReadOnly` true. The change list of the call was empty and complete. |
| X2 | `status` listed both drawings: the test drawing not active and writable, the backup active and read-only. Both had the same fingerprint, since the backup is a file copy. |
| X3 | `switch_drawing` back to the test drawing (a call that ran in the read-only backup): `done` true, `opened` false, `alreadyActive` false, 245 ms; `activeDrawing` the test drawing with `isReadOnly` false. The receipt's `openReadOnly` true is the request's value; it has no effect on a drawing that is already open. |
| S3 | Warning: `openDrawings` empty. The case used the `status` of `S1`, which the run asks for right after start-up, before the plugin's first look at the drawings (`activeDrawingKnown` false; the start-up wait accepts that state). `X2` showed the list correctly. Fixed after this run: `S3` asks for a fresh `status` after the read of `S2`, and the smoke simulator now answers the first `status` without a look, as seen here. |
| X4 | Warning: the test drawing had `DBMOD` 1 after it became active again; it was 0 before the switch (`W9`, `E1`). The probe saw the same (`S7`). What sets it is not known; the recipe's usage notes say to check `dbmod` before a write with `requireClean`. |

## Not covered

- Opening a drawing for writing (`openReadOnly` false) and the refusal for a file another program
  holds.
- A switch dropped because Civil 3D did not become idle within 60 s (plugin core test only).
- `CIVIL3D.DRAWING_FILE_UNREADABLE`, and `drawingFile` on a file that is open in the same
  Civil 3D (`openInThisCivil` true).
- `drawing_info` and `saved_drawing_readback` sent by this server to an older plugin (offline test
  that no recipe uses the new global).
- A list of more than 32 open drawings.

## Plugin restore

Civil 3D was closed without saving: the file times of the test drawing and the backup did not
change. The previous bundle was copied back from the backup the install script had made before
the run (61 files), and the installed DLL's SHA-256 matched the previous build again
(`0437E4A0…62666AE`).
