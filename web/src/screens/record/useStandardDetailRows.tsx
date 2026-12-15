import type { ReactNode } from 'react';
import { useActiveProfile, type RecordView } from '../../api';
import { formatCalendarDate } from '../../lib/format';
import { fieldLabel } from '../../lib/profileForms';
import { fieldsOf } from '../../lib/recordSchema';
import { OutboundLink } from './ProfileDetails';

export interface StandardDetailRow {
  term: string;
  value: ReactNode;
}

/** The standard details of a person, studio, or source: birth date, handle, website, and social links. */
export function useStandardDetailRows(record: RecordView): StandardDetailRow[] {
  const profile = useActiveProfile().data;
  return fieldsOf(record.type).flatMap((spec): StandardDetailRow[] => {
    if (!['birthDate', 'handle', 'websiteUrl'].includes(spec.name) && spec.group !== 'online')
      return [];
    const value = record.document[spec.name];
    if (typeof value !== 'string' || !value.trim()) return [];
    const term = fieldLabel(profile, record.type, spec);
    if (spec.kind === 'date') return [{ term, value: formatCalendarDate(value) }];
    if (spec.kind === 'url') return [{ term, value: <OutboundLink href={value} /> }];
    return [{ term, value }];
  });
}
