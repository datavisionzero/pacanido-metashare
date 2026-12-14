import {
  useEffect,
  useEffectEvent,
  useId,
  useState,
  type ReactNode,
  type SubmitEvent,
} from 'react';
import { Link, Navigate, NavLink, useLocation, useParams, useSearchParams } from 'react-router';
import { ChevronDown, LayoutGrid, Plus, Search, Table2, X } from 'lucide-react';
import type { UseQueryResult } from '@tanstack/react-query';
import {
  useNamedList,
  useVideoList,
  type CatalogCollection,
  type CatalogPage,
  type CatalogQuery,
  type CatalogSort,
} from '../../api';
import { hasRole } from '../../app/roles';
import { useDocumentTitle, useShare, useSignedInMember } from '../../app/useSession';
import {
  Button,
  ButtonLink,
  EmptyState,
  IconButton,
  LoadingState,
  Menu,
  Pagination,
  ServiceFailureState,
} from '../../components';
import { looksLikeOshash } from '../../lib/oshash';
import { readPageSize, writePageSize } from '../../lib/preferences';
import {
  MORE_COLLECTIONS,
  PRIMARY_COLLECTIONS,
  collectionInfo,
  type CollectionInfo,
} from '../../lib/records';
import { NamedTable, VideoGrid, VideoTable } from './CatalogViews';
import './BrowsePage.css';

const SORTS: readonly { value: CatalogSort; label: string }[] = [
  { value: 'title', label: 'Title A–Z' },
  { value: 'released', label: 'Newest release' },
];

/** Browse → one collection of the published catalog, with server-side search, sorting, and paging. */
export function BrowsePage() {
  const { collection: collectionId } = useParams();
  const collection = collectionInfo(collectionId);
  if (!collection) return <Navigate to="/browse/videos" replace />;
  return <BrowseCollection key={collection.id} collection={collection} />;
}

function readPage(value: string | null): number {
  const page = Number(value);
  return Number.isInteger(page) && page >= 1 ? page : 1;
}

function readSort(value: string | null): CatalogSort {
  return value === 'released' ? 'released' : 'title';
}

function BrowseCollection({ collection }: { collection: CollectionInfo }) {
  useDocumentTitle(collection.label);
  const member = useSignedInMember();
  const share = useShare();
  const location = useLocation();
  const [params, setParams] = useSearchParams();
  const q = params.get('q')?.trim() ?? '';
  const page = readPage(params.get('page'));
  const sort = readSort(params.get('sort'));
  const [pageSize, setPageSize] = useState(() => readPageSize(member.id));
  const [view, setView] = useState<'grid' | 'table'>(share.artworkEnabled ? 'grid' : 'table');
  const [count, setCount] = useState<number | null>(null);
  const isVideos = collection.id === 'videos';

  const update = (changes: Record<string, string | null>) => {
    setParams(
      (current) => {
        const next = new URLSearchParams(current);
        for (const [key, value] of Object.entries(changes)) {
          if (value === null || value === '') next.delete(key);
          else next.set(key, value);
        }
        return next;
      },
      { replace: 'q' in changes },
    );
  };

  const results: ResultsProps = {
    collection,
    query: { q, page, pageSize, ...(isVideos ? { sort } : {}) },
    from: `${location.pathname}${location.search}`,
    view,
    canAdd: hasRole(member.role, 'contributor'),
    onCount: setCount,
    onClearSearch: () => update({ q: null, page: null }),
    onPageChange: (next) => update({ page: next > 1 ? String(next) : null }),
    onPageSizeChange: (size) => {
      setPageSize(size);
      writePageSize(member.id, size);
      update({ page: null });
    },
  };

  const countLabel =
    count === null
      ? ''
      : `${count.toLocaleString('en')} ${count === 1 ? collection.singular : collection.label.toLowerCase()}`;

  return (
    <div className="page">
      <div className="page-heading">
        <h1>Browse</h1>
        {isVideos && (
          <div className="browse-controls">
            <label className="browse-sort">
              <span className="visually-hidden">Sort videos</span>
              <select
                value={sort}
                onChange={(event) =>
                  update({
                    sort: event.target.value === 'title' ? null : event.target.value,
                    page: null,
                  })
                }
              >
                {SORTS.map((option) => (
                  <option key={option.value} value={option.value}>
                    {option.label}
                  </option>
                ))}
              </select>
              <ChevronDown aria-hidden="true" />
            </label>
            {share.artworkEnabled && (
              <div className="view-switch" role="group" aria-label="View">
                <IconButton
                  label="Grid view"
                  icon={<LayoutGrid />}
                  aria-pressed={view === 'grid'}
                  onClick={() => setView('grid')}
                />
                <IconButton
                  label="Table view"
                  icon={<Table2 />}
                  aria-pressed={view === 'table'}
                  onClick={() => setView('table')}
                />
              </div>
            )}
          </div>
        )}
      </div>

      <CollectionTabs current={collection} count={countLabel} />

      <ListSearch
        label={`Search ${collection.label.toLowerCase()}`}
        query={q}
        onSearch={(text) => update({ q: text || null, page: null })}
      />

      {isVideos ? <VideoResults {...results} /> : <NamedResults {...results} />}
    </div>
  );
}

