import type { RecordDocument, RecordType } from '../../api';
import { fieldsOf } from '../../lib/recordSchema';
import { RestrictedMarker } from './Restricted';
import { reportFieldLabel } from './reportLabels';

// Raw record values as reviewers inspect them in the content review: text as text, lists as lists, linked records by
// their IDs. Nothing here is filtered, so these components only appear on reviewer screens.

function scalar(value: unknown): string {
  if (typeof value === 'string') return value;
  if (typeof value === 'number' || typeof value === 'boolean') return String(value);
  return JSON.stringify(value);
}

/** One stored value: a text, a list, or credits. Empty values say so. */
export function ValueView({ value, field }: { value: unknown; field: string }) {
  if (
    value === null ||
    value === undefined ||
    value === '' ||
    (Array.isArray(value) && value.length === 0)
  ) {
    return <span className="text-muted">Empty</span>;
  }
  if (Array.isArray(value)) {
    return (
      <ul>
        {value.map((item, index) => {
          if (field === 'credits' && typeof item === 'object' && item !== null) {
            const { personId, role } = item as { personId?: unknown; role?: unknown };
            return (
              <li key={index}>
                {scalar(personId)} ({scalar(role)})
              </li>
            );
          }
          return <li key={index}>{scalar(item)}</li>;
        })}
      </ul>
    );
  }
  return <>{scalar(value)}</>;
}

/** Every field of a stored document in schema order, with hidden fields marked Restricted. */
export function RecordDocumentList({
  type,
  document,
  hidden,
}: {
  type: RecordType;
  document: RecordDocument;
  hidden: readonly string[];
}) {
  const known = fieldsOf(type).map((field) => field.name);
  const names = [
    ...known,
    ...Object.keys(document)
      .filter((name) => !known.includes(name))
      .sort(),
  ].filter((name) => {
    const value = document[name];
    return (
      value !== undefined &&
      value !== null &&
      value !== '' &&
      !(Array.isArray(value) && value.length === 0)
    );
  });
  return (
    <dl className="inspect-document">
      {names.map((name) => (
        <div key={name}>
          <dt>
            <span className="restricted-field">
              {reportFieldLabel(name, type)}
              {hidden.includes(name) && <RestrictedMarker />}
            </span>
          </dt>
          <dd>
            <ValueView value={document[name]} field={name} />
          </dd>
        </div>
      ))}
    </dl>
  );
}
