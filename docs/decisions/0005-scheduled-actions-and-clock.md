# 0005 Durable scheduled actions and a controllable clock

**Status** — Accepted

**Date** — 2026-12-14

## Context

[Deadlines](../../Vision.md#deadlines-and-recovery-after-downtime) are stored when their trigger occurs, survive restarts, run once per event, and recheck state before acting. Tests must move time forward without waiting.

## Decision

**One table.** `scheduled_actions` holds the kind, the subject and its revision, the due time, and a state (`pending`, `done`, `cancelled`). A unique key per kind and subject revision prevents duplicates. The triggering transaction inserts the row. Cancelling is an update in the transaction that makes the action obsolete.

**One worker.** A hosted background service polls for due rows with `FOR UPDATE SKIP LOCKED`. For each row it opens a transaction, reloads the subject, rechecks state, revision, permissions, and restrictions, then acts or marks the row obsolete. Handlers are idempotent. After downtime the worker processes each subject's overdue actions in order of consequence, so a closure suppresses the reminder that preceded it. Expiry that affects access, such as an invitation or a recovery code, is also computed from stored timestamps at read time and never depends on cleanup having run.

**One clock.** All code reads time from `TimeProvider`. Extended tests replace it with a fake provider and call the worker's `RunDueAsync` directly. The private fixture host (record 0006) exposes the same control over HTTP for browser tests. The production binary has no such endpoint.

Alternative considered: a job library such as Hangfire or Quartz. Rejected because the handlers must recheck domain state in the same transaction anyway, and one table is easier to back up, restore, and test.

## Consequences

Deadlines are ordinary rows that a restore brings back. Polling adds a delay of a few seconds to scheduled work, which no deadline in the vision notices. A second application instance is safe for the worker because of row locks.
