import type { ProposalItem } from '../../api';
import { fieldsOf } from '../../lib/recordSchema';
import { describeValue, type NameLookup } from './values';

/**
 * Every field of a proposed record, for reviewers who want the full context of an edit beside
 * the changed fields. Empty fields are left out.
 */
export function FullRecord({ item, nameOf }: { item: ProposalItem; nameOf: NameLookup }) {
  const rows = fieldsOf(item.type).flatMap((field) => {
    const text = describeValue(field.name, item.document[field.name], nameOf);
    return text ? [{ field: field.name, label: field.label, text }] : [];
  });
  if (rows.length === 0) return null;
  return (
    <details className="full-record">
      <summary>Show the whole record as proposed</summary>
      <dl className="full-record-list">
        {rows.map((row) => (
          <div key={row.field}>
            <dt>{row.label}</dt>
            <dd>{row.text}</dd>
          </div>
        ))}
      </dl>
    </details>
  );
}
