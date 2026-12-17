import { PageTitle } from '../../app/shell/PageTitle';
import { useState, type SubmitEvent } from 'react';
import { History } from 'lucide-react';
import { useHashHistory, type HashDecisionKind, type HashHistoryFilter } from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import {
  Button,
  EmptyState,
  LoadingState,
  Pagination,
  ListSelect,
  ServiceFailureState,
  ListSearchField,
} from '../../components';
import { DEFAULT_PAGE_SIZE } from '../../lib/paging';
import { HashDecisionTable } from './HashDecisionTable';
import { HASH_DECISION_LABEL } from './hashLabels';
import './Hashes.css';

const KINDS = Object.keys(HASH_DECISION_LABEL) as HashDecisionKind[];

/**
 * Review → Hash history: who dismissed, removed, reassigned, or blocked a match, or lifted a block, when, and why.
 * The server pages the list. A typed filter may be an OSHash, so it is sent in a request body and kept only in this
 * page's memory: it never reaches a URL, a request log, or a cache key.
 */
export function HashHistoryPage() {
  useDocumentTitle('Hash history');
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(DEFAULT_PAGE_SIZE);
  const [kind, setKind] = useState<HashDecisionKind | ''>('');
  const [draft, setDraft] = useState('');
  const [filter, setFilter] = useState<HashHistoryFilter | null>(null);
  const history = useHashHistory({ page, pageSize, kind }, filter);
  const items = history.data?.items ?? [];
  const total = history.data?.total ?? 0;
  const narrowed = filter !== null || kind !== '';

  const applyFilter = (event: SubmitEvent) => {
    event.preventDefault();
    const text = draft.trim();
    setFilter(text ? { text, serial: (filter?.serial ?? 0) + 1 } : null);
    setPage(1);
  };

  return (
    <div className="page">
      <PageTitle help="Every decision on an OSHash match, newest first: who took it, when, and why. Decisions on hash reports, the cleanup after misuse, lifted blocks, and matches that ended with an approved edit all appear here.">
        Hash history
      </PageTitle>
      <div className="filter-bar">
        <form
          className="list-toolbar"
          role="search"
          aria-label="Filter the hash history"
          onSubmit={applyFilter}
        >
          <ListSearchField
            label="Filter"
            placeholder="OSHash, video, member, reason or decision…"
            value={draft}
            onChange={(event) => setDraft(event.target.value)}
            spellCheck={false}
          />
          <ListSelect
            label="Decision"
            value={kind}
            onChange={(next) => {
              setKind(next);
              setPage(1);
            }}
            options={[
              { value: '', label: 'All decisions' },
              ...KINDS.map((value) => ({ value, label: HASH_DECISION_LABEL[value].label })),
            ]}
          />
          <div className="row">
            <Button type="submit" variant="secondary">
              Filter
            </Button>
            {filter && (
              <Button
                variant="quiet"
                onClick={() => {
                  setDraft('');
                  setFilter(null);
                  setPage(1);
                }}
              >
                Clear filter
              </Button>
            )}
          </div>
        </form>
        <p className="list-search-hint">The filter never appears in the page address.</p>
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
      ) : total === 0 && !narrowed ? (
        <EmptyState icon={<History />} title="No decisions yet">
          <p>When a reviewer decides on a reported match or lifts a block, it appears here.</p>
        </EmptyState>
      ) : total === 0 ? (
        <p className="text-secondary">No decision matches the filter.</p>
      ) : (
        <>
          <HashDecisionTable caption="Hash history" items={items} />
          <Pagination
            label="Decisions"
            total={total}
            page={page}
            pageSize={pageSize}
            onPageChange={setPage}
            onPageSizeChange={(size) => {
              setPageSize(size);
              setPage(1);
            }}
          />
        </>
      )}
    </div>
  );
}
