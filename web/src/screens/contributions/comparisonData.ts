import type { ReactNode } from 'react';
import type { ComparedRecord, LinkedRecord, ProposalItem } from '../../api';
import type { ComparisonRecord } from '../../components';
import { itemTitle } from '../../lib/proposal';
import { typeLabel } from '../../lib/records';
import { describeValue, type NameLookup } from './values';

/** Formats a document value for the comparison. Unknown shapes still show readable text. */
export function formatFieldValue(
  field: string,
  value: unknown,
  nameOf: NameLookup = () => null,
): string {
  return describeValue(field, value, nameOf);
}

/**
 * Names for a comparison: records of the proposal by their proposed title, published records it
 * links to by their published name.
 */
export function comparisonNames(
  records: readonly Pick<ComparedRecord, 'ref' | 'title'>[],
  linked?: Record<string, LinkedRecord> | null,
  items?: readonly ProposalItem[] | null,
): NameLookup {
  return (id) => {
    const record = records.find((entry) => entry.ref === id);
    if (record?.title) return record.title;
    const item = items?.find((entry) => entry.ref === id);
    if (item && itemTitle(item)) return itemTitle(item);
    return linked?.[id]?.name ?? null;
  };
}

export function toComparisonRecords(
  records: readonly ComparedRecord[],
  link?: (record: ComparedRecord) => ReactNode,
  details?: (record: ComparedRecord) => ReactNode,
): ComparisonRecord[] {
  return records.map((record) => ({
    ref: record.ref,
    label: record.label,
    title: record.title || 'Untitled',
    typeLabel: typeLabel(record.type),
    changes: record.changes,
    link: link?.(record),
    details: details?.(record),
  }));
}
