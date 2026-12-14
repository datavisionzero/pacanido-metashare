import type { ReactNode } from 'react';
import { Badge, StatusLabel, type ChangeKind } from './StatusLabel';
import './Comparison.css';

// The comparison shared by the preview, the contributor's submission page, and the review page.

export interface ComparisonChange {
  field: string;
  kind: ChangeKind;
  before?: unknown;
  after?: unknown;
}

export interface ComparisonRecord {
  ref: string;
  label: 'New' | 'Edit';
  title: string;
  /** For example "Video". */
  typeLabel: string;
  changes: readonly ComparisonChange[];
  /** A link to the published record, when there is one. */
  link?: ReactNode;
}

interface ComparisonProps {
  records: readonly ComparisonRecord[];
  fieldLabel: (field: string) => string;
  formatValue: (field: string, value: unknown) => string;
  /** Content shown under a record, for example messages that link back to the editor. */
  renderExtra?: (record: ComparisonRecord) => ReactNode;
  headingLevel?: 2 | 3;
}

/**
 * Lists each affected record with its proposed changes. An edited record shows the published and
 * proposed values side by side; a new record shows every value it will publish. Each change
 * carries a text label as well as a color.
 */
export function Comparison({
  records,
  fieldLabel,
  formatValue,
  renderExtra,
  headingLevel = 2,
}: ComparisonProps) {
  const Heading = `h${headingLevel}` as const;
  return (
    <div className="comparison">
      {records.map((record) => {
        const isNew = record.label === 'New';
        return (
          <section key={record.ref} className="comparison-record" aria-label={record.title}>
            <div className="comparison-record-heading">
              <Badge tone={isNew ? 'accent' : 'neutral'}>{isNew ? 'New record' : 'Edit'}</Badge>
              <span className="text-meta">{record.typeLabel}</span>
              <Heading className="comparison-title">{record.title}</Heading>
              {record.link && <span className="comparison-link">{record.link}</span>}
            </div>
            {record.changes.length === 0 ? (
              <p className="text-secondary">No changes to the published values.</p>
            ) : (
              <table className="comparison-table">
                <caption className="visually-hidden">
                  {isNew
                    ? `Values of the new record ${record.title}`
                    : `Changes to ${record.title}`}
                </caption>
                <thead>
                  <tr>
                    <th scope="col">Field</th>
                    <th scope="col">Change</th>
                    {!isNew && <th scope="col">Published</th>}
                    <th scope="col">{isNew ? 'Value' : 'Proposed'}</th>
                  </tr>
                </thead>
                <tbody>
                  {record.changes.map((change) => (
                    <tr key={change.field} className={`comparison-row comparison-${change.kind}`}>
                      <th scope="row">{fieldLabel(change.field)}</th>
                      <td>
                        <StatusLabel change={change.kind} />
                      </td>
                      {!isNew && (
                        <td className="comparison-before">
                          <Value text={formatValue(change.field, change.before)} />
                        </td>
                      )}
                      <td className="comparison-after">
                        <Value text={formatValue(change.field, change.after)} />
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
            {renderExtra?.(record)}
          </section>
        );
      })}
    </div>
  );
}

function Value({ text }: { text: string }) {
  return text ? (
    <span className="comparison-value">{text}</span>
  ) : (
    <span className="text-muted">—</span>
  );
}
