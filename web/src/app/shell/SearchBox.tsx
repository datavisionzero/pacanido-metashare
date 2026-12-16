import {
  useEffect,
  useId,
  useRef,
  useState,
  type KeyboardEvent as ReactKeyboardEvent,
  type SubmitEvent,
} from 'react';
import { Link, useLocation, useNavigate, useSearchParams } from 'react-router';
import { Search } from 'lucide-react';
import { SearchSuggestions } from './SearchSuggestions';
import { useSuggestionOptions, type SuggestionOption } from './useSuggestionOptions';
import { normalizeOshash } from '../../lib/oshash';
import { handOffHash } from '../../screens/identify/identifyHandoff';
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
  const listId = useId();
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState<string | null>(null);
  const suggestions = useSuggestionOptions(OSHASH_PATTERN.test(value.trim()) ? '' : value);
  const showSuggestions = open && suggestions.options.length > 0;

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

  const choose = (option: SuggestionOption) => {
    setOpen(false);
    setActive(null);
    void navigate(option.path);
  };

  // Arrow keys move through the suggestions while focus stays in the field; Enter opens the active one.
  const onFieldKeyDown = (event: ReactKeyboardEvent<HTMLInputElement>) => {
    const options = suggestions.options;
    if (event.key === 'Escape' && showSuggestions) {
      event.preventDefault();
      setOpen(false);
      setActive(null);
      return;
    }
    if (event.key !== 'ArrowDown' && event.key !== 'ArrowUp') return;
    event.preventDefault();
    if (!open) setOpen(true);
    if (options.length === 0) return;
    const index = options.findIndex((option) => option.id === active);
    const next =
      event.key === 'ArrowDown'
        ? index < 0 || index === options.length - 1
          ? 0
          : index + 1
        : index <= 0
          ? options.length - 1
          : index - 1;
    setActive(options[next]?.id ?? null);
  };

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const chosen = showSuggestions
      ? suggestions.options.find((option) => option.id === active)
      : undefined;
    if (chosen) {
      choose(chosen);
      return;
    }
    const query = value.trim();
    if (!query) return;
    if (OSHASH_PATTERN.test(query)) {
      setLooksLikeHash(true);
      return;
    }
    setLooksLikeHash(false);
    setOpen(false);
    setActive(null);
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
            setOpen(true);
            setActive(null);
          }}
          onKeyDown={onFieldKeyDown}
          onFocus={() => setOpen(true)}
          onBlur={() => {
            setOpen(false);
            setActive(null);
          }}
          role="combobox"
          aria-expanded={showSuggestions}
          aria-controls={showSuggestions ? listId : undefined}
          aria-autocomplete="list"
          aria-activedescendant={showSuggestions && active ? active : undefined}
          placeholder="Search videos, people, studios…"
          autoComplete="off"
          enterKeyHint="search"
          aria-describedby={looksLikeHash ? 'search-box-hash' : undefined}
        />
        <kbd aria-hidden="true">/</kbd>
      </label>
      {showSuggestions && (
        <SearchSuggestions
          id={listId}
          sections={suggestions.sections}
          activeId={active}
          loading={suggestions.loading}
          onChoose={choose}
        />
      )}
      {looksLikeHash && (
        <p className="search-box-hint" id="search-box-hash" role="status">
          That looks like an OSHash.{' '}
          <Link
            to="/identify"
            onClick={() => {
              // The hash moves to Identify in memory and leaves the search field.
              handOffHash(normalizeOshash(value));
              setValue('');
              setLooksLikeHash(false);
            }}
          >
            Identify a video
          </Link>{' '}
          checks it without saving it.
        </p>
      )}
    </form>
  );
}
