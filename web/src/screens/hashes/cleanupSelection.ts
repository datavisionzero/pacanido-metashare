import type { CleanupSelection, MemberHashContributions, VideoRef } from '../../api';

// The selection of the cleanup after misuse: the matches and confirmations a reviewer chose to remove. Pure helpers,
// so the screen and its tests share the rules.

export type EntryKind = 'matches' | 'confirmations';

export interface Selection {
  matches: ReadonlySet<number>;
  confirmations: ReadonlySet<number>;
}

export const EMPTY_SELECTION: Selection = { matches: new Set(), confirmations: new Set() };

export function toggleEntry(selection: Selection, kind: EntryKind, id: number): Selection {
  const next = new Set(selection[kind]);
  if (next.has(id)) next.delete(id);
  else next.add(id);
  return { ...selection, [kind]: next };
}

/** Selects or clears every listed entry of one kind. */
export function setAllEntries(
  selection: Selection,
  kind: EntryKind,
  ids: readonly number[],
  selected: boolean,
): Selection {
  const next = new Set(selection[kind]);
  for (const id of ids) {
    if (selected) next.add(id);
    else next.delete(id);
  }
  return { ...selection, [kind]: next };
}

/** Drops selected entries that are no longer listed, for example after a reload. */
export function pruneSelection(selection: Selection, data: MemberHashContributions): Selection {
  const matches = new Set(data.matches.map((match) => match.associationId));
  const confirmations = new Set(data.confirmations.map((entry) => entry.confirmationId));
  return {
    matches: new Set([...selection.matches].filter((id) => matches.has(id))),
    confirmations: new Set([...selection.confirmations].filter((id) => confirmations.has(id))),
  };
}

export function selectionSize(selection: Selection): number {
  return selection.matches.size + selection.confirmations.size;
}

/** The request body: IDs in ascending order, so equal selections send equal requests. */
export function selectionBody(selection: Selection): CleanupSelection {
  return {
    associationIds: [...selection.matches].sort((a, b) => a - b),
    confirmationIds: [...selection.confirmations].sort((a, b) => a - b),
  };
}

/** A stable key of the selection. A preview applies only while the key is unchanged. */
export function selectionKey(selection: Selection): string {
  const body = selectionBody(selection);
  return `${body.associationIds.join(',')}|${body.confirmationIds.join(',')}`;
}

/** Whether every listed entry of the kind is selected. False for an empty list. */
export function allSelected(
  selection: Selection,
  kind: EntryKind,
  ids: readonly number[],
): boolean {
  return ids.length > 0 && ids.every((id) => selection[kind].has(id));
}

/** The names of videos by ID, from the listed entries and any videos the server named. */
export function videoTitles(
  ids: readonly string[],
  data: MemberHashContributions | undefined,
  known: readonly VideoRef[] = [],
): string[] {
  const names = new Map<string, string>();
  for (const video of known) names.set(video.id, video.title);
  for (const entry of [...(data?.matches ?? []), ...(data?.confirmations ?? [])]) {
    names.set(entry.video.id, entry.video.title);
  }
  return ids.map((id) => names.get(id) ?? 'A video no longer listed');
}

/** The `since` parameter for a chosen calendar date: midnight UTC of that day, or null for no limit. */
export function sinceParam(date: string): string | null {
  return /^\d{4}-\d{2}-\d{2}$/.test(date) ? `${date}T00:00:00Z` : null;
}
