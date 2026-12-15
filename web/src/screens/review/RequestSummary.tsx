import { Link } from 'react-router';
import type { ComparedRecord, ProposalItem } from '../../api';
import { Badge, Notice } from '../../components';
import {
  actionTone,
  isRequestAction,
  requestConsequence,
  requestKindLabel,
} from '../../lib/actions';
import { typeLabel } from '../../lib/records';

interface RequestSummaryProps {
  records: readonly ComparedRecord[];
  items: readonly ProposalItem[];
  /** A link to the record each request concerns, when it is published or archived. */
  archived?: (record: ComparedRecord) => string | null;
}

/**
 * The archival, reactivation, and reassignment requests of a submission: their kind, the author's explanation, the
 * consequence of approval, and the reminder that they always need a manual decision.
 */
export function RequestSummary({ records, items, archived }: RequestSummaryProps) {
  const requests = records.filter((record) => isRequestAction(record.action));
  if (requests.length === 0) return null;
  return (
    <section className="stack" aria-labelledby="review-requests">
      <h2 id="review-requests">Requests</h2>
      <Notice tone="info" title="Always a manual decision">
        {requests.length === 1 ? 'This request' : 'These requests'} never publish automatically. A
        Moderator or Administrator decides the whole submission at once.
      </Notice>
      <ul className="request-list">
        {requests.map((record) => {
          const item = items.find((entry) => entry.ref === record.ref);
          const to = archived?.(record) ?? null;
          const title = record.title || record.ref;
          return (
            <li
              key={record.ref}
              className="request-item"
              aria-label={requestKindLabel(record.action) ?? ''}
            >
              <span className="request-item-title">
                <Badge tone={actionTone(record.action)}>{requestKindLabel(record.action)}</Badge>
                <span className="text-meta">{typeLabel(record.type)}</span>
                {to ? <Link to={to}>{title}</Link> : <strong>{title}</strong>}
              </span>
              {item?.explanation && (
                <p className="request-explanation">
                  <span className="text-meta">Explanation: </span>
                  {item.explanation}
                </p>
              )}
              <p className="text-secondary">{requestConsequence(record, item)}</p>
            </li>
          );
        })}
      </ul>
    </section>
  );
}
