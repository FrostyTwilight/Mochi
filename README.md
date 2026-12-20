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
  "CreatedAt": 1766230000000
}
```

`SummaryName` starts empty. On the first chat completion request for a session,
the backend enables DeepSeek's conversation title option (`Title.Enabled`) and
stores the title returned in the final streaming chunk (`delta.title`; see the
[Conversation Title guide](https://api-docs.deepseek.com/guides/conversation_title/)).
Later chat completion requests do not ask for another title and do not replace it.
If the completion does not return a title, `SummaryName` remains empty.

The session table is stored in `<data>/sessions.db` (SQLite, table `Sessions`)
and contains every session's `SessionId`, `SummaryName`, and `CreatedAt`. Entries
are added when sessions are opened or created, and missing entries or summaries
are rebuilt from `metadata.json` files during queries.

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
