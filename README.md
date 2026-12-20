# Mochi
NJUPT SAST 2026 C#/C++ WoC

## Session locking

The backend takes an exclusive OS file lock on
`<data>/sessions/<session-id>/.session.lock` whenever it opens or creates a
session. Only one backend process can hold that lock at a time; another
`OpenSession` attempt fails with the file-lock error and the backend exits.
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
  "CreatedAt": 1766230000000
}
```

`SummaryName` starts empty. On the first chat completion request for a session,
the backend enables DeepSeek's conversation title option (`Title.Enabled`) and
stores the title returned in the final streaming chunk (`delta.title`; see the
[Conversation Title guide](https://api-docs.deepseek.com/guides/conversation_title/)).
Later chat completion requests do not ask for another title and do not replace it.
If the completion does not return a title, `SummaryName` remains empty.

`Workspace` is the workspace assigned to the session. It starts empty and is
changed through `SetMetadata`; the backend does not infer it from the process
working directory.

The session table is stored in `<data>/sessions.db` (SQLite, table `Sessions`)
and contains every session's `SessionId`, `SummaryName`, `Workspace`, and
`CreatedAt`. Entries are added when sessions are opened or created, and missing
entries or fields are rebuilt from `metadata.json` files during queries. The
table is a cache of those files; when its schema changes, it is discarded and
rebuilt.

Use the `QuerySessions` command to query the table. With no arguments it lists
all sessions, newest first. With a name argument it returns sessions whose
summary contains that text, ignoring case.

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
commands return the resulting metadata.

Use `GetSessionMetadata` with a session ID to read another session's metadata
without opening or locking it. This leaves the currently open session unchanged
and also works when no session is open.

```text
GetMetadata
<blank line>
SetMetadata
{"SessionId":"32-character-guid","SummaryName":"Garden planning","Workspace":"D:\\projects\\garden","CreatedAt":1766230000000}
<blank line>
GetSessionMetadata
32-character-guid
<blank line>
```
