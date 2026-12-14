# pacanido Metashare

Metashare is a self-hosted community catalog for video metadata. Members contribute and review records in a web app or submit changes from external editors. A pacanido library can identify files by OSHash and retrieve published metadata. Video files stay with their owners.

**Project status** — The product vision and implementation handoff are ready. This checkout contains documentation, [brand assets](design/share/), and a [clickable UI study](design/concept/README.md). There is no runnable application yet.

## Development handoff

| Document | Purpose |
|---|---|
| [Product vision](Vision.md) | Approved behavior, defaults, constraints, and release policy |
| [UI direction](design/concept/README.md) | Desktop reference, responsive sketch, and visual values for the first React screens |
| [Agent instructions](AGENTS.md) | Working rules for this repository |
| [Implementation plan](docs/Implementation-Plan.md) | First assignment, delivery order, dependencies, and progress |
| [Acceptance criteria](docs/Acceptance-Criteria.md) | Scenarios, expected outcomes, and verification methods |
| [Decision records](docs/decisions/README.md) | Engineering choices, open product questions, and their reasons |
| [Verification records](docs/verification/README.md) | Evidence for each acceptance case by milestone |

### Starting an implementation session

Use the following assignment when handing the repository to a development agent.

> Implement the complete pacanido Metashare product described in Vision.md. Follow AGENTS.md. Read the implementation plan and acceptance criteria, inspect the current checkout, and resume at the first unfinished task. On a fresh checkout, start with M1 and deliver the working community workflow from an empty share to a Reader's successful remote lookup. Continue through all milestones without waiting for review and apply the milestone gate in AGENTS.md. Make routine engineering decisions independently. Preserve the approved product rules and keep changes to pacanido itself outside this assignment. Keep the progress table current and distinguish completed checks from pending nightly verification. Finish with the evidence for each milestone and any remaining external dependencies.

## License

[MIT](LICENSE)
