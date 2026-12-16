import { Fragment, type ReactNode } from 'react';
import { Badge, StatusLabel, type ChangeKind } from './StatusLabel';
import './Comparison.css';

// The comparison shared by the preview, the contributor's submission page, and the review page.

export interface ComparisonItemChange {
  key: string;
  kind: ChangeKind;
  before?: unknown;
  after?: unknown;
}

export interface ComparisonChange {
  field: string;
  kind: ChangeKind;
  before?: unknown;
  after?: unknown;
  /** For collections: the changed items one by one. */
  items?: readonly ComparisonItemChange[] | null;
}

/** New and Edit, plus the requests to reactivate, archive, or reassign (decision record 0019). */
export type ComparisonLabel = 'New' | 'Edit' | 'Reactivate' | 'Archive' | 'Reassign';

const BADGES: Record<
  ComparisonLabel,
  { text: string; tone: 'accent' | 'neutral' | 'warning' | 'danger' }
> = {
  New: { text: 'New record', tone: 'accent' },
  Edit: { text: 'Edit', tone: 'neutral' },
  Reactivate: { text: 'Reactivate', tone: 'warning' },
  Archive: { text: 'Archive', tone: 'danger' },
  Reassign: { text: 'Reassign', tone: 'warning' },
};

export interface ComparisonRecord {
  ref: string;
  label: ComparisonLabel;
  title: string;
  /** For example "Video". */
  typeLabel: string;
  changes: readonly ComparisonChange[];
  /** A link to the published record, when there is one. */
  link?: ReactNode;
  /** Content shown under the record's heading, for example its file versions. */
  details?: ReactNode;
}

interface ComparisonProps {
  records: readonly ComparisonRecord[];
  fieldLabel: (field: string) => string;
  formatValue: (field: string, value: unknown) => string;
  /** Names one item of a collection change, for example a credit. */
  formatItem?: (field: string, key: string, value: unknown) => string;
  /** Content shown under a record, for example messages that link back to the editor. */
  renderExtra?: (record: ComparisonRecord) => ReactNode;
  headingLevel?: 2 | 3;
  /**
   * Renders a value as more than text, for example images side by side. `other` is the value on the other side.
   * Return null to fall back to the text of `formatValue`. `renderNote` gives the notes on one item of the value,
   * which a rendered value shows beside that item.
   */
  renderValue?: (
    field: string,
    value: unknown,
    side: 'before' | 'after',
    other: unknown,
    renderNote?: (item: string) => ReactNode,
  ) => ReactNode | null;
  /**
   * Renders notes beside a place of the comparison, for example targeted review comments: with `field` null for the
   * whole record, with `item` null for a field, and with both for one item of a collection.
   */
  renderNote?: (ref: string, field: string | null, item: string | null) => ReactNode;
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
  formatItem,
  renderExtra,
  headingLevel = 2,
  renderValue,
  renderNote,
}: ComparisonProps) {
  const Heading = `h${headingLevel}` as const;
  return (
    <div className="comparison">
      {records.map((record) => {
        const isNew = record.label === 'New';
        const badge = BADGES[record.label];
        return (
          <section key={record.ref} className="comparison-record" aria-label={record.title}>
            <div className="comparison-record-heading">
              <Badge tone={badge.tone}>{badge.text}</Badge>
              <span className="text-meta">{record.typeLabel}</span>
              <Heading className="comparison-title">{record.title}</Heading>
              {record.link && <span className="comparison-link">{record.link}</span>}
            </div>
            {renderNote?.(record.ref, null, null)}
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
                  {record.changes.map((change) => {
                    const itemNote = renderNote
                      ? (key: string) => renderNote(record.ref, change.field, key)
                      : undefined;
                    // A new record has no published side, so the proposed value shows every item note.
                    const before = isNew
                      ? null
                      : renderValue?.(
                          change.field,
                          change.before,
                          'before',
                          change.after,
                          itemNote,
                        );
                    const after = renderValue?.(
                      change.field,
                      change.after,
                      'after',
                      change.before,
                      itemNote,
                    );
                    const rendered = after !== null && after !== undefined;
                    return (
                      <tr key={change.field} className={`comparison-row comparison-${change.kind}`}>
                        <th scope="row">{fieldLabel(change.field)}</th>
                        <td>
                          <StatusLabel change={change.kind} />
                        </td>
                        {!isNew && (
                          <td className="comparison-before">
                            {before ?? <Value text={formatValue(change.field, change.before)} />}
                          </td>
                        )}
                        <td className="comparison-after">
                          {rendered ? (
                            after
                          ) : change.items && change.items.length > 0 && !isNew ? (
                            <ItemChanges
                              field={change.field}
                              items={change.items}
                              formatItem={formatItem}
                              formatValue={formatValue}
                              renderNote={itemNote}
                            />
                          ) : (
                            <Value text={formatValue(change.field, change.after)} />
                          )}
                          {renderNote?.(record.ref, change.field, null)}
                          {/* A new record lists its items as one value; notes on one item follow it. */}
                          {renderNote &&
                            isNew &&
                            !rendered &&
                            change.items?.map((item) => (
                              <Fragment key={item.key}>
                                {renderNote(record.ref, change.field, item.key)}
                              </Fragment>
                            ))}
                        </td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            )}
            {record.details}
            {renderExtra?.(record)}
          </section>
        );
      })}
    </div>
  );
}

/** The added, removed, changed, and moved items of a collection, one per line. */
function ItemChanges({
  field,
  items,
  formatItem,
  formatValue,
  renderNote,
}: {
  field: string;
  items: readonly ComparisonItemChange[];
  formatItem?: (field: string, key: string, value: unknown) => string;
  formatValue: (field: string, value: unknown) => string;
  renderNote?: (key: string) => ReactNode;
}) {
  return (
    <ul className="comparison-items">
      {items.map((item) => {
        const value = item.after ?? item.before;
        const name = formatItem ? formatItem(field, item.key, value) : formatValue(field, value);
        return (
          <li key={`${item.kind}-${item.key}`} className={`comparison-${item.kind}`}>
            <StatusLabel change={item.kind} />{' '}
            <span className="comparison-value">
              {item.kind === 'changed'
                ? `${formatValue(field, item.before)} → ${formatValue(field, item.after)}`
                : name}
            </span>
            {renderNote?.(item.key)}
          </li>
        );
      })}
    </ul>
  );
}

function Value({ text }: { text: string }) {
  return text ? (
    <span className="comparison-value">{text}</span>
  ) : (
    <span className="text-muted">—</span>
  );
}
