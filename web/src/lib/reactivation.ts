import type { ArchivedRecordView, ProposalItem } from '../api';
import { rewriteLinks } from './proposal';

// Reactivation inside a proposal (decision record 0019): an archived record joins the proposal as a `reactivate` item
// with its archived document, so the contributor never reenters the existing metadata.

/** The proposal item that reactivates the archived record unchanged. */
export function reactivationItem(view: ArchivedRecordView): ProposalItem {
  return {
    ref: view.recordId,
    type: view.type,
    action: 'reactivate',
    baseRevision: view.revision,
    document: view.document,
  };
}

/** Adds the archived record for reactivation unless the proposal already holds it. */
export function includeForReactivation(
  items: readonly ProposalItem[],
  view: ArchivedRecordView,
): ProposalItem[] {
  if (items.some((item) => item.ref === view.recordId)) return [...items];
  return [...items, reactivationItem(view)];
}

/**
 * Replaces a proposed new record with the reactivation of the archived record it duplicates. Links to the new record
 * now point to the archived one, and the reactivation takes the new record's place in the list, so a main record
 * stays first.
 */
export function replaceWithReactivation(
  items: readonly ProposalItem[],
  ref: string,
  view: ArchivedRecordView,
): ProposalItem[] {
  const index = items.findIndex((item) => item.ref === ref);
  const rest = rewriteLinks(
    items.filter((item) => item.ref !== ref && item.ref !== view.recordId),
    ref,
    view.recordId,
  );
  const position = index === -1 ? rest.length : Math.min(index, rest.length);
  return [...rest.slice(0, position), reactivationItem(view), ...rest.slice(position)];
}

/**
 * The record ID a field path of a preview message points to, such as `studioIds[0]`, `credits[1].personId`, or
 * `sourceId`. Null when the path does not name a link of the document.
 */
export function targetAtPath(
  item: ProposalItem | undefined,
  path: string | null | undefined,
): string | null {
  if (!item || !path) return null;
  const match = /^([A-Za-z]+)(?:\[(\d+)\])?(?:\.([A-Za-z]+))?$/.exec(path);
  if (!match) return null;
  const [, field, index, member] = match;
  let value: unknown = item.document[field ?? ''];
  if (index !== undefined)
    value = Array.isArray(value) ? (value as unknown[])[Number(index)] : undefined;
  if (member !== undefined) {
    value =
      value && typeof value === 'object' ? (value as Record<string, unknown>)[member] : undefined;
  }
  return typeof value === 'string' && value ? value : null;
}
