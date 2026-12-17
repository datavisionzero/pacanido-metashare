import type { ReactNode } from 'react';
import { formatCount } from '../lib/format';
import './Pagination.css';

/** The total for the current search and filters, independent of the visible page. */
export function ListCount({
  total,
  singular,
  plural,
}: {
  total: number | undefined;
  singular: string;
  plural?: string;
}) {
  if (total === undefined) return null;
  return (
    <span className="list-count" aria-live="polite">
      {formatCount(total, singular, plural)}
    </span>
  );
}

/** Complete fixed lists such as community documents have no continuation. */
export function ListResults({ children, count }: { children: ReactNode; count: number }) {
  return (
    <div className="list-results">
      {children}
      {count > 0 && (
        <p className="pagination" aria-live="polite">
          {formatCount(count, 'result')}
        </p>
      )}
    </div>
  );
}
