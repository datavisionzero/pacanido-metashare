import { useId, useState, type KeyboardEvent as ReactKeyboardEvent, type SubmitEvent } from 'react';
import { Link, useNavigate } from 'react-router';
import { Search } from 'lucide-react';
import { SearchSuggestions } from './SearchSuggestions';
import { useSuggestionOptions, type SuggestionOption } from './useSuggestionOptions';
import { normalizeOshash } from '../../lib/oshash';
import { handOffHash } from '../../screens/identify/identifyHandoff';
import './SearchBox.css';

// A 16-digit hexadecimal value is almost certainly an OSHash. Lookup hashes never go into a URL
// or the browser history, so the search box points to Identify a video instead.
const OSHASH_PATTERN = /^[0-9a-f]{16}$/i;

export function SearchBox({ onNavigate }: { onNavigate?: () => void }) {
  const navigate = useNavigate();
  const [value, setValue] = useState('');
  const [looksLikeHash, setLooksLikeHash] = useState(false);
  const listId = useId();
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState<string | null>(null);
  const suggestions = useSuggestionOptions(OSHASH_PATTERN.test(value.trim()) ? '' : value);
  const showSuggestions = open && suggestions.options.length > 0;

  const choose = (option: SuggestionOption) => {
    setOpen(false);
    setActive(null);
    onNavigate?.();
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
    onNavigate?.();
    void navigate(`/browse/videos?q=${encodeURIComponent(query)}`);
  };

  return (
    <form className="search-box" role="search" onSubmit={submit}>
      <label className="search-box-field">
        <Search aria-hidden="true" />
        <span className="visually-hidden">Search the catalog</span>
        <input
          data-autofocus={onNavigate ? true : undefined}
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
        {!onNavigate && <kbd aria-hidden="true">/</kbd>}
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
              onNavigate?.();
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
