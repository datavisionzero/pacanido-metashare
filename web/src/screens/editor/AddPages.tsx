import { useEffect, useId, useState, type SubmitEvent } from 'react';
import { Link, Navigate, useParams } from 'react-router';
import {
  ArrowRight,
  Building2,
  Film,
  FolderTree,
  Globe,
  Plus,
  RotateCcw,
  Search,
  Shapes,
  Tag,
  User,
  type LucideIcon,
} from 'lucide-react';
import {
  useRecordSearch,
  useVideoList,
  type ArchivedRecordView,
  type ProposalItem,
  type RecordType,
} from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import { Button, EmptyState, LoadingState, Notice } from '../../components';
import { formatCalendarDate, formatCount } from '../../lib/format';
import { looksLikeOshash } from '../../lib/oshash';
import { recordPath, typeLabel } from '../../lib/records';
import { primaryField } from '../../lib/recordSchema';
import { clearHandedOffVersion, peekHandedOffVersion } from '../identify/identifyHandoff';
import { ReactivateByIdForm } from '../contributions/Reactivation';
import { reactivationItem } from '../../lib/reactivation';
import { DraftEditor } from './DraftEditor';
import './AddPages.css';

interface TypeChoice {
  type: RecordType;
  icon: LucideIcon;
  description: string;
}

const TYPES: readonly TypeChoice[] = [
  { type: 'video', icon: Film, description: 'A film, episode, or clip. A title is enough.' },
  { type: 'person', icon: User, description: 'Someone credited on videos, or a studio owner.' },
  { type: 'studio', icon: Building2, description: 'A production company or label.' },
  {
    type: 'category',
    icon: FolderTree,
    description: 'A top-level category or a child of one.',
  },
  { type: 'genre', icon: Shapes, description: 'A reusable classification without hierarchy.' },
  { type: 'tag', icon: Tag, description: 'A reusable keyword.' },
  { type: 'source', icon: Globe, description: 'A named origin with an optional website.' },
];

function isRecordType(value: string | undefined): value is RecordType {
  return TYPES.some((choice) => choice.type === value);
}

/** Add: choose the record type first. */
export function AddPage() {
  useDocumentTitle('Add');
  return (
    <div className="page page-narrow">
      <div className="page-heading">
        <h1>Add</h1>
        <p>Choose what to add. You can check whether it already exists first.</p>
      </div>
      <ul className="type-choices">
        {TYPES.map(({ type, icon: Icon, description }) => (
          <li key={type}>
            <Link to={`/add/${type}`} className="type-choice">
              <Icon aria-hidden="true" />
              <span>
                <strong>{typeLabel(type)}</strong>
                <span className="text-secondary">{description}</span>
              </span>
              <ArrowRight aria-hidden="true" className="type-choice-arrow" />
            </Link>
          </li>
        ))}
      </ul>
      <section className="add-other" aria-labelledby="add-other-heading">
        <h2 id="add-other-heading">Bring back a record</h2>
        <ul className="type-choices">
          <li>
            <Link to={ADD_REACTIVATION_PATH} className="type-choice">
              <RotateCcw aria-hidden="true" />
              <span>
                <strong>Reactivate an archived record</strong>
                <span className="text-secondary">
                  Use the record ID that a duplicate check named. A Moderator or Administrator
                  decides.
                </span>
              </span>
              <ArrowRight aria-hidden="true" className="type-choice-arrow" />
            </Link>
          </li>
        </ul>
      </section>
    </div>
  );
}

const ADD_REACTIVATION_PATH = '/add/reactivation';

/**
 * Add → Reactivate an archived record: find it by ID, then start a proposal that reactivates it
 * (decision records 0019 and 0026 #12).
 */
export function AddReactivationPage() {
  const heading = 'Reactivate an archived record';
  useDocumentTitle(heading);
  const [view, setView] = useState<ArchivedRecordView | null>(null);
  if (view) {
    return (
      <div className="page">
        <div className="page-heading">
          <h1>{heading}</h1>
          <p>
            Only you can see the draft until you submit it. A Moderator or Administrator decides
            every reactivation.
          </p>
        </div>
        <DraftEditor draft={null} items={[reactivationItem(view)]} mainRef={view.recordId} />
      </div>
    );
  }
  return (
    <div className="page page-narrow">
      <div className="page-heading">
        <h1>{heading}</h1>
        <p>
          An archived record keeps its metadata until its time in the archive ends. Reactivating it
          brings it back unchanged, with its links and history.
        </p>
      </div>
      <ReactivateByIdForm onInclude={setView} />
    </div>
  );
}

/** Add → a type: search for an existing record first, then create one with the search text. */
export function AddRecordPage() {
  const { type } = useParams();
  if (!isRecordType(type)) return <Navigate to="/add" replace />;
  return <AddRecord key={type} type={type} />;
}

