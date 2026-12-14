import type { ReactNode } from 'react';
import type { ComparedRecord } from '../../api';
import type { ComparisonRecord } from '../../components';
import { formatCalendarDate } from '../../lib/format';
import { typeLabel } from '../../lib/records';

const DATE_FIELDS = new Set(['publishedOn', 'recordedOn']);

/** Formats a document value for the comparison. Unknown shapes still show readable text. */
export function formatFieldValue(field: string, value: unknown): string {
  if (value === null || value === undefined || value === '') return '';
  if (typeof value === 'string') return DATE_FIELDS.has(field) ? formatCalendarDate(value) : value;
  if (typeof value === 'number' || typeof value === 'boolean') return String(value);
  if (Array.isArray(value)) {
    return value
      .map((entry: unknown) => {
        if (entry && typeof entry === 'object') {
          const named = entry as { name?: unknown; title?: unknown };
          if (typeof named.name === 'string') return named.name;
          if (typeof named.title === 'string') return named.title;
        }
        return formatFieldValue(field, entry);
      })
      .filter(Boolean)
      .join(', ');
  }
  return JSON.stringify(value);
}

export function toComparisonRecords(
  records: readonly ComparedRecord[],
  link?: (record: ComparedRecord) => ReactNode,
): ComparisonRecord[] {
  return records.map((record) => ({
    ref: record.ref,
    label: record.label,
    title: record.title,
    typeLabel: typeLabel(record.type),
    changes: record.changes,
    link: link?.(record),
  }));
}
