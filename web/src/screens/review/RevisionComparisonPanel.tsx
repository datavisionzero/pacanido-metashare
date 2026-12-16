import { useState } from 'react';
import {
  useSubmissionRevisionComparison,
  type RevisionRecordChange,
  type RevisionRecordStatus,
  type RevisionSummary,
} from '../../api';
import { Badge, LoadingState, Notice, Select, StatusLabel } from '../../components';
import { formatDateTime } from '../../lib/format';
import { fieldLabel, typeLabel } from '../../lib/records';
import { actionLabel } from '../../lib/actions';
import { comparisonNames } from '../contributions/comparisonData';
import { describeItem, describeValue, type NameLookup } from '../contributions/values';

const STATUS: Record<
  RevisionRecordStatus,
  { text: string; tone: 'accent' | 'danger' | 'warning' | 'neutral' }
> = {
  added: { text: 'Added', tone: 'accent' },
  removed: { text: 'Removed', tone: 'danger' },
  changed: { text: 'Changed', tone: 'warning' },
  unchanged: { text: 'Unchanged', tone: 'neutral' },
};

interface RevisionComparisonPanelProps {
  submissionId: string;
  revisions: readonly RevisionSummary[];
  currentRevision: number;
}

/**
 * What the author changed between two revisions, record by record and field by field. By default it compares the
 * current revision with the one before, so a reviewer sees at once how the author answered a request for changes.
 */
export function RevisionComparisonPanel({
  submissionId,
  revisions,
  currentRevision,
}: RevisionComparisonPanelProps) {
  const [to, setTo] = useState(currentRevision);
  const [from, setFrom] = useState(Math.max(1, currentRevision - 1));
  const comparison = useSubmissionRevisionComparison(submissionId, from, to);
  const numbers = revisions.map((revision) => revision.revision).sort((a, b) => a - b);
  const when = (revision: number) => {
    const found = revisions.find((entry) => entry.revision === revision);
    return found ? ` · ${formatDateTime(found.createdAt)}` : '';
  };
  const label = (revision: number) =>
    `Revision ${revision.toString()}${revision === currentRevision ? ' (current)' : ''}${when(revision)}`;

  const data = comparison.data;
  const nameOf: NameLookup = data ? comparisonNames(data.records, data.linkedRecords) : () => null;
  const changed = data?.records.filter((record) => record.status !== 'unchanged') ?? [];
  const unchanged = data?.records.filter((record) => record.status === 'unchanged') ?? [];

  return (
    <section className="stack revision-comparison" aria-labelledby="review-revisions">
      <h2 id="review-revisions">Changes between revisions</h2>
      <div className="row revision-comparison-pickers">
        <Select
          label="Compare"
          value={String(from)}
          options={numbers
            .filter((revision) => revision < to)
            .map((revision) => ({ value: String(revision), label: label(revision) }))}
          onChange={(event) => setFrom(Number(event.target.value))}
        />
        <Select
          label="With"
          value={String(to)}
          options={numbers
            .filter((revision) => revision > 1)
            .map((revision) => ({ value: String(revision), label: label(revision) }))}
          onChange={(event) => {
            const next = Number(event.target.value);
            setTo(next);
            if (from >= next) setFrom(next - 1);
          }}
        />
      </div>
      {comparison.isPending ? (
        <LoadingState label="Comparing the revisions" rows={2} />
      ) : comparison.isError ? (
        <Notice tone="warning">
          The revisions could not be compared.{' '}
          <button type="button" className="link-button" onClick={() => void comparison.refetch()}>
            Try again
          </button>
        </Notice>
      ) : changed.length === 0 ? (
        <p className="text-secondary">
          Revision {to} proposes the same as revision {from}.
        </p>
      ) : (
        <>
          {changed.map((record) => (
            <RevisionRecord key={record.ref} record={record} from={from} to={to} nameOf={nameOf} />
          ))}
          {unchanged.length > 0 && (
            <p className="text-meta">
              Unchanged: {unchanged.map((record) => record.title || 'Untitled').join(', ')}
            </p>
          )}
        </>
      )}
    </section>
  );
}

function RevisionRecord({
  record,
  from,
  to,
  nameOf,
}: {
  record: RevisionRecordChange;
  from: number;
  to: number;
  nameOf: NameLookup;
}) {
  const status = STATUS[record.status];
  return (
    <section
      className="comparison-record"
      aria-label={`${record.title || 'Untitled'}, ${status.text.toLowerCase()}`}
    >
      <div className="comparison-record-heading">
        <Badge tone={status.tone}>{status.text}</Badge>
        <span className="text-meta">
          {actionLabel(record.action)} {typeLabel(record.type).toLowerCase()}
          {record.previousAction && record.previousAction !== record.action
            ? ` (was ${actionLabel(record.previousAction).toLowerCase()})`
            : ''}
        </span>
        <h3 className="comparison-title">{record.title || 'Untitled'}</h3>
      </div>
      {record.status === 'removed' ? (
        <p className="text-secondary">Revision {to} no longer includes this record.</p>
      ) : record.changes.length === 0 ? (
        <p className="text-secondary">Only its action changed.</p>
      ) : (
        <table className="comparison-table">
          <caption className="visually-hidden">
            Changes to {record.title} from revision {from} to revision {to}
          </caption>
          <thead>
            <tr>
              <th scope="col">Field</th>
              <th scope="col">Change</th>
              <th scope="col">Revision {from}</th>
              <th scope="col">Revision {to}</th>
            </tr>
          </thead>
          <tbody>
            {record.changes.map((change) => (
              <tr key={change.field} className={`comparison-row comparison-${change.kind}`}>
                <th scope="row">{fieldLabel(change.field)}</th>
                <td>
                  <StatusLabel change={change.kind} />
                </td>
                <td className="comparison-before">
                  <Text value={describeValue(change.field, change.before, nameOf)} />
                </td>
                <td className="comparison-after">
                  {change.items && change.items.length > 0 ? (
                    <ul className="comparison-items">
                      {change.items.map((item) => (
                        <li key={`${item.kind}-${item.key}`} className={`comparison-${item.kind}`}>
                          <StatusLabel change={item.kind} />{' '}
                          <span className="comparison-value">
                            {describeItem(change.field, item.key, nameOf) ||
                              describeValue(change.field, item.after ?? item.before, nameOf)}
                          </span>
                        </li>
                      ))}
                    </ul>
                  ) : (
                    <Text value={describeValue(change.field, change.after, nameOf)} />
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  );
}

function Text({ value }: { value: string }) {
  return value ? (
    <span className="comparison-value">{value}</span>
  ) : (
    <span className="text-muted">—</span>
  );
}
