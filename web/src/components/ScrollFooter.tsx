import { useEffect, useRef, useState } from 'react';
import { ArrowUp } from 'lucide-react';
import { Button } from './Button';
import { IconButton } from './IconButton';
import { formatCount } from '../lib/format';
import './Pagination.css';

interface Continuation {
  hasNextPage: boolean;
  isFetchingNextPage: boolean;
  isFetchNextPageError: boolean;
  fetchNextPage: (options: { cancelRefetch: boolean }) => Promise<unknown>;
}

export function ScrollFooter({
  list,
  count,
  singular = 'result',
  plural = singular + 's',
  label = 'Load more',
}: {
  list: Continuation;
  count: number;
  singular?: string;
  plural?: string;
  label?: string;
}) {
  const {
    hasNextPage: hasMore,
    isFetchingNextPage: loading,
    isFetchNextPageError: failed,
    fetchNextPage: loadMore,
  } = list;
  const footer = useRef<HTMLDivElement>(null);
  const [showTop, setShowTop] = useState(false);

  useEffect(() => {
    // Only advance on downward movement. A tall viewport or an appended batch
    // must never start a chain of requests while the reader is idle.
    let previous = window.scrollY;
    function onScroll() {
      const down = window.scrollY > previous;
      previous = window.scrollY;
      setShowTop(window.scrollY > window.innerHeight / 2);
      if (!down || !hasMore || loading || failed || !footer.current) return;
      // About five typical rows before the end.
      const bounds = footer.current.getBoundingClientRect();
      if (bounds.bottom >= 0 && bounds.top <= window.innerHeight + 360) {
        void loadMore({ cancelRefetch: false });
      }
    }
    window.addEventListener('scroll', onScroll, { passive: true });
    return () => window.removeEventListener('scroll', onScroll);
  }, [hasMore, loading, failed, loadMore]);

  if (!count && !hasMore) return null;
  return (
    <div className="pagination scroll-footer" ref={footer}>
      <span role="status">
        {failed
          ? `Could not load more ${plural}.`
          : hasMore
            ? `${formatCount(count, singular, plural)} loaded`
            : count === 1
              ? `1 ${singular} loaded`
              : `All ${formatCount(count, singular, plural)} loaded`}
      </span>
      {hasMore && (
        <Button
          size="small"
          loading={loading}
          onClick={() => void loadMore({ cancelRefetch: false })}
        >
          {failed ? 'Try again' : loading ? 'Loading…' : label}
        </Button>
      )}
      {showTop && (
        <IconButton
          className="list-back-top"
          label="Back to top"
          tooltip="top"
          icon={<ArrowUp />}
          onClick={() => window.scrollTo(0, 0)}
        />
      )}
    </div>
  );
}
