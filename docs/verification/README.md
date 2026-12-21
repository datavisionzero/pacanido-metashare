# Verification records

Each milestone has one file with the evidence for its [acceptance cases](../Acceptance-Criteria.md). The [progress table](../Implementation-Plan.md#progress) only summarizes these files.

| Milestone | Record |
|---|---|
| M1 First community workflow | [M1.md](M1.md) |
| M2 Membership and review | [M2.md](M2.md) |
| M3 Catalog lifecycle and recovery | [M3.md](M3.md) |
| M4 External applications | [M4.md](M4.md) |
| M5 Community experience | [M5.md](M5.md) |
| M6 Operations and releases | [M6.md](M6.md) |
| M7 Follow-up from the first release candidate | [M7.md](M7.md) |
| MF1, MF2 and MF3 Metashare-first, by phase of the [task list](../Metashare-First-Plan.md) | [Metashare-First.md](Metashare-First.md) |

The [reconciliation](Reconciliation.md) maps every vision requirement to its code, tests, and status, and keeps the open points of the records M1 to M6 in one list (M6-09).

## Columns

| Column | Content |
|---|---|
| Case | The ID from the acceptance criteria |
| Commit | The short hash of the commit that was tested |
| Evidence | The test name. For a Review or Client case, a short note on what was inspected and observed. A Client case also names the pacanido version |
| Local | The result of the latest local run with its date |
| Nightly | The result of the latest nightly run with a link to the run |
| Remaining work | What is still missing, or the external dependency that blocks the case |

Use these values for both result columns.

| Value | Meaning |
|---|---|
| Pending | The case has not run yet. A planned or written test has no result until it runs |
| Passed | The latest run met the expected outcome |
| Failed | The latest run did not meet it. Describe the failure under remaining work |
| Blocked | The case cannot run because of an external dependency. Name it under remaining work |

## Keeping the records current

- Update the row whenever a case runs again. Keep only the latest result.
- Add a row when the acceptance criteria gain a case and remove none without removing the case there.
- Commit the record of a milestone together with that milestone.
- Keep credentials, personal data, private payloads, and lookup hashes out of every record.