interface ResultsProps {
  collection: CollectionInfo;
  query: CatalogQuery;
  from: string;
  view: 'grid' | 'table';
  canAdd: boolean;
  onCount: (count: number | null) => void;
  onClearSearch: () => void;
  onPageChange: (page: number) => void;
  onPageSizeChange: (pageSize: number) => void;
}

function VideoResults(props: ResultsProps) {
  const videos = useVideoList(props.query);
  return (
    <ResultsState {...props} result={videos}>
      {(page) =>
        props.view === 'grid' ? (
          <VideoGrid videos={page.items} from={props.from} />
        ) : (
          <VideoTable videos={page.items} from={props.from} />
        )
      }
    </ResultsState>
  );
}

function NamedResults(props: ResultsProps) {
  const list = useNamedList(
    props.collection.id as Exclude<CatalogCollection, 'videos'>,
    props.query,
  );
  return (
    <ResultsState {...props} result={list}>
      {(page) => <NamedTable collection={props.collection} items={page.items} from={props.from} />}
    </ResultsState>
  );
}

interface ResultsStateProps<T> extends ResultsProps {
  result: UseQueryResult<CatalogPage<T>>;
  children: (page: CatalogPage<T>) => ReactNode;
}

/** Loading, failure, empty catalog, search without results, and the results with paging. */
function ResultsState<T>({
  collection,
  query,
  canAdd,
  result,
  children,
  onCount,
  onClearSearch,
  onPageChange,
  onPageSizeChange,
}: ResultsStateProps<T>) {
  const total = result.data?.total;
  useEffect(() => {
    onCount(total ?? null);
  }, [total, onCount]);

  if (result.isPending) {
    return <LoadingState label={`Loading ${collection.label.toLowerCase()}`} rows={6} />;
  }
  if (result.isError) {
    return (
      <ServiceFailureState
        compact
        error={result.error}
        onRetry={() => void result.refetch()}
        retrying={result.isFetching}
      />
    );
  }
  const page = result.data;
  if (page.total === 0) {
    return query.q ? (
      <EmptyState
        icon={<Search />}
        title={`No ${collection.label.toLowerCase()} match “${query.q}”`}
        actions={
          <Button variant="secondary" icon={<X />} onClick={onClearSearch}>
            Clear search
          </Button>
        }
      >
        <p>Check the spelling or try fewer words.</p>
      </EmptyState>
    ) : (
      <EmptyCollection collection={collection} canAdd={canAdd} />
    );
  }
  if (page.items.length === 0) {
    return (
      <EmptyState
        icon={<Search />}
        title="This page has no results"
        actions={
          <Button variant="secondary" onClick={() => onPageChange(1)}>
            Go to the first page
          </Button>
        }
      />
    );
  }
  return (
    <>
      <div
        className={result.isPlaceholderData ? 'browse-results browse-loading' : 'browse-results'}
        aria-busy={result.isPlaceholderData || undefined}
      >
        {children(page)}
      </div>
      <Pagination
        label={collection.label}
        total={page.total}
        page={query.page}
        pageSize={query.pageSize}
        onPageChange={onPageChange}
        onPageSizeChange={onPageSizeChange}
      />
    </>
  );
}

