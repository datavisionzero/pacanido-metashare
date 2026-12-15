import { useRecords } from '../../api';
import { documentTitle } from '../../lib/records';

/** The names of selected records, loaded from their record pages. Unavailable records read neutrally. */
export function useRecordNames(ids: readonly string[]): (id: string) => string {
  const { records, pending } = useRecords(ids);
  return (id) => {
    const record = records.get(id);
    if (record) return documentTitle(record.document);
    return pending ? '…' : 'Unavailable record';
  };
}
