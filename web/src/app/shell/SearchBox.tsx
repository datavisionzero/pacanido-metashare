import { useEffect, useRef, useState, type SubmitEvent } from 'react';
import { Link, useLocation, useNavigate, useSearchParams } from 'react-router';
import { Search } from 'lucide-react';
import './SearchBox.css';

// A 16-digit hexadecimal value is almost certainly an OSHash. Lookup hashes never go into a URL
// or the browser history, so the search box points to Identify a video instead.
const OSHASH_PATTERN = /^[0-9a-f]{16}$/i;

function isTypingTarget(target: EventTarget | null): boolean {
  if (!(target instanceof HTMLElement)) return false;
  return target.isContentEditable || ['INPUT', 'TEXTAREA', 'SELECT'].includes(target.tagName);
}

/** Global catalog search. Submitting opens Browse → Videos with the query. Press / to focus it. */
export function SearchBox() {
  const navigate = useNavigate();
  const location = useLocation();
  const [params] = useSearchParams();
  const urlQuery = location.pathname === '/browse/videos' ? (params.get('q') ?? '') : '';
  const [value, setValue] = useState(urlQuery);
  const [looksLikeHash, setLooksLikeHash] = useState(false);
  const inputRef = useRef<HTMLInputElement>(null);

  const [syncedQuery, setSyncedQuery] = useState(urlQuery);
  if (syncedQuery !== urlQuery) {
    setSyncedQuery(urlQuery);
    setValue(urlQuery);
  }

  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key !== '/' || event.ctrlKey || event.metaKey || event.altKey) return;
      if (isTypingTarget(event.target) || document.querySelector('dialog[open]')) return;
      event.preventDefault();
      inputRef.current?.focus();
    };
    document.addEventListener('keydown', onKeyDown);
    return () => document.removeEventListener('keydown', onKeyDown);
  }, []);

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const query = value.trim();
    if (!query) return;
    if (OSHASH_PATTERN.test(query)) {
      setLooksLikeHash(true);
      return;
    }
    setLooksLikeHash(false);
    void navigate(`/browse/videos?q=${encodeURIComponent(query)}`);
  };

  return (
    <form className="search-box" role="search" onSubmit={submit}>
      <label className="search-box-field">
        <Search aria-hidden="true" />
        <span className="visually-hidden">Search the catalog</span>
        <input
          ref={inputRef}
          type="search"
          name="q"
          value={value}
          onChange={(event) => {
            setValue(event.target.value);
            setLooksLikeHash(false);
          }}
          placeholder="Search videos, people, studios…"
          autoComplete="off"
          enterKeyHint="search"
          aria-describedby={looksLikeHash ? 'search-box-hash' : undefined}
        />
        <kbd aria-hidden="true">/</kbd>
      </label>
      {looksLikeHash && (
        <p className="search-box-hint" id="search-box-hash" role="status">
          That looks like an OSHash. <Link to="/identify">Identify a video</Link> checks it without
          saving it.
        </p>
      )}
    </form>
  );
}
