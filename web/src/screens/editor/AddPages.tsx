import { useEffect, useId, useState, type SubmitEvent } from 'react';
import { Link } from 'react-router';
import { ArrowRight, Film, Plus, Search } from 'lucide-react';
import { useVideoList, type ProposalItem } from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import { Button, EmptyState, LoadingState, Notice } from '../../components';
import { formatCalendarDate, formatCount } from '../../lib/format';
import { looksLikeOshash } from '../../lib/oshash';
import { recordPath } from '../../lib/records';
import { VideoEditor } from './VideoEditor';
import './AddPages.css';

/** Add: choose the record type. Only types the editor supports are offered. */
export function AddPage() {
  useDocumentTitle('Add');
  return (
    <div className="page page-narrow">
      <div className="page-heading">
        <h1>Add</h1>
        <p>Choose what to add. You can check whether it already exists first.</p>
      </div>
      <ul className="type-choices">
        <li>
          <Link to="/add/video" className="type-choice">
            <Film aria-hidden="true" />
            <span>
              <strong>Video</strong>
              <span className="text-secondary">A film, episode, or clip. A title is enough.</span>
            </span>
            <ArrowRight aria-hidden="true" className="type-choice-arrow" />
          </Link>
        </li>
      </ul>
    </div>
  );
}

// The smallest page size the server accepts.
const SEARCH_PAGE_SIZE = 25;

/** Add → Video: search for an existing video first, then create one with the search text. */
export function AddVideoPage() {
  useDocumentTitle('Add a video');
  const [creating, setCreating] = useState<string | null>(null);

  if (creating !== null) {
    const item: ProposalItem = {
      ref: 'new-1',
      type: 'video',
      action: 'create',
      document: { title: creating },
    };
    return (
      <div className="page page-narrow">
        <div className="page-heading">
          <h1>Add a video</h1>
          <p>Only you can see the draft until you submit it.</p>
        </div>
        <VideoEditor draft={null} items={[]} item={item} focusField="title" />
      </div>
    );
  }

  return (
    <div className="page page-narrow">
      <div className="page-heading">
        <h1>Add a video</h1>
        <p>Check whether the video is already in the catalog.</p>
      </div>
      <ExistingVideoSearch onCreate={setCreating} />
    </div>
  );
}

function ExistingVideoSearch({ onCreate }: { onCreate: (title: string) => void }) {
  const id = useId();
  const [text, setText] = useState('');
  const [query, setQuery] = useState('');
  const hashLike = looksLikeOshash(text);

  useEffect(() => {
    const value = text.trim();
    if (looksLikeOshash(value)) return;
    const timer = window.setTimeout(() => setQuery(value), 300);
    return () => window.clearTimeout(timer);
  }, [text]);

  const searching = query !== '';
  const results = useVideoList({ q: query, page: 1, pageSize: SEARCH_PAGE_SIZE }, searching);

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    if (!hashLike) setQuery(text.trim());
  };

  return (
    <div className="stack">
      <form role="search" className="add-search" onSubmit={submit} aria-label="Existing videos">
        <label htmlFor={id} className="field-label">
          Title
        </label>
        <div className="list-search-field">
          <Search aria-hidden="true" />
          <input
            id={id}
            type="search"
            value={text}
            onChange={(event) => setText(event.target.value)}
            placeholder="Search by title"
            autoComplete="off"
            autoFocus
          />
        </div>
        {hashLike && (
          <p className="field-hint" role="status">
            That looks like an OSHash. Search by title here. You can add file versions on the
            published video.
          </p>
        )}
      </form>

      {searching && (
        <section aria-labelledby="existing-heading" className="stack">
          <h2 id="existing-heading">Existing videos</h2>
          {results.isPending ? (
            <LoadingState label="Searching" rows={3} />
          ) : results.isError ? (
            <Notice tone="warning">
              The catalog could not be searched. You can still create the video, but check for
              duplicates first if you can.
            </Notice>
          ) : results.data.items.length === 0 ? (
            <EmptyState
              compact
              icon={<Search />}
              title={`No videos match “${query}”`}
              headingLevel={3}
            />
          ) : (
            <>
              <ul className="existing-list">
                {results.data.items.map((video) => (
                  <li key={video.id}>
                    <Link to={recordPath('video', video.id)} className="record-link">
                      {video.title}
                    </Link>
                    <span className="text-meta">
                      {[
                        video.studios.map((studio) => studio.name).join(', '),
                        video.publishedOn ? formatCalendarDate(video.publishedOn) : '',
                        formatCount(video.versionCount, 'version'),
                      ]
                        .filter(Boolean)
                        .join(' · ')}
                    </span>
                  </li>
                ))}
              </ul>
              {results.data.total > results.data.items.length && (
                <p className="text-meta">
                  Showing {results.data.items.length} of {results.data.total}. Refine the title to
                  narrow the list.
                </p>
              )}
              <p className="text-secondary">
                Open an existing video to add a file version or suggest an edit there.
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
          {searching ? 'None of these, create a new video' : 'Create a new video'}
        </Button>
      </div>
    </div>
  );
}
