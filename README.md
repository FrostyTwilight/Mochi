# Mochi
NJUPT SAST 2026 C#/C++ WoC

Client、Backend 和 Session 的对应关系，以及 cold/hot Backend 的复用规则，见[项目架构文档](docs/architecture.md)。

## Session locking

The backend takes an exclusive OS file lock on
`<data>/sessions/<session-id>/.session.lock` whenever it opens or creates a
session. Only one backend process can hold that lock at a time; another
`OpenSession` attempt fails with the file-lock error, publishes
`SessionLoadFailed`, and leaves the backend idle and available for later commands.
Switching sessions, shutting down, and process crashes all release the lock.
The lock file is deliberately kept on disk, so its existence does not mean the
session is currently locked.

The session's data directory must only be accessed through the backend. Reading
or writing session files directly bypasses the lock.

## Session metadata and querying

Every opened or created session has a `<data>/sessions/<session-id>/metadata.json`:

```json
{
  "SessionId": "32-character-guid",
  "SummaryName": "Garden planning",
  "Workspace": "D:\\projects\\garden",
  "CreatedAt": 1766230000000,
  "IsInvalid": false
}
```

`SummaryName` starts empty. Whenever it is empty, the backend enables DeepSeek's
conversation title option (`Title.Enabled`) on the chat completion request and
stores the title returned in the final streaming chunk (`delta.title`; see the
[Conversation Title guide](https://api-docs.deepseek.com/guides/conversation_title/)).
Once a non-empty title is stored, later requests do not ask for another title.
If the completion does not return a title, `SummaryName` remains empty, so the
next request asks for it again.

`Workspace` is the workspace assigned to the session. It starts empty and is
changed through `SetMetadata`; the backend does not infer it from the process
working directory.

`IsInvalid` starts false. If the model rejects a `RunFrame` or `UserAsk` request
because the input exceeds its limit, the backend still reports the failure as a
`ChatFrameFailed` event and sets `IsInvalid` to true. While it is true,
`RunFrame` and `UserAsk` fail locally without calling the model. `AddCompactText`
appends a `Compact` message and clears `IsInvalid`, allowing subsequent frames to
continue. `SetMetadata` cannot change `IsInvalid`.

The session table is stored in `<data>/sessions.db` (SQLite, table `Sessions`)
and contains every session's `SessionId`, `SummaryName`, `Workspace`, `CreatedAt`,
and `IsInvalid`. Entries are added or updated when sessions are created, opened,
or their metadata is changed through the backend. When the table's schema
changes, it is discarded and entries are repopulated as sessions are opened.

Use the `QuerySessions` command to query the table. It reads only the database
and does not scan or reconcile `metadata.json` files on disk. With no arguments
it lists all sessions, newest first. With a name argument it returns sessions
whose summary contains that text, ignoring case.

```text
QuerySessions
<blank line>
QuerySessions
garden
<blank line>
```

Use `GetMetadata` to read the metadata of the currently open session, and
`SetMetadata` to write a metadata object returned by `GetMetadata` after changing
its `SummaryName` or `Workspace`. `SessionId` and `CreatedAt` are immutable. Both
commands return the resulting metadata. `IsInvalid` is controlled by the backend
and is also immutable through `SetMetadata`.

Use `GetSessionMetadata` with a session ID to read another session's metadata
without opening or locking it. This leaves the currently open session unchanged
and also works when no session is open.

```text
GetMetadata
<blank line>
SetMetadata
{"SessionId":"32-character-guid","SummaryName":"Garden planning","Workspace":"D:\\projects\\garden","CreatedAt":1766230000000,"IsInvalid":false}
<blank line>
GetSessionMetadata
32-character-guid
<blank line>
```

## Temporary chat and toolcalls

`TemporaryChat` performs one non-streaming chat completion with the backend's
current model and endpoint snapshot and returns the assistant text. It sends only
the supplied prompt: it does not add messages, does not update session metadata,
and does not request a conversation title. It can run while a session is open or
while the backend is idle.

```text
TemporaryChat
Summarize this idea in one sentence.
<blank line>
```

Toolcalls returned by the model are stored as `Toolcall` messages and are not
executed automatically. The frontend reviews the toolcall (using its `ToolCallId`
from the message or global event) and chooses one of these commands:

```text
RunToolcall
call_123
call_124
<blank line>
DenyToolcall
call_456
call_457
<blank line>
```

Both commands accept one or more toolcall IDs and return the appended
`ToolcallResult` messages in argument order. `RunToolcall` delegates each call
to the placeholder `ToolcallService.ExecuteAsync`; `DenyToolcall` appends denied
results. All IDs are validated before any result is appended: a missing,
duplicated, or already resolved toolcall fails the whole command without
appending results.

Before calling the model, `RunFrame` requires every `Toolcall` in the active
chat history to have one matching `ToolcallResult`, and every result to match
an earlier call. A missing result, an unmatched or duplicate result, or a
missing stored toolcall ID makes the history sync return no usable history.
`RunFrame` then throws `InvalidOperationException` without sending a request.

The sync still commits the messages it has read and advances its cursor.
Unmatched calls are retained in the history state, so later syncs with no new
messages remain incomplete; when the missing results are appended, the next
sync consumes only those results and completes the pairing. An unmatched or
duplicate result remains invalid until a compact message resets the active
history. Messages before the latest compact message do not participate.

The stored `ToolCallId` is an owned identifier in the form
`guid:providerToolCallId`. A new N-format GUID is generated for each stored
`Toolcall` message. Events and commands use this stored identifier; when the
backend builds the request history, it removes the GUID prefix and restores
`providerToolCallId` for both assistant tool calls and tool results.

## Compact messages

`AddCompactText` appends a `Compact` message whose `Content` is the compacted
conversation history. The original messages stay in the session; only the chat
messages built for the model are affected. A compact message is sent as a system
message and clears every chat message built before it.

The first chat build in a session scope starts from the latest non-deleted
compact message instead of loading the whole history. Later builds process only
new messages; if a new compact message appears, the previously built chat
messages are discarded when it is encountered. Without a compact message, the
first build starts from the first message.

## Streaming message chunks

Streaming chunks are tracked in memory for the open session and are not stored
in `messages.db`. Each chunk receives a session-scoped increasing `Id` and emits
`MessageChunkAppended`. Flushing appends each parent message's pending content,
reasoning, and toolcall arguments to its message row and emits
`MessageChunkFlushed`. Appending another message, passing the
`auto_flush_chunk_time` interval, calling `FlushMessageChunk`, building chat
history, or finishing a frame flushes pending chunks. Unflushed chunks do not
survive Backend process exit.

## Assistant finish reasons

Assistant messages record why their chat frame ended in `FinishReason`. A
normally completed stream stores the model provider's `finish_reason` value
unchanged, such as `stop`, `length`, `tool_calls`, or `content_filter`. The
backend uses `cancelled` when `StopFrame` stops the frame, `failed` when the
frame fails, and `incomplete` when the stream ends without a provider finish
reason. Other message kinds and messages saved without this field leave
`FinishReason` null. A failed frame still publishes `ChatFrameFailed` with the
full error details.

## Global events

The backend has one event stream shared by all sessions. In the default
human-readable mode (`SetHumanOutput true`), events are queued for manual
inspection. Use `QueryGlobalEvents` with a count to dequeue up to that many
events, and `ClearGlobalEvents` to discard everything still queued. Both commands
work while the backend is idle and are unaffected by switching sessions. Events
already queued for a closed session remain available and keep that session's ID.

In non-human-readable mode (`SetHumanOutput false`, set by `BackendController`
during `StartAsync`), the backend pushes each event as a separate JSON message
on the output channel instead of queueing it. Switching from human-readable to
non-human-readable mode flushes any already queued events first.
`BackendController.GlobalEvents` exposes pushed events as a
`ChannelReader<GlobalEvent>`; read it after `StartAsync` returns.

Every event has a numeric `Kind`, a `SessionId`, and `CreatedAt`, plus the
payload fields relevant to its kind. Error events carry an `Error` object using
the same shape as command errors. Event kinds are:

- `SessionLoaded`: a session was opened and is ready for session commands.
- `SessionLoadFailed`: opening a valid session ID failed; `Error` describes the
  failure. The backend remains available and is idle if the failed open detached
  the previously loaded session.
- `MessageAppended`: `Message` was appended.
- `MessageChunkAppended`: `Chunk` was appended.
- `MessageChunkFlushed`: `Message` received its pending chunks.
- `ChatFrameFinished`: the background streaming frame completed or was stopped
  normally, after pending chunks were flushed.
- `ChatFrameFailed`: the background streaming frame failed outside a normal
  stop; `Error` describes the failure. This replaces `ChatFrameFinished` for
  that frame, and later frames can still start.

## Backend protocol and controller

The backend command protocol has one command line, one line per argument, then a
blank line. Every JSON message has a `type` field: `result` for command
responses and `event` for pushed events. A result message has the usual `ok`,
`result`, and `error` fields. An event message has an `event` field containing
the `GlobalEvent`. Each message is followed by a blank line. This framing travels
over stdin/stdout, anonymous pipes, or a named pipe.
`Mochi.Protocol.Backend.BackendProtocol` implements both sides, including
base64-encoding arguments that contain newlines or would otherwise be read as
protocol lines.

`Mochi.Client.BackendController` owns a backend process and exposes typed
command execution:

```csharp
using Mochi.Client;
using Mochi.Protocol.Sessions;

var options = new BackendControllerOptions
{
    BackendExecutablePath = "path/to/Mochi.Backend.exe",
    WorkingDirectory = "path/to/backend-work-directory",
    SnapshotPath = "path/to/backend-config.json"
};

await using (var controller = new BackendController(options))
{
    var status = await controller.StartAsync();
    var sessions = await controller.SendAsync<SessionMetadata[]>("QuerySessions");
}
```

`BackendExecutablePath` points to the backend apphost `Mochi.Backend.exe`, not
`Mochi.Backend.dll`.
By default the controller creates two anonymous pipes and passes their client
handles and endpoints to the backend through `MOCHI_BACKEND_INPUT_HANDLE` and
`MOCHI_BACKEND_OUTPUT_HANDLE`. Set `PipeName` to use one duplex named pipe
instead: the controller creates the pipe server and starts the backend with
`MOCHI_BACKEND_PIPE`; the backend connects to that pipe for all protocol traffic.
The CLI exposes this as `--pipe <name>`. Each side's `BackendChannelService` owns
channel setup and protocol I/O, while the controller only owns process lifecycle
and snapshot handling. A backend launched directly without either channel
environment variable still uses stdin/stdout.
`StartAsync` writes a default config snapshot when the snapshot file does not
exist, starts the backend, disables human-readable backend output with
`SetHumanOutput`, and returns its status. `SendAsync<T>` waits for and
deserializes the response to its command while pushed events are delivered to
`GlobalEvents`. `StopAsync` and `DisposeAsync` release the process. Commands are
serialized so only one command is in flight at a time.

A `BackendController` represents one backend run and cannot be reused:
`StartAsync` succeeds only once, and calling it again after an exit, `StopAsync`,
or `DisposeAsync` throws. To restart after an exit or stop, dispose the old
controller and create a new `BackendController` with the same options. The CLI
does this replacement automatically.

If a command throws, the backend writes an error result and keeps serving later
commands. The response has `type: "result"`, `ok: 0`, and an `error` object with
the exception type, message, and stack trace. `BackendProtocol.ReadResultAsync`
throws a `BackendCommandException` carrying that `BackendError`; the controller
and CLI surface its message.

## Manual CLI

`Mochi.Cli` is a manual-testing client on top of the controller. From the
repository root, run it interactively with the backend working directory:

```powershell
dotnet run --project Mochi.Cli -- --workdir Mochi.Backend
```

Enter one backend command per line. Arguments use shell-style quotes, so a JSON
argument can be passed with single quotes, and a text argument can contain spaces
inside double quotes:

```text
> QuerySessions garden notes
> AddUserText "hello world"
> SetMetadata '{"SessionId":"...","SummaryName":"...","Workspace":"...","CreatedAt":1}'
```

The command result is printed as indented JSON, and pushed backend events are
printed automatically as indented `type: event` messages. With remaining
arguments, the CLI runs one command and exits; without them, it reads stdin
until EOF or `:quit`.
Arguments already split by the invoking shell are passed through unchanged; pass
one quoted command-line string to run it through the CLI's shell parser.
Unclosed quotes and a trailing backslash continue from the next input line, as in
bash. Use the backend command `GetCommands` to list every registered command.

In interactive mode, if the backend exits, the CLI restarts it automatically.
If the backend exits 3 times within 10 seconds without any user command, automatic
restart pauses and prints a notice; sending a command or `:restart` resumes it.

```powershell
dotnet run --project Mochi.Cli -- --workdir Mochi.Backend GetBackendStatus
dotnet run --project Mochi.Cli -- --workdir Mochi.Backend "QuerySessions 'garden notes'"
```

Options are `--backend <apphost>`, `--workdir <dir>`, `--snapshot <file>`, and
`--pipe <name>`; use `--` to end CLI options. The default backend apphost is found in
`Mochi.Backend/bin/<configuration>/<tfm>/Mochi.Backend.exe` beside the CLI build
output, the default working directory is the current directory, and the default
snapshot is `<workdir>/mochi.backend.conf.json`. Built-ins are `:restart`, `:help`,
and `:quit`.

The command-line splitter supports single quotes, double quotes (including the
shell rules for backslash before `$`, `` ` ``, `"`, `\`, and newline), backslash
escapes outside quotes, adjacent quoted segments, empty quoted arguments, and `#`
comments at the start of a word. It does not expand variables, globs, or command
substitutions, and does not implement shell operators such as pipes or `;`.

## Backend configuration snapshot

The backend and controller share the `MochiConfig` model. The backend reads its
configuration once from the JSON file named by the `MOCHI_BACKEND_CONFIG`
environment variable, or from `mochi.backend.conf.json` in its working directory
when that variable is not set. The model API key is read from the
`MOCHI_BACKEND_API_KEY` environment variable when the backend starts:

```powershell
$env:MOCHI_BACKEND_API_KEY = "sk-..."
```

The key is not part of the configuration snapshot. A controller or CLI started
from the same shell passes the variable to the backend automatically. The JSON
file shape is:

```json
{
  "app": {
    "data": "./data",
    "base_url": "https://api.deepseek.com",
    "model": "deepseek-flash",
    "thinking": null,
    "auto_flush_chunk_time": 1
  }
}
```

This snapshot is the execution configuration (`data`, `base_url`,
`model`, `thinking`, and `auto_flush_chunk_time`), not a saved backend session.
It is read only at startup, so changing the file or the desired configuration
requires restarting the backend. `BackendSnapshotService.WriteAsync(config)` writes
the snapshot; dispose the current controller and create a new controller to start
the backend with it.

## Backend status

Use `GetBackendStatus` to ask whether the backend is idle and which session is
loaded. `SessionId` is empty when `IsIdle` is true.

```text
GetBackendStatus
<blank line>
```

```json
{
  "type": "result",
  "ok": 1,
  "result": {
    "IsIdle": false,
    "SessionId": "32-character-guid"
  }
}
```

Use `GetCommands` with no arguments to get all available backend command names.

## License

This project is licensed under the [MIT License](LICENSE).
