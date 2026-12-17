import { PageTitle } from '../../app/shell/PageTitle';
import { BrowseAdd } from './BrowseAdd';
import {
  useEffect,
  useEffectEvent,
  useId,
  useRef,
  useState,
  type MouseEvent,
  type ReactNode,
  type SubmitEvent,
} from 'react';
import {
  Link,
  Navigate,
  NavigationType,
  NavLink,
  useLocation,
  useNavigationType,
  useParams,
  useSearchParams,
} from 'react-router';
import {
  ChevronDown,
  LayoutGrid,
  ListFilter,
  Plus,
  Search,
  SlidersHorizontal,
  Table2,
  X,
} from 'lucide-react';
import type { UseQueryResult } from '@tanstack/react-query';
import {
  isApiError,
  useListPreferences,
  useSuggestions,
  useNamedList,
  useSaveListPreferences,
  useVideoList,
  type CatalogCollection,
  type CatalogPage,
  type CatalogQuery,
  type CatalogSort,
  type ListView,
  type ViewCollection,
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
import { looksLikeOshash, normalizeOshash } from '../../lib/oshash';
import { handOffHash } from '../identify/identifyHandoff';
import { DEFAULT_PAGE_SIZE } from '../../lib/paging';
import {
  MORE_COLLECTIONS,
  PRIMARY_COLLECTIONS,
  collectionInfo,
  type CollectionInfo,
} from '../../lib/records';
import { ActiveFilters } from './ActiveFilters';
import { NamedGrid, NamedTable, VideoGrid, VideoTable, type RestoreState } from './CatalogViews';
import { FilterPanel } from './FilterPanel';
import { viewsOf, browsePath, hasFilters, isFilterKey, readFilters, type Filters } from './filters';
import {
  firstVisibleResult,
  rememberResultPosition,
  scrollResultIntoView,
  useRestoreResultPosition,
} from './resultPosition';
import { SavedSearchControls } from './SavedSearchControls';
import './BrowsePage.css';
import './FilterPanel.css';

interface SortOption {
  value: CatalogSort;
  label: string;
  /** Offered only while searching. */
  searchOnly?: boolean;
  videosOnly?: boolean;
}

const SORTS: readonly SortOption[] = [
  { value: 'relevance', label: 'Best match', searchOnly: true },
  { value: 'name', label: 'Name A–Z' },
  { value: 'recent', label: 'Recently added' },
  { value: 'releaseDate', label: 'Release date', videosOnly: true },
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

/**
 * The sort in the address, or the server's default: best match while searching, otherwise name.
 * Unknown values fall back to the default instead of failing.
 */
function readSort(value: string | null, searching: boolean, isVideos: boolean): CatalogSort {
  const option = SORTS.find((candidate) => candidate.value === value);
  if (option && (!option.searchOnly || searching) && (!option.videosOnly || isVideos)) {
    return option.value;
  }
  return searching ? 'relevance' : 'name';
}

const VIEW_COLLECTIONS: readonly string[] = ['videos', 'people', 'studios'];

function BrowseCollection({ collection }: { collection: CollectionInfo }) {
  useDocumentTitle(collection.label);
  const member = useSignedInMember();
  const share = useShare();
  const location = useLocation();
  const navigationType = useNavigationType();
  const [params, setParams] = useSearchParams();
  const preferences = useListPreferences();
  const savePreferences = useSaveListPreferences();
  const raw = params.get('q')?.trim() ?? '';
  const q = looksLikeOshash(raw) ? '' : raw;
  const [value, setValue] = useState(q);
  const [synced, setSynced] = useState(q);
  if (synced !== q) {
    setSynced(q);
    setValue(q);
  }

  const page = readPage(params.get('page'));
  const savedId = params.get('saved');
  const filters = readFilters(params);
  const isVideos = collection.id === 'videos';
  const sort = readSort(params.get('sort'), q !== '', isVideos);
  const defaultSort: CatalogSort = q ? 'relevance' : 'name';
  const sortOptions = SORTS.filter(
    (option) => (!option.searchOnly || q) && (!option.videosOnly || isVideos),
  );
  const pageSize = preferences.data?.pageSize ?? DEFAULT_PAGE_SIZE;
  const hasViewChoice = VIEW_COLLECTIONS.includes(collection.id) && share.artworkEnabled;
  const view: ListView = hasViewChoice
    ? (preferences.data?.views[collection.id as ViewCollection] ?? 'grid')
    : 'table';
  const [count, setCount] = useState<number | null>(null);
  const [showFilters, setShowFilters] = useState(() => hasFilters(filters));
  const keepInSight = useRef<string | null>(null);
  const from = `${location.pathname}${location.search}`;
  const returning =
    (location.state as Partial<RestoreState> | null)?.restore === true ||
    navigationType === NavigationType.Pop;

  // Two changes can follow each other before the router has rendered the first one: choosing a filter and then a sort,
  // for example. The router hands a later update the parameters of its last render, which would drop the first change.
  // Each update therefore starts from the newest parameters this page has written or received.
  const newestParams = useRef(params);
  useEffect(() => {
    newestParams.current = params;
  }, [params]);

  const update = (changes: Record<string, string | null>) => {
    const next = new URLSearchParams(newestParams.current);
    for (const [key, value] of Object.entries(changes)) {
      if (value === null || value === '') next.delete(key);
      else next.set(key, value);
    }
    newestParams.current = next;
    setParams(next, { replace: 'q' in changes });
  };

  const setFilters = (next: Filters) => {
    const result = new URLSearchParams();
    for (const [key, value] of newestParams.current) {
      if (!isFilterKey(key) && key !== 'page') result.set(key, value);
    }
    for (const [key, value] of Object.entries(next)) result.set(key, value);
    newestParams.current = result;
    setParams(result);
  };

  const changeView = (next: ListView) => {
    if (next === view) return;
    keepInSight.current = firstVisibleResult();
    savePreferences.mutate({ views: { [collection.id as ViewCollection]: next } });
  };
  useEffect(() => {
    if (keepInSight.current) scrollResultIntoView(keepInSight.current);
    keepInSight.current = null;
  }, [view]);

  // The list parameters a saved search keeps: text, sort, and filters.
  const listParameters: Record<string, string> = {
    ...filters,
    ...(q ? { q } : {}),
    ...(sort !== defaultSort ? { sort } : {}),
  };

  const canAdd = hasRole(member.role, 'contributor');
  const results: ResultsProps = {
    collection,
    query: {
      q,
      page,
      pageSize,
      ...(sort !== defaultSort ? { sort } : {}),
      ...(hasFilters(filters) ? { filters } : {}),
    },
    from,
    view,
    returning,
    canAdd,
    filtered: hasFilters(filters),
    onCount: setCount,
    onClearSearch: () => update({ q: null, page: null }),
    onClearFilters: () => setFilters({}),
    onResetSearch: () => {
      newestParams.current = new URLSearchParams();
      setParams(newestParams.current);
    },
    onReset: () => {
      savePreferences.mutate({ pageSize: DEFAULT_PAGE_SIZE });
      update({ sort: null, page: null });
    },
    onPageChange: (next) => update({ page: next > 1 ? String(next) : null }),
    onPageSizeChange: (size) => {
      savePreferences.mutate({ pageSize: size });
      update({ page: null });
    },
  };

  const countLabel =
    count === null
      ? ''
      : `${count.toLocaleString('en')} ${count === 1 ? collection.singular : collection.label.toLowerCase()}`;
  // A tab or Add can be clicked before the search debounce updates the URL.
  const currentTerm = looksLikeOshash(value) ? '' : value.trim();
  const builtInViews = viewsOf(collection.id, share.artworkEnabled);
  const filterCount = Object.keys(filters).filter((key) => !key.endsWith('Mode')).length;

  return (
    <div className="page">
      <PageTitle
        help="Switch tabs to see the same search across record types. Press / to focus this search, or Ctrl+K (⌘K on Mac) to search the catalog from any page."
        action={canAdd && <BrowseAdd collection={collection} query={currentTerm} />}
      >
        Browse
      </PageTitle>
      <CollectionTabs current={collection} count={countLabel} q={q} currentTerm={currentTerm}>
        <div className="browse-controls">
          <Menu
            label="Built-in views"
            align="end"
            triggerClassName="button button-quiet button-medium"
            trigger={
              <>
                <ListFilter aria-hidden="true" />
                Views
                <ChevronDown aria-hidden="true" />
              </>
            }
            items={builtInViews.map((candidate) => ({
              key: candidate.key,
              label: candidate.label,
              to: browsePath(candidate.collection, candidate.params),
            }))}
          />
          <SavedSearchControls
            collection={collection.id}
            parameters={listParameters}
            savedId={savedId}
          />
        </div>
      </CollectionTabs>
      <div className="browse-toolbar">
        <ListSearch
          label={`Search ${collection.label.toLowerCase()}`}
          query={q}
          value={value}
          setValue={setValue}
          onSearch={(text) => update({ q: text || null, page: null })}
        />
        <div className="browse-controls">
          <Button
            variant="secondary"
            icon={<SlidersHorizontal />}
            aria-expanded={showFilters}
            aria-controls="browse-filters"
            onClick={() => setShowFilters((open) => !open)}
          >
            Filters{filterCount > 0 ? ` (${filterCount})` : ''}
          </Button>
          <label className="browse-sort">
            <span className="visually-hidden">Sort {collection.label.toLowerCase()}</span>
            <select
              value={sort}
              onChange={(event) =>
                update({
                  sort: event.target.value === defaultSort ? null : event.target.value,
                  page: null,
                })
              }
            >
              {sortOptions.map((option) => (
                <option key={option.value} value={option.value}>
                  {option.label}
                </option>
              ))}
            </select>
            <ChevronDown aria-hidden="true" />
          </label>
          {hasViewChoice && (
            <div className="view-switch" role="group" aria-label="View">
              <IconButton
                label="Grid view"
                icon={<LayoutGrid />}
                aria-pressed={view === 'grid'}
                onClick={() => changeView('grid')}
              />
              <IconButton
                label="Table view"
                icon={<Table2 />}
                aria-pressed={view === 'table'}
                onClick={() => changeView('table')}
              />
            </div>
          )}
        </div>
      </div>

      {showFilters && (
        <div id="browse-filters">
          <FilterPanel collection={collection.id} filters={filters} onChange={setFilters} />
        </div>
      )}
      <ActiveFilters collection={collection.id} filters={filters} onChange={setFilters} />

      {preferences.isPending ? (
        <LoadingState label={`Loading ${collection.label.toLowerCase()}`} rows={6} />
      ) : isVideos ? (
        <VideoResults {...results} />
      ) : (
        <NamedResults {...results} />
      )}
    </div>
  );
}

// The server rejects unknown sort orders, page sizes, page numbers, and filters, for example from an old link.
const LIST_OPTION_ERRORS = new Set(['invalid_sort', 'invalid_page_size', 'invalid_page']);
const FILTER_ERRORS = new Set(['invalid_filter', 'artwork_disabled']);

interface ResultsProps {
  collection: CollectionInfo;
  query: CatalogQuery;
  from: string;
  view: ListView;
  /** Whether the member came back to this list, so the previous position is restored. */
  returning: boolean;
  canAdd: boolean;
  filtered: boolean;
  onCount: (count: number | null) => void;
  onClearSearch: () => void;
  /** Removes the filters and keeps the search text. */
  onClearFilters: () => void;
  /** Clears the search text and every filter. */
  onResetSearch: () => void;
  /** Returns to the default sort, page, and page size after the server rejected the options. */
  onReset: () => void;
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
      {(page) =>
        props.view === 'grid' ? (
          <NamedGrid collection={props.collection} items={page.items} from={props.from} />
        ) : (
          <NamedTable collection={props.collection} items={page.items} from={props.from} />
        )
      }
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
  from,
  returning,
  canAdd,
  filtered,
  result,
  children,
  onCount,
  onClearSearch,
  onClearFilters,
  onResetSearch,
  onReset,
  onPageChange,
  onPageSizeChange,
}: ResultsStateProps<T>) {
  const total = result.data?.total;
  useEffect(() => {
    onCount(total ?? null);
  }, [total, onCount]);
  useRestoreResultPosition(from, returning, result.isSuccess && !result.isPlaceholderData);

  // Remembers the position before a result opens, for Back to results.
  const remember = (event: MouseEvent<HTMLDivElement>) => {
    const link = (event.target as HTMLElement).closest('a[href]');
    const item = link?.closest<HTMLElement>('[data-record-id]');
    if (link && item) rememberResultPosition(from, item.dataset.recordId ?? null);
  };

  if (result.isPending) {
    return <LoadingState label={`Loading ${collection.label.toLowerCase()}`} rows={6} />;
  }
  if (result.isError) {
    if (isApiError(result.error) && FILTER_ERRORS.has(result.error.code)) {
      return (
        <EmptyState
          compact
          icon={<Search />}
          title="These filters cannot be applied"
          actions={
            <Button variant="secondary" onClick={onClearFilters}>
              Clear filters
            </Button>
          }
        >
          <p>{result.error.message}</p>
        </EmptyState>
      );
    }
    if (isApiError(result.error) && LIST_OPTION_ERRORS.has(result.error.code)) {
      return (
        <EmptyState
          compact
          icon={<Search />}
          title="This list cannot be shown with these options"
          actions={
            <Button variant="secondary" onClick={onReset}>
              Reset sorting and paging
            </Button>
          }
        >
          <p>{result.error.message}</p>
        </EmptyState>
      );
    }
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
  if (page.total === 0 && filtered) {
    return (
      <EmptyState
        icon={<Search />}
        title={`No ${collection.label.toLowerCase()} match these filters`}
        actions={
          <>
            <Button variant="secondary" onClick={onClearFilters}>
              {query.q ? 'Clear filters, keep the search' : 'Clear filters'}
            </Button>
            {query.q && (
              <Button variant="quiet" icon={<X />} onClick={onResetSearch}>
                Reset search
              </Button>
            )}
          </>
        }
      >
        <p>Remove a filter above or try other values.</p>
      </EmptyState>
    );
  }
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
        onClickCapture={remember}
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

/**
 * The record types of Browse. While searching, each tab keeps the search text and shows how many records of that
 * type match, so one search covers every type.
 */
function CollectionTabs({
  children,
  current,
  count,
  q,
  currentTerm,
}: {
  children: ReactNode;
  current: CollectionInfo;
  count: string;
  q: string;
  currentTerm: string;
}) {
  const inMore = MORE_COLLECTIONS.some((collection) => collection.id === current.id);
  const suggestions = useSuggestions(q);
  const totals = new Map(
    (q ? (suggestions.data?.groups ?? []) : []).map((group) => [group.collection, group.total]),
  );
  const matches = (id: CatalogCollection) =>
    q && suggestions.data ? (totals.get(id) ?? 0) : undefined;
  const pathOf = (id: CatalogCollection) => browsePath(id, currentTerm ? { q: currentTerm } : {});
  const moreMatches = MORE_COLLECTIONS.reduce(
    (sum, collection) => sum + (matches(collection.id) ?? 0),
    0,
  );
  return (
    <div className="browse-tabs">
      <nav aria-label="Record types">
        <ul className="browse-tab-list">
          {PRIMARY_COLLECTIONS.map((collection) => (
            <li key={collection.id}>
              <NavLink
                to={pathOf(collection.id)}
                className={({ isActive }) =>
                  isActive ? 'browse-tab browse-tab-current' : 'browse-tab'
                }
              >
                {collection.label}
                <TabCount value={matches(collection.id)} />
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
                  <TabCount value={inMore ? matches(current.id) : q ? moreMatches : undefined} />
                  <ChevronDown aria-hidden="true" />
                </>
              }
              items={MORE_COLLECTIONS.map((collection) => {
                const total = matches(collection.id);
                return {
                  key: collection.id,
                  label: total === undefined ? collection.label : `${collection.label} (${total})`,
                  to: pathOf(collection.id),
                };
              })}
            />
          </li>
        </ul>
      </nav>
      {count && (
        <p className="browse-count" aria-live="polite">
          {count}
        </p>
      )}
      {children}
    </div>
  );
}

/** The number of matches of one record type while searching. */
function TabCount({ value }: { value: number | undefined }) {
  if (value === undefined) return null;
  return (
    <span className="browse-tab-count">
      <span className="visually-hidden">, </span>
      {value.toLocaleString('en')}
      <span className="visually-hidden"> {value === 1 ? 'match' : 'matches'}</span>
    </span>
  );
}

interface ListSearchProps {
  label: string;
  value: string;
  setValue: (text: string) => void;
  query: string;
  onSearch: (text: string) => void;
}

/**
 * Searches within the current list as the member types. The text goes into the address so results
 * can be shared and restored, except for values that look like an OSHash, which belong in
 * Identify a video and never enter a URL.
 */
function ListSearch({ label, query, value, setValue, onSearch }: ListSearchProps) {
  const id = useId();
  const hashLike = looksLikeOshash(value);
  const search = useEffectEvent((text: string) => onSearch(text));

  useEffect(() => {
    const text = value.trim();
    if (text === query || looksLikeOshash(text)) return;
    const timer = window.setTimeout(() => search(text), 350);
    return () => window.clearTimeout(timer);
  }, [value, query]);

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
          placeholder="Search catalog…"
          autoComplete="off"
          enterKeyHint="search"
          aria-describedby={hashLike ? `${id}-hash` : undefined}
        />
      </div>
      {hashLike && (
        <p className="list-search-hint" id={`${id}-hash`} role="status">
          That looks like an OSHash.{' '}
          <Link to="/identify" onClick={() => handOffHash(normalizeOshash(value))}>
            Identify a video
          </Link>{' '}
          checks it without saving it.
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
