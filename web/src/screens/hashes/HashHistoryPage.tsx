import { useDeferredValue, useState } from 'react';
import { History } from 'lucide-react';
import { useHashHistory } from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import { EmptyState, LoadingState, ServiceFailureState, TextField } from '../../components';
import { formatCount } from '../../lib/format';
import { HashDecisionTable } from './HashDecisionTable';
import { decisionText } from './hashLabels';
import './Hashes.css';

/**
 * Review → Hash history: who dismissed, removed, reassigned, or blocked a match, or lifted a block, when, and why.
 * The filter runs in the browser on the loaded list, so a typed OSHash never reaches a URL or a request.
 */
export function HashHistoryPage() {
  useDocumentTitle('Hash history');
  const history = useHashHistory();
  const [filter, setFilter] = useState('');
  const query = useDeferredValue(filter.trim().toLowerCase());
  const items = history.data?.items ?? [];
  const shown = query ? items.filter((entry) => decisionText(entry).includes(query)) : items;

  return (
    <div className="page">
      <div className="page-heading">
        <h1>Hash history</h1>
        <p>
          Every decision on an OSHash match, newest first: who took it, when, and why. Decisions on
          hash reports, the cleanup after misuse, lifted blocks, and matches that ended with an
          approved edit all appear here.
        </p>
      </div>
      {history.isPending ? (
        <LoadingState label="Loading the hash history" rows={4} />
      ) : history.isError ? (
        <ServiceFailureState
          compact
          error={history.error}
          onRetry={() => void history.refetch()}
          retrying={history.isFetching}
        />
      ) : items.length === 0 ? (
        <EmptyState icon={<History />} title="No decisions yet">
          <p>When a reviewer decides on a reported match or lifts a block, it appears here.</p>
        </EmptyState>
      ) : (
        <>
          <div className="history-filter" role="search" aria-label="Filter the hash history">
            <TextField
              label="Filter"
              hint="OSHash, video, member, or reason. The filter stays in this browser tab."
              type="search"
              value={filter}
              onChange={(event) => setFilter(event.target.value)}
              autoComplete="off"
              spellCheck={false}
            />
          </div>
          {shown.length === 0 ? (
            <p className="text-secondary">No decision matches the filter.</p>
          ) : (
            <>
              {query && (
                <p className="text-meta" aria-live="polite">
                  {formatCount(shown.length, 'decision')} of {items.length.toLocaleString('en')}
                </p>
              )}
              <HashDecisionTable caption="Hash history" items={shown} />
            </>
          )}
        </>
      )}
    </div>
  );
}
