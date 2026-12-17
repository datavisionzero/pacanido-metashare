import { PageTitle } from '../../app/shell/PageTitle';
import { Link, useSearchParams } from 'react-router';
import { Archive } from 'lucide-react';
import {
  useArchiveList,
  type ArchiveCause,
  type ArchiveListItem,
  type RecordType,
} from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import {
  DebouncedSearch,
  Badge,
  Button,
  EmptyState,
  LoadingState,
  Select,
  ServiceFailureState,
  Table,
  FilterBar,
  type Column,
  MemberName,
} from '../../components';
import { formatDateTime } from '../../lib/format';
import { COLLECTIONS, typeLabel } from '../../lib/records';
import { archivePath, causeLabel, retentionText } from './archiveLabels';
import './Archive.css';

const TYPES = new Set<string>(COLLECTIONS.map((collection) => collection.type));
const CAUSES = new Set<string>(['manual', 'last_version_lost']);

/** Review → Archived records: every archived record with its reason, cause, acting member, and retention deadline. */
export function ArchivePage() {
  useDocumentTitle('Archived records');
  const [params, setParams] = useSearchParams();
  const typeParam = params.get('type') ?? '';
  const causeParam = params.get('cause') ?? '';
  const type = TYPES.has(typeParam) ? (typeParam as RecordType) : null;
  const cause = CAUSES.has(causeParam) ? (causeParam as ArchiveCause) : null;
  const q = params.get('q') ?? '';

  const archive = useArchiveList({ type, cause, q: q || null });
  const items = archive.data?.pages.flatMap((page) => page.items) ?? [];

  const update = (changes: Record<string, string>) =>
    setParams(
      (current) => {
        const next = new URLSearchParams(current);
        for (const [key, value] of Object.entries(changes)) {
          if (value) next.set(key, value);
          else next.delete(key);
        }
        return next;
      },
      { replace: true },
    );
  const values = { type: type ?? '', cause: cause ?? '' };
  const columns: Column<ArchiveListItem>[] = [
    {
      key: 'record',
      header: 'Record',
      rowHeader: true,
      render: (item) => (
        <span className="archive-cell">
          <Link to={archivePath(item.recordId)} className="record-link">
            {item.title || 'Untitled'}
          </Link>
          <span className="text-meta">{typeLabel(item.type)}</span>
          <RequestBadges item={item} />
        </span>
      ),
    },
    {
      key: 'reason',
      header: 'Reason',
      render: (item) => (
        <span className="archive-cell">
          <span className="archive-reason">{item.reason}</span>
          <span className="text-meta">{causeLabel(item.cause)}</span>
        </span>
      ),
    },
    {
      key: 'archived',
      header: 'Archived',
      hideOnPhone: true,
      render: (item) => (
        <span className="archive-cell">
          <MemberName member={item.archivedBy} fallback="Metashare" />
          <span className="text-meta">{formatDateTime(item.archivedAt)}</span>
        </span>
      ),
    },
    {
      key: 'retention',
      header: 'Retention',
      render: (item) => <span className="text-meta">{retentionText(item)}</span>,
    },
  ];

  return (
    <div className="page">
      <PageTitle help="Archived records left the published catalog. They keep their IDs and relationships and can be reactivated while retained.">
        Archived records
      </PageTitle>
      <FilterBar<{ type: string; cause: string }>
        value={values}
        empty={{ type: '', cause: '' }}
        onApply={update}
        primary={
          <DebouncedSearch
            label="Search archived records"
            query={q}
            onChange={(text) => update({ q: text })}
          />
        }
        chips={[
          ...(type
            ? [{ key: 'type', label: typeLabel(type), without: { ...values, type: '' } }]
            : []),
          ...(cause
            ? [{ key: 'cause', label: causeLabel(cause), without: { ...values, cause: '' } }]
            : []),
        ]}
      >
        {(draft, change) => (
          <>
            <Select
              label="Type"
              value={draft.type}
              onChange={(event) => change({ ...draft, type: event.target.value })}
              options={[
                { value: '', label: 'All types' },
                ...COLLECTIONS.map((collection) => ({
                  value: collection.type,
                  label: typeLabel(collection.type),
                })),
              ]}
            />
            <Select
              label="Cause"
              value={draft.cause}
              onChange={(event) => change({ ...draft, cause: event.target.value })}
              options={[
                { value: '', label: 'Any cause' },
                { value: 'manual', label: causeLabel('manual') },
                { value: 'last_version_lost', label: causeLabel('last_version_lost') },
              ]}
            />
          </>
        )}
      </FilterBar>
      {archive.isPending ? (
        <LoadingState label="Loading the archive" rows={4} />
      ) : archive.isError ? (
        <ServiceFailureState
          compact
          error={archive.error}
          onRetry={() => void archive.refetch()}
          retrying={archive.isFetching}
        />
      ) : items.length === 0 ? (
        <EmptyState icon={<Archive />} title="No archived records">
          <p>
            {type || cause || q
              ? 'Nothing in the archive matches these filters.'
              : 'Records appear here when a reviewer archives them or a video loses its last valid version.'}
          </p>
        </EmptyState>
      ) : (
        <>
          <Table
            caption="Archived records"
            columns={columns}
            rows={items}
            rowKey={(item) => item.recordId}
          />
          {archive.hasNextPage && (
            <div className="row">
              <Button
                variant="secondary"
                loading={archive.isFetchingNextPage}
                onClick={() => void archive.fetchNextPage()}
              >
                Show more
              </Button>
            </div>
          )}
        </>
      )}
    </div>
  );
}

function RequestBadges({ item }: { item: ArchiveListItem }) {
  if (!item.reactivationOpen && item.openReassignmentRequests === 0 && !item.requiresOshash) {
    return null;
  }
  return (
    <span className="archive-badges">
      {item.reactivationOpen && <Badge tone="warning">Reactivation requested</Badge>}
      {item.openReassignmentRequests > 0 && (
        <Badge tone="warning">
          {item.openReassignmentRequests === 1
            ? 'Reassignment requested'
            : `${item.openReassignmentRequests} reassignments requested`}
        </Badge>
      )}
      {item.requiresOshash && <Badge>Needs a new OSHash</Badge>}
    </span>
  );
}
