# Decision records

Record consequential engineering choices here so a later session can understand and revisit them. The [product vision](../../Vision.md) remains the source for product behavior. A decision record never overrides it.

## When to write a record

- **An engineering choice that shapes later work.** Examples are the project layout, a library, the database schema, search indexing, background processing, and test infrastructure. Skip routine choices that the code already explains.
- **An unresolved product conflict.** Use the status **Proposed**. Give a concrete example and a recommendation, then continue with independent work. Link the record from the [progress table](../Implementation-Plan.md#progress) until the question is answered. Move the answer into the vision once it is agreed.

## Format

Use one file per decision named `NNNN-short-title.md`. Number the files from `0001` in order of creation and keep each record short.

```markdown
# NNNN Title

**Status** — Proposed, Accepted, or Superseded by [NNNN](NNNN-short-title.md)

**Date** — YYYY-MM-DD

## Context

The situation, constraints, and the vision sections involved.

## Decision

The choice and the alternatives considered.

## Consequences

What becomes easier, what becomes harder, and what a later change would cost.
```

Leave the decision of an accepted record unchanged. Add a new record that supersedes it and update the status of the old one. Keep credentials, personal data, and lookup hashes out of every record.

## Index

Add each record to this table.

| Record | Status | Summary |
|---|---|---|
