import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { Plus, Search } from 'lucide-react';
import { useRecordSearch, type LinkCandidate, type RecordType } from '../../api';
import { useShare } from '../../app/useSession';
import { Badge, ListThumbnail, Spinner } from '../../components';
import { listImageOf } from '../../lib/artwork';
import { typeLabel } from '../../lib/records';

export interface ProposedOption {
  ref: string;
  name: string;
}

interface LinkPickerProps {
  /** The id of the search input, so labels and error links can reach it. */
  id: string;
  /** The accessible name of the search input, for example "Add a studio". */
  label: string;
  type: RecordType;
  /** Records of this type proposed in the same proposal. They can be linked like published ones. */
  proposed?: readonly ProposedOption[];
  /** IDs and references that cannot be chosen again, such as linked records or the record itself. */
  exclude?: readonly string[];
  onSelect: (id: string, name: string) => void;
  /** Proposes a missing record with the search text. Omit to hide the option. */
  onPropose?: (text: string) => void;
  placeholder?: string;
}

const DEBOUNCE_MS = 250;

/**
 * Searches published records of one type for linking. Each result shows identifying context, such
 * as the alternative name that matched or a parent category. Nothing is linked until the member
 * chooses a result; Enter picks a result only when exactly one matches.
 */
export function LinkPicker({
  id,
  label,
  type,
  proposed = [],
  exclude = [],
  onSelect,
  onPropose,
  placeholder,
}: LinkPickerProps) {
  const [text, setText] = useState('');
  const [query, setQuery] = useState('');
  const [hint, setHint] = useState<string | null>(null);
  const inputRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    const timer = setTimeout(() => setQuery(text.trim()), DEBOUNCE_MS);
    return () => clearTimeout(timer);
  }, [text]);

  const artwork = useShare().artworkEnabled;
  const search = useRecordSearch(type, query);
  const typing = text.trim() !== '';
  const lowered = text.trim().toLowerCase();
  const proposedMatches = typing
    ? proposed.filter(
        (option) => !exclude.includes(option.ref) && option.name.toLowerCase().includes(lowered),
      )
    : [];
  const published: LinkCandidate[] =
    typing && query === text.trim()
      ? (search.data?.items ?? []).filter((candidate) => !exclude.includes(candidate.id))
      : [];
  const total = proposedMatches.length + published.length;
  const singular = typeLabel(type).toLowerCase();
  const settled = typing && query === text.trim() && !search.isFetching;

  const choose = (choiceId: string, name: string) => {
    onSelect(choiceId, name);
    setText('');
    setQuery('');
    setHint(null);
  };

  const onKeyDown = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key !== 'Enter') return;
    event.preventDefault();
    if (!settled) return;
    const [firstProposed] = proposedMatches;
    const [firstPublished] = published;
    const only =
      firstProposed && proposedMatches.length === 1 && published.length === 0
        ? { id: firstProposed.ref, name: firstProposed.name }
        : firstPublished && published.length === 1 && proposedMatches.length === 0
          ? { id: firstPublished.id, name: firstPublished.name }
          : null;
    if (only) choose(only.id, only.name);
    else if (total > 1) setHint(`Several records match. Choose the ${singular} you mean.`);
  };

  return (
    <div className="link-picker">
      <div className="list-search-field">
        <Search aria-hidden="true" />
        <input
          ref={inputRef}
          id={id}
          type="search"
          aria-label={label}
          value={text}
          placeholder={placeholder ?? `Search ${typeLabel(type).toLowerCase()} names`}
          autoComplete="off"
          onChange={(event) => {
            setText(event.target.value);
            setHint(null);
          }}
          onKeyDown={onKeyDown}
        />
        {typing && search.isFetching && <Spinner size={16} />}
      </div>
      {typing && (
        <div className="link-results">
          {hint && (
            <p className="field-hint" role="status">
              {hint}
            </p>
          )}
          {settled && total > 1 && !hint && (
            <p className="field-hint">{total} records match. Choose one.</p>
          )}
          {search.isError && (
            <p className="field-error">The search failed. Try again in a moment.</p>
          )}
          {total > 0 && (
            <ul className="link-options" aria-label={`Matching ${singular} records`}>
              {proposedMatches.map((option) => (
                <li key={option.ref}>
                  <button
                    type="button"
                    className="link-option"
                    onClick={() => choose(option.ref, option.name)}
                  >
                    <span className="link-option-name">{option.name}</span>
                    <Badge tone="accent">New in this proposal</Badge>
                  </button>
                </li>
              ))}
              {published.map((candidate) => {
                const image = artwork ? listImageOf(candidate.type, candidate) : null;
                return (
                  <li key={candidate.id}>
                    <button
                      type="button"
                      className={image ? 'link-option link-option-with-image' : 'link-option'}
                      onClick={() => choose(candidate.id, candidate.name)}
                    >
                      {image && (
                        <ListThumbnail
                          id={image.id}
                          ratio={image.ratio}
                          width={image.ratio < 1 ? 30 : 48}
                        />
                      )}
                      <span className="link-option-text">
                        <span className="link-option-name">{candidate.name}</span>
                        {candidate.matchedName && (
                          <span className="text-meta">Also known as {candidate.matchedName}</span>
                        )}
                        {candidate.context && (
                          <span className="text-meta">{candidate.context}</span>
                        )}
                      </span>
                    </button>
                  </li>
                );
              })}
            </ul>
          )}
          {settled && total === 0 && !search.isError && (
            <p className="text-meta">
              No {singular} matches “{text.trim()}”.
            </p>
          )}
          {onPropose && settled && (
            <button
              type="button"
              className="link-propose"
              onClick={() => {
                const value = text.trim();
                setText('');
                setQuery('');
                // The propose button disappears with the text. Focus the search field first so a
                // dialog opened by onPropose returns there, keeping the member's place in the editor.
                inputRef.current?.focus({ preventScroll: true });
                onPropose(value);
              }}
            >
              <Plus aria-hidden="true" />
              Propose a new {singular} “{text.trim()}”
            </button>
          )}
        </div>
      )}
    </div>
  );
}
