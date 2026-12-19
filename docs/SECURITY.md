# Security and the local connection

## What a script may not do

Before a script runs, the plugin refuses it (`CIVIL3D.SANDBOX_VIOLATION`) when it uses:
- Processes (`System.Diagnostics.Process`, `ProcessStartInfo`)
- Deleting files or folders (`File.Delete`, `Directory.Delete`, `FileInfo.Delete`, `DirectoryInfo.Delete`)
- Network requests (`System.Net.Http`, `System.Net.Sockets`, `WebClient`, `WebRequest`)
- The registry (`Microsoft.Win32.Registry`, `RegistryKey`)
- Loading assemblies (`Assembly.Load…`, `AssemblyLoadContext`, `AppDomain.CreateDomain`)
- Native calls (`DllImport`, `Marshal`, `NativeLibrary`)
- Ending the process (`Environment.Exit`, `Environment.FailFast`)

All Civil 3D API operations are allowed, with one exception in `civil3d_query` only: `SampleLineGroup.GetSectionSources()` needs the group opened for write and has closed Civil 3D 2025 in a read-only call, so a query that calls it is refused with the same code. The same script runs in `civil3d_execute`, where `preview: true` keeps nothing.

The check reads what the compiler resolved, not the script text. A comment, a string or a name that only looks similar (`process.StartStation`, `styleRegistry.Add`) is therefore not refused, and a short name behind a `using` line (`File.Delete`) is. The error names the type or member and its script line.

This guard is defense in depth, not a trust boundary: a script can still reach these operations indirectly, for example through reflection. Both code tools receive mutable Civil 3D and AutoCAD API objects; `civil3d_query` skips the host's transaction commit but cannot guarantee that arbitrary dynamic C# is side-effect-free. Run only trusted, approval-gated code.

## Who may send requests

The plugin listens on the IPv4 loopback address only, so it cannot be reached from the network. Loopback alone is open to every program and every user on the same computer, so each plugin session also makes up a random 256-bit **session token** when its listener starts and runs a request only when the request presents it. The token is written into the session's endpoint record under `%LOCALAPPDATA%\Civil3dMcpRoslyn\endpoints`, a folder in the user's own profile, where the MCP server reads it by itself; nothing has to be configured. A new token is made at every listener start and is never sent back over the connection.

- A request without the right token is refused with `CIVIL3D.UNAUTHORIZED` (`outcome: "not_started"`) before the drawing is looked at; it is not journaled. The health request alone is still answered, with a short reply that says a plugin is here, which session and which build, and nothing about the drawing or a running operation. `civil3d_skills` with `action: "status"` then lists that instance with `authorized: false`.
- What this protects against: other users of the same computer, and programs that can open a local connection but cannot read the user's profile folder. What it does not protect against: a program that runs as the same user can read the record, as it can read the drawings themselves.
- An MCP server from before the token cannot use a plugin that has it, and says so in the error. Update both sides together (`npm run install:server`, `npm run install:plugin`). For the time in between, `CIVIL3D_MCP_REQUIRE_TOKEN=0` in the environment of Civil 3D switches the requirement off. A new server works with an older plugin unchanged.

## Snapshot data

`civil3d_skills` can read rows from previously generated tables and results with
`action: "result"`. The Codex connector preapproves this tool. Treat a `resultRef`
as private project data. Another authorized client with that reference can read the
same output while the original plugin process retains it. The request names no path.
The plugin checks the registered file identity, length, timestamp and SHA-256 before
serving pages. It never evaluates a caller expression or opens the source drawing.
References expire after at most one hour. [The result files](SCRIPTING.md) have
their own retention period. Setting `CIVIL3D_MCP_RESULT_FILES=off` on a server
prevents file generation by that server but does not revoke existing references.

## The connection between server and plugin

Each localhost TCP connection carries one UTF-8 JSON-RPC request and one response. Each JSON body is followed by LF and is limited to 8 MiB, measured as UTF-8 bytes without the LF. The Node client still accepts the previous plugin's unframed response when that complete JSON body is followed by an orderly connection close. Oversized requests are rejected before they are written; oversized or malformed responses and interrupted connections produce non-retryable structured transport errors. If execution completed but the plugin could not return an oversized result, the reported outcome is `unknown`.

This plugin's private JSON-RPC methods accept named parameters as a JSON object. Positional parameter arrays are not supported and return `CIVIL3D.INVALID_INPUT`.

## Audit log

At the default `info` log level, each accepted `civil3d_query` and `civil3d_execute` operation emits one bounded stderr audit event. It contains a new opaque operation ID, tool name, SHA-256 and UTF-8 byte length of the C# source, success/error status, and elapsed milliseconds; errors add only stable code/category/source/outcome fields. The audit event never contains caller code, description, drawing identity, result, or error message. It exists only where the client keeps the server's stderr; the lasting record of writes is the plugin's [journal](WRITE_SAFETY.md#journal), which does hold the drawing path and the description.
