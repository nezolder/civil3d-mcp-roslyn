# Errors, time limits and stuck operations

How the server reports a failure and what limits a call. What an assistant does after an error or
an unknown outcome is in the [usage guide](USAGE.md) (topic `errors`).

## Structured errors

A failed `civil3d_query` or `civil3d_execute` call returns its error as text with `isError: true` and also as `structuredContent` with schema `civil3d-mcp-error/v1`. The stable error fields are `code`, `category`, `message`, `source`, `outcome`, and `retryable`. A command timeout or a connection loss after sending has `outcome: "unknown"` and `retryable: false`; the server never retries it automatically. The plugin's own script time limit (`CIVIL3D.TIMEOUT`) is different: it is raised before any commit, so its outcome is `reported_error` and the drawing is unchanged.

For `civil3d_skills` with `action: "result"`, `CIVIL3D.RESULT_UNAVAILABLE` means the
original session no longer has a readable, unchanged snapshot for that reference.
If the session has ended, instance selection may fail first. Check the original
reply or file. A fresh query can establish current drawing state. Never replay a
write to recreate its output. For `CIVIL3D.INVALID_INPUT` on an oversized row,
request fewer columns using `slice.select`.

## Hints

An error text can end with a hint. There are two kinds:

- **Compile errors** (plugin). A member that does not exist is answered with similar names, with the
  derived types that do have it, or with the members the type has; a type without its namespace with the
  `using` line it needs.
- **Known Civil 3D messages** (server, so older plugins profit too). Where Civil 3D's own words lead the wrong
  way or name no way out, the hint says what they mean: for example `The count of TargetIds should be greater
  or equal to 2`, `use ExtentsBoundariesPoints() instead` (there is no such method) or `Retrieve attribute
  failed`.

Next to a result or an error, `{"recipeHint": ...}` names the reviewed recipes for what a script of the
assistant's own just did. It refuses nothing, names a recipe at most once in two hours, and never comes with a
recipe run by name. The server finds them by a few API members in the script text (`src/tools/recipeHints.ts`).

