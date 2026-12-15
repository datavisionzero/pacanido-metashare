import type { FieldChange, MergeChoices, MergeField, MergePreview, MergeSide } from '../../api';
import { formatCount } from '../../lib/format';
import { fieldLabel, typeLabel } from '../../lib/records';

// Pure helpers of the history comparison and the merge preview.

const LINK_FIELDS = new Set([
  'studioIds',
  'categoryIds',
  'genreIds',
  'tagIds',
  'credits',
  'sourceId',
  'ownerPersonId',
  'parentId',
]);

/** The record IDs a comparison mentions, so links read as names. */
export function linkedIds(changes: readonly FieldChange[]): string[] {
  const ids = new Set<string>();
  const collect = (value: unknown) => {
    if (typeof value === 'string') ids.add(value);
    else if (Array.isArray(value)) value.forEach(collect);
    else if (value && typeof value === 'object') {
      const personId = (value as Record<string, unknown>).personId;
      if (typeof personId === 'string') ids.add(personId);
    }
  };
  for (const change of changes) {
    if (!LINK_FIELDS.has(change.field)) continue;
    collect(change.before);
    collect(change.after);
    for (const item of change.items ?? []) {
      collect(item.before);
      collect(item.after);
      if (change.field === 'credits') ids.add(item.key.split(':').pop() ?? '');
    }
  }
  ids.delete('');
  return [...ids];
}

/** The choice a field needs, from the reviewer's choices or the plan's default. */
export function fieldSide(field: MergeField, choices: MergeChoices): MergeSide | null {
  return choices.fields?.[field.field] ?? field.choice ?? null;
}

/** Sets or clears one field choice. */
export function withFieldChoice(
  choices: MergeChoices,
  field: string,
  side: MergeSide | null,
): MergeChoices {
  const fields = Object.fromEntries(
    Object.entries(choices.fields ?? {}).filter(([name]) => name !== field),
  );
  if (side) fields[field] = side;
  return { ...choices, fields };
}

/** What moves to the kept record, as short sentences for the summary. */
export function mergeSummary(preview: MergePreview): string[] {
  const lines: string[] = [];
  const singular = typeLabel(preview.type).toLowerCase();
  if (preview.versions) {
    lines.push(
      preview.versions.retired > 0
        ? `${formatCount(preview.versions.retired, 'file version')} with ${preview.versions.retired === 1 ? 'its' : 'their'} OSHash matches, confirmations, reports, and blocks move to the kept video (${preview.versions.total} of ${preview.versions.limit} allowed).`
        : 'The duplicate has no file versions to move.',
    );
  }
  lines.push(
    preview.incoming.count > 0
      ? `${formatCount(preview.incoming.count, 'record')} that link${preview.incoming.count === 1 ? 's' : ''} to the duplicate will link to the kept ${singular}.`
      : `No other record links to the duplicate.`,
  );
  const combined = preview.fields.filter((field) => (field.added?.length ?? 0) > 0);
  if (combined.length > 0) {
    lines.push(
      `Combined from the duplicate: ${combined.map((field) => fieldLabel(field.field)).join(', ')}.`,
    );
  }
  if (preview.closingSubmissions > 0) {
    lines.push(
      `${formatCount(preview.closingSubmissions, 'open request')} about the duplicate close${preview.closingSubmissions === 1 ? 's' : ''}, and the authors are told.`,
    );
  }
  lines.push(
    `The duplicate’s ID keeps working: links and searches for it open the kept ${singular}.`,
  );
  return lines;
}
