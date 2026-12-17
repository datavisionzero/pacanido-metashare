import { useCallback, useEffect, useRef, useState } from 'react';
import { ArrowUp } from 'lucide-react';
import { Button } from './Button';
import { IconButton } from './IconButton';
import { formatCount } from '../lib/format';
import './Pagination.css';

const AUTO_LOAD_INTERVAL_MS = 300;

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
  const nextAutoLoad = useRef(0);
  const pending = useRef<number | undefined>(undefined);
  const cancelPending = useCallback(() => {
    window.clearTimeout(pending.current);
    pending.current = undefined;
  }, []);
  const [showTop, setShowTop] = useState(false);

  useEffect(() => {
    // Only advance on downward movement. A tall viewport or an appended batch
    // must never start a chain of requests while the reader is idle.
    let previous = window.scrollY;
    function nearEnd() {
      const bounds = footer.current?.getBoundingClientRect();
      return bounds && bounds.bottom >= 0 && bounds.top <= window.innerHeight + 360;
    }

    function advance() {
      pending.current = undefined;
      if (!nearEnd()) return;
      const now = performance.now();
      const wait = nextAutoLoad.current - now;
      if (wait > 0) {
        // Keep one trailing request even if the wheel reaches the bottom before the interval ends.
        pending.current = window.setTimeout(advance, Math.ceil(wait));
        return;
      }
      nextAutoLoad.current = now + AUTO_LOAD_INTERVAL_MS;
      void loadMore({ cancelRefetch: false });
    }

    function onScroll() {
      const delta = window.scrollY - previous;
      previous = window.scrollY;
      setShowTop(window.scrollY > window.innerHeight / 2);
      if (delta < 0) cancelPending();
      if (delta > 0 && hasMore && !loading && !failed && pending.current === undefined) {
        advance();
      }
    }
    window.addEventListener('scroll', onScroll, { passive: true });
    return () => {
      window.removeEventListener('scroll', onScroll);
      cancelPending();
    };
  }, [hasMore, loading, failed, loadMore, cancelPending]);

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
          onClick={() => {
            cancelPending();
            void loadMore({ cancelRefetch: false });
          }}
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