function AddRecord({ type }: { type: RecordType }) {
  const singular = typeLabel(type).toLowerCase();
  const heading = `Add a ${singular}`;
  useDocumentTitle(heading);
  const [creating, setCreating] = useState<string | null>(null);
  // A file version handed over from Identify a video, kept in memory until the draft is created.
  const [fileVersion] = useState(() => (type === 'video' ? peekHandedOffVersion() : null));
  useEffect(() => clearHandedOffVersion(), []);

  if (creating !== null) {
    const item: ProposalItem = {
      ref: 'new-1',
      type,
      action: 'create',
      document: { [primaryField(type)]: creating },
      ...(fileVersion ? { versions: [fileVersion] } : {}),
    };
    return (
      <div className="page">
        <div className="page-heading">
          <h1>{heading}</h1>
          <p>Only you can see the draft until you submit it.</p>
        </div>
        <DraftEditor
          draft={null}
          items={[item]}
          mainRef="new-1"
          focus={{ ref: 'new-1', field: primaryField(type) }}
        />
      </div>
    );
  }

  return (
    <div className="page page-narrow">
      <div className="page-heading">
        <h1>{heading}</h1>
        <p>Check whether the {singular} is already in the catalog.</p>
      </div>
      {fileVersion && (
        <Notice tone="info" title="Your file is included">
          <p>
            The new video gets your file as its first version. Only its OSHash and the details you
            kept are sent when you save.
          </p>
        </Notice>
      )}
      <ExistingSearch type={type} onCreate={setCreating} />
    </div>
  );
}

// The smallest page size the catalog list accepts.
const SEARCH_PAGE_SIZE = 25;

function ExistingSearch({
  type,
  onCreate,
}: {
  type: RecordType;
  onCreate: (text: string) => void;
}) {
  const id = useId();
  const [text, setText] = useState('');
  const [query, setQuery] = useState('');
  const hashLike = looksLikeOshash(text);
  const isVideo = type === 'video';
  const singular = typeLabel(type).toLowerCase();
  const label = isVideo ? 'Title' : 'Name';

  useEffect(() => {
    const value = text.trim();
    if (looksLikeOshash(value)) return;
    const timer = window.setTimeout(() => setQuery(value), 300);
    return () => window.clearTimeout(timer);
  }, [text]);

  const searching = query !== '';
  const videos = useVideoList(
    { q: query, page: 1, pageSize: SEARCH_PAGE_SIZE },
    searching && isVideo,
  );
  const named = useRecordSearch(type, isVideo ? '' : query);
  const results = isVideo ? videos : named;

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    if (!hashLike) setQuery(text.trim());
  };

  const items = isVideo
    ? (videos.data?.items ?? []).map((video) => ({
        id: video.id,
        name: video.title,
        meta: [
          video.studios.map((studio) => studio.name).join(', '),
          video.publishedOn ? formatCalendarDate(video.publishedOn) : '',
          formatCount(video.versionCount, 'version'),
        ]
          .filter(Boolean)
          .join(' · '),
      }))
    : (named.data?.items ?? []).map((candidate) => ({
        id: candidate.id,
        name: candidate.name,
        meta: [
          candidate.matchedName ? `Also known as ${candidate.matchedName}` : '',
          candidate.context ?? '',
        ]
          .filter(Boolean)
          .join(' · '),
      }));
  const total = isVideo ? (videos.data?.total ?? 0) : items.length;

  return (
    <div className="stack">
      <form
        role="search"
        className="add-search"
        onSubmit={submit}
        aria-label={`Existing ${singular} records`}
      >
        <label htmlFor={id} className="field-label">
          {label}
        </label>
        <div className="list-search-field">
          <Search aria-hidden="true" />
          <input
            id={id}
            type="search"
            value={text}
            onChange={(event) => setText(event.target.value)}
            placeholder={`Search by ${label.toLowerCase()}`}
            autoComplete="off"
            autoFocus
          />
        </div>
        {hashLike && (
          <p className="field-hint" role="status">
            That looks like an OSHash. Search by {label.toLowerCase()} here. You can add file
            versions on the published video.
          </p>
        )}
      </form>

      {searching && (
        <section aria-labelledby="existing-heading" className="stack">
          <h2 id="existing-heading">Existing {isVideo ? 'videos' : `${singular} records`}</h2>
          {results.isPending ? (
            <LoadingState label="Searching" rows={3} />
          ) : results.isError ? (
            <Notice tone="warning">
              The catalog could not be searched. You can still create the {singular}, but check for
              duplicates first if you can.
            </Notice>
          ) : items.length === 0 ? (
            <EmptyState
              compact
              icon={<Search />}
              title={isVideo ? `No videos match “${query}”` : `No ${singular} matches “${query}”`}
              headingLevel={3}
            />
          ) : (
            <>
              <ul className="existing-list">
                {items.map((entry) => (
                  <li key={entry.id}>
                    <Link to={recordPath(type, entry.id)} className="record-link">
                      {entry.name}
                    </Link>
                    {entry.meta && <span className="text-meta">{entry.meta}</span>}
                  </li>
                ))}
              </ul>
              {total > items.length && (
                <p className="text-meta">
                  Showing {items.length} of {total}. Refine the {label.toLowerCase()} to narrow the
                  list.
                </p>
              )}
              <p className="text-secondary">
                Open an existing {singular} to suggest an edit there
                {isVideo ? ' or to add a file version' : ''}.
              </p>
            </>
          )}
        </section>
      )}

      <div className="add-create">
        <Button
          variant="primary"
          icon={<Plus />}
          onClick={() => onCreate(hashLike ? '' : text.trim())}
        >
          {searching ? `None of these, create a new ${singular}` : `Create a new ${singular}`}
        </Button>
      </div>
    </div>
  );
}
