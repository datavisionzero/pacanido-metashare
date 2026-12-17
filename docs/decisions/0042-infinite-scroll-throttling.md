# 0042 Throttle automatic list requests in the browser

**Status** — Accepted

**Date** — 2026-12-17

## Context

[Infinite scroll](0040-audit-log-infinite-scroll.md) allows one continuation at a time. With fast responses, a spinning wheel can still trigger many successive requests. Waiting for all scrolling to stop would delay normal browsing.

## Decision

Apply the [shared throttle](../Design-Guide.md#infinite-scroll) in each list footer. Allow the first advance immediately, then space automatic starts at least 300 ms apart. Keep at most one pending advance so reaching the bottom during the interval still works. Manual loading and retry take precedence.

## Consequences

Each mounted footer needs a timestamp and at most one timer. No server counters, request logs or persistent browser state are needed. Separate tabs and direct API calls remain independent.
