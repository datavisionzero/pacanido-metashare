import { useRecords, type RecordDocument, type RecordType } from '../../api';
import { documentTitle } from '../../lib/records';
import { fieldsOf, linksOf } from '../../lib/recordSchema';
import { describeValue } from '../contributions/values';

/**
 * Every filled field of a record document, with linked records by name where they are published. Archived and other
 * unavailable links show their ID.
 */
export function DocumentFields({ type, document }: { type: RecordType; document: RecordDocument }) {
  const { records } = useRecords(linksOf(type, document).map((link) => link.id));
  const nameOf = (id: string) => {
    const linked = records.get(id);
    return linked ? documentTitle(linked.document) : null;
  };
  const rows = fieldsOf(type).flatMap((field) => {
    const text = describeValue(field.name, document[field.name], nameOf);
    return text ? [{ field: field.name, label: field.label, text }] : [];
  });
  if (rows.length === 0) return <p className="text-secondary">No details.</p>;
  return (
    <dl className="archive-details">
      {rows.map((row) => (
        <div key={row.field}>
          <dt>{row.label}</dt>
          <dd>{row.text}</dd>
        </div>
      ))}
    </dl>
  );
}
