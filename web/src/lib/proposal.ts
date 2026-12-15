import type { ProposalItem, RecordDocument, RecordType } from '../api';
import { creditsValue, fieldsOf, primaryField, textValue, type Credit } from './recordSchema';

// Pure helpers for a proposal: the records of one draft or submission that are decided together.

/** JSON with object keys sorted, so equal content compares equal regardless of key order. */
export function stableStringify(value: unknown): string {
  return JSON.stringify(value, (_key, entry: unknown) => {
    if (entry && typeof entry === 'object' && !Array.isArray(entry)) {
      return Object.fromEntries(
        Object.entries(entry as Record<string, unknown>).sort(([a], [b]) => (a < b ? -1 : 1)),
      );
    }
    return entry;
  });
}

/** Removes empty optional values, so an untouched field and a cleared one compare equal. */
function isEmpty(value: unknown): boolean {
  return (
    value === undefined ||
    value === null ||
    value === '' ||
    (Array.isArray(value) && value.length === 0)
  );
}

/** The proposal as it is saved: empty members removed. */
export function normalizeItems(items: readonly ProposalItem[]): ProposalItem[] {
  return items.map((item) => {
    const document = Object.fromEntries(
      Object.entries(item.document).filter(
        ([key, value]) => key === primaryField(item.type) || !isEmpty(value),
      ),
    );
    const next: ProposalItem = {
      ref: item.ref,
      type: item.type,
      action: item.action,
      document,
    };
    if (item.baseRevision !== undefined) next.baseRevision = item.baseRevision;
    if (item.versions && item.versions.length > 0) next.versions = item.versions;
    if (item.removedVersions && item.removedVersions.length > 0) {
      next.removedVersions = item.removedVersions;
    }
    if (item.versionCorrections && item.versionCorrections.length > 0) {
      next.versionCorrections = item.versionCorrections;
    }
    if (item.explanation && item.explanation.trim()) next.explanation = item.explanation;
    return next;
  });
}

export function serializeItems(items: readonly ProposalItem[]): string {
  return stableStringify(normalizeItems(items));
}

/** Sets one document field. Empty optional values are removed. */
export function setField(
  type: RecordType,
  document: RecordDocument,
  field: string,
  value: unknown,
): RecordDocument {
  if (isEmpty(value) && field !== primaryField(type)) {
    return Object.fromEntries(Object.entries(document).filter(([key]) => key !== field));
  }
  return { ...document, [field]: value };
}

export function itemTitle(item: Pick<ProposalItem, 'type' | 'document'>): string {
  return textValue(item.document, primaryField(item.type)).trim();
}

/** Whether a new record has any content worth saving. */
export function hasContent(item: ProposalItem): boolean {
  return (
    Object.values(item.document).some(
      (value) => !isEmpty(value) && !(typeof value === 'string' && value.trim() === ''),
    ) || (item.versions?.length ?? 0) > 0
  );
}

/** A temporary reference not used by any item yet: new-1, new-2, … */
export function nextRef(items: readonly ProposalItem[]): string {
  const used = new Set(items.map((item) => item.ref));
  let index = 1;
  while (used.has(`new-${index}`)) index++;
  return `new-${index}`;
}

export function replaceItem(items: readonly ProposalItem[], item: ProposalItem): ProposalItem[] {
  const index = items.findIndex((candidate) => candidate.ref === item.ref);
  if (index === -1) return [...items, item];
  return items.map((candidate, position) => (position === index ? item : candidate));
}

/** Replaces every link to `from` with `to` (or removes it when `to` is null) in all documents. */
export function rewriteLinks(
  items: readonly ProposalItem[],
  from: string,
  to: string | null,
): ProposalItem[] {
  return items.map((item) => {
    let document = item.document;
    let changed = false;
    for (const field of fieldsOf(item.type)) {
      if (!field.target) continue;
      if (field.kind === 'reference' && textValue(document, field.name) === from) {
        document = setField(item.type, document, field.name, to ?? '');
        changed = true;
      } else if (field.kind === 'referenceList') {
        const value: unknown = document[field.name];
        if (Array.isArray(value) && (value as unknown[]).includes(from)) {
          const ids = value as unknown[];
          const next = to
            ? [...new Set(ids.map((id) => (id === from ? to : id)))]
            : ids.filter((id) => id !== from);
          document = setField(item.type, document, field.name, next);
          changed = true;
        }
      } else if (field.kind === 'credits') {
        const credits = creditsValue(document);
        if (credits.some((credit) => credit.personId === from)) {
          const next: Credit[] = [];
          for (const credit of credits) {
            const personId = credit.personId === from ? to : credit.personId;
            if (!personId) continue;
            if (next.some((c) => c.personId === personId && c.role === credit.role)) continue;
            next.push({ personId, role: credit.role });
          }
          document = setField(item.type, document, 'credits', next);
          changed = true;
        }
      }
    }
    return changed ? { ...item, document } : item;
  });
}

/** Removes a record from the proposal and every link to it. */
export function removeItem(items: readonly ProposalItem[], ref: string): ProposalItem[] {
  return rewriteLinks(
    items.filter((item) => item.ref !== ref),
    ref,
    null,
  );
}

/** Orders credits Actor first, then Director, keeping the order within each role. */
export function orderCredits(credits: readonly Credit[]): Credit[] {
  return [
    ...credits.filter((credit) => credit.role === 'Actor'),
    ...credits.filter((credit) => credit.role === 'Director'),
  ];
}

/** Moves the credit at `index` within its role by `delta` positions. */
export function moveCredit(credits: readonly Credit[], role: string, index: number, delta: number) {
  const ofRole = credits.filter((credit) => credit.role === role);
  const target = index + delta;
  if (index < 0 || index >= ofRole.length || target < 0 || target >= ofRole.length) {
    return orderCredits(credits);
  }
  const moved = [...ofRole];
  const [entry] = moved.splice(index, 1);
  if (entry) moved.splice(target, 0, entry);
  const others = credits.filter((credit) => credit.role !== role);
  return orderCredits([...others, ...moved]);
}