A save that is known to stop at an error window is not started; the answer is `CIVIL3D.SAVE_FAILED` with the words
"it was not tried" ([when](WRITE_SAFETY.md#a-corridor-that-stops-the-save)).

## Time limit and cancelling

A script may run for 120 seconds. `timeoutSeconds` (1–1800) on `civil3d_query` and `civil3d_execute` changes the limit for that one call; use it for a known long operation such as a large rebuild. At the limit the script is stopped at its next loop iteration and the transaction is rolled back. A script that reaches no loop cannot be stopped midway, but when it returns after the limit its result is discarded and nothing is committed either. In both cases the reply is `CIVIL3D.TIMEOUT` with `outcome: "reported_error"`: the drawing is unchanged, and the same write can be sent again with a larger `timeoutSeconds`.

The MCP server waits longer than the plugin's limit, so that this definite answer arrives instead of an uncertain one: at least 30 seconds beyond the script limit, and `CIVIL3D_COMMAND_TIMEOUT` (or `CIVIL3D_SAVE_TIMEOUT` when the drawing is saved) extended by whatever `timeoutSeconds` adds to the default 120 seconds. The MCP client's own tool-call timeout is separate and must also allow the time.

When the client cancels a tool call (for example the user presses Stop), the server closes its connection to the plugin. A request that has not started is dropped; a running script stops at its next loop iteration, or has its result discarded when it returns, and is rolled back. The call reports `CIVIL3D.CANCELLED`: `not_started` if it was never sent, otherwise `unknown`, because a write that had already reached commit stays committed. What the assistant does after a time limit or an unknown outcome is in the [usage guide](USAGE.md) (topic `errors`).

## A call that cannot start

An operation whose Civil command has not started within 15 seconds returns `CIVIL3D.COMMAND_CONTEXT_TIMEOUT` with `outcome: "not_started"` and `retryable: false`. A subsequently arriving abandoned token performs no drawing work. This deadline limits admission, not execution: started work retains the serialized gate until the selected backend's host completion, and an uncertain write must still be reconciled rather than repeated. The targeted completion checks do not establish that every possible hang is eliminated.

The timeout message says what is known about the cause:

- **A dialog.** `Civil 3D shows the window "Security - Unsigned Executable File" (text: …; buttons: Load Once, Do Not Load) and takes no command until it is closed`. The plugin asks Windows which window of this Civil 3D has locked its main window and reads its title, its text and its button labels, also while Civil 3D's main thread stands still.
- **A command or prompt** that waits for input, with its name when AutoCAD gives it, for example `active command: PLINE`. What the command asks for is not said: AutoCAD keeps only the line before it.
- Otherwise: the command was handed over but did not begin, or Civil 3D did not become idle at all (a command is still running, or its window needs one click). A dialog that is open beside a main window that still takes input is mentioned as a possible cause only, and so is a main window that has not reacted for some seconds.

A call that waits for its turn is refused in the same way when a window that locks Civil 3D's main window has held the operation before it unchanged for 30 seconds, for example an error message in the middle of a save: `This call did not run. The operation before it (stage SavingDrawing, running for 96 s) is held: Civil 3D shows the window …`. Otherwise every queued call would wait out its own time limit behind that window. The operation in front is not touched and its outcome stays open. A window whose text changes, such as a progress window, does not count.

A call that saves does not wait out its limit behind such a window either: when three looks, 30 seconds apart, find the same window in the stage `SavingDrawing` or `SettlingSave`, the server stops waiting and returns `CIVIL3D.COMMAND_TIMEOUT` with `outcome: "unknown"` and the window. The change is then committed in the open drawing; whether the file has it shows only after the window was answered. When another call waits as well, the held save can be that of another write (a plugin older than the refusal above lets a call wait behind it), and the message says so instead.

`civil3d_skills` with `action: "status"` shows the same at any time, without a command in Civil 3D: `blockingWindow` (`title`, `text`, `buttons`, and `certain`, which is false for a window that only may be the cause), `notResponding`, and `activeDrawing.activeCommand`. A `warnings` line repeats it. When a started call gets no answer in time (`CIVIL3D.COMMAND_TIMEOUT`), the server asks for the same and adds the window to the message; the outcome stays `unknown`.

The MCP server and the plugin only name the window. They never press a button, because the answer can load a file, overwrite one or discard work: it is for the user to give. What somebody types into a dialog is not read. A dialog that Civil 3D shows before it has loaded the plugin, such as the question whether to load it, cannot be seen; `status` then lists no instance. `CIVIL3D_MCP_WINDOW_WATCH=0` in the environment of Civil 3D switches the look at the windows off.

## Commands, Undo and a stuck operation

Requests run one at a time, each as a modal command of its own in Civil 3D. The serialization gate stays held until the script has disposed its resources and that command ends; completing the script body alone does not release it. A request that has not started within 15 seconds is abandoned, and its late token cannot execute another request. The legacy backend is never selected automatically after a timeout. Every loop in a script checks for cancellation at the start of each iteration, so a runaway loop stops at the script time limit (120 seconds unless the call sets `timeoutSeconds`) and its transaction is rolled back. When the MCP server closes the connection, for example after a client cancel or its own command timeout, a request that has not started is dropped and a running script stops at its next loop iteration, also without committing. Long single Civil API calls cannot be interrupted, but a script that returns after its limit, or after the client is gone, is not committed. A script that uses `await` is rejected before compiling, because awaiting on the Civil 3D main thread can deadlock the application.

A query runs through its own internal command (`C3DMCPREAD`), registered without an Undo marker, so that queries do not pile up in the user's Undo list; a write runs through `C3DMCPRUN` and stays one Undo step. A query that opens an object for write can still mark the drawing as modified (`DBMOD`), although its change is rolled back; queries should only read.

If an operation stays marked as running although Civil 3D sits idle at its command line, the person at the computer can type `C3DMCPRESET` in Civil 3D. It releases a request that never started (nothing ran) or one whose script had finished but whose command end Civil 3D never reported (`CIVIL3D.COMMAND_FAILED`; `committed` in the receipt says whether the change went in). It cannot interrupt a running script, because no command starts while one runs.