function CollectionTabs({ current, count }: { current: CollectionInfo; count: string }) {
  const inMore = MORE_COLLECTIONS.some((collection) => collection.id === current.id);
  return (
    <div className="browse-tabs">
      <nav aria-label="Record types">
        <ul className="browse-tab-list">
          {PRIMARY_COLLECTIONS.map((collection) => (
            <li key={collection.id}>
              <NavLink
                to={`/browse/${collection.id}`}
                className={({ isActive }) =>
                  isActive ? 'browse-tab browse-tab-current' : 'browse-tab'
                }
              >
                {collection.label}
              </NavLink>
            </li>
          ))}
          <li>
            <Menu
              label={inMore ? `More record types, showing ${current.label}` : 'More record types'}
              align="start"
              triggerClassName={inMore ? 'browse-tab browse-tab-current' : 'browse-tab'}
              trigger={
                <>
                  {inMore ? current.label : 'More'}
                  <ChevronDown aria-hidden="true" />
                </>
              }
              items={MORE_COLLECTIONS.map((collection) => ({
                key: collection.id,
                label: collection.label,
                to: `/browse/${collection.id}`,
              }))}
            />
          </li>
        </ul>
      </nav>
      {count && (
        <p className="browse-count" aria-live="polite">
          {count}
        </p>
      )}
    </div>
  );
}

interface ListSearchProps {
  label: string;
  /** The search in the address, which changes when the member clears it or uses the header search. */
  query: string;
  onSearch: (text: string) => void;
}

/**
 * Searches within the current list as the member types. The text goes into the address so results
 * can be shared and restored, except for values that look like an OSHash, which belong in
 * Identify a video and never enter a URL.
 */
function ListSearch({ label, query, onSearch }: ListSearchProps) {
  const id = useId();
  const [value, setValue] = useState(query);
  const [syncedQuery, setSyncedQuery] = useState(query);
  if (syncedQuery !== query) {
    setSyncedQuery(query);
    setValue(query);
  }
  const hashLike = looksLikeOshash(value);
  const search = useEffectEvent((text: string) => onSearch(text));

  useEffect(() => {
    const text = value.trim();
    if (text === syncedQuery || looksLikeOshash(text)) return;
    const timer = window.setTimeout(() => search(text), 350);
    return () => window.clearTimeout(timer);
  }, [value, syncedQuery]);

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const text = value.trim();
    if (!looksLikeOshash(text)) onSearch(text);
  };

  return (
    <form className="list-search" role="search" aria-label={label} onSubmit={submit}>
      <label htmlFor={id} className="visually-hidden">
        {label}
      </label>
      <div className="list-search-field">
        <Search aria-hidden="true" />
        <input
          id={id}
          type="search"
          value={value}
          onChange={(event) => setValue(event.target.value)}
          placeholder={`${label}…`}
          autoComplete="off"
          enterKeyHint="search"
          aria-describedby={hashLike ? `${id}-hash` : undefined}
        />
      </div>
      {hashLike && (
        <p className="list-search-hint" id={`${id}-hash`} role="status">
          That looks like an OSHash. <Link to="/identify">Identify a video</Link> checks it without
          saving it.
        </p>
      )}
    </form>
  );
}

function EmptyCollection({ collection, canAdd }: { collection: CollectionInfo; canAdd: boolean }) {
  const isVideos = collection.id === 'videos';
  return (
    <EmptyState
      icon={<Search />}
      title={`No ${collection.label.toLowerCase()} yet`}
      actions={
        canAdd &&
        isVideos && (
          <ButtonLink to="/add/video" variant="primary" icon={<Plus />}>
            Add the first video
          </ButtonLink>
        )
      }
    >
      <p>
        {isVideos
          ? 'Nothing is published yet. Videos appear here once members add them.'
          : `No ${collection.label.toLowerCase()} are published yet.`}
      </p>
    </EmptyState>
  );
}
