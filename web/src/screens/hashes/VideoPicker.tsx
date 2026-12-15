import { useEffect, useId, useState } from 'react';
import { Search, X } from 'lucide-react';
import { useRecordSearch, type LinkCandidate, type RecordType } from '../../api';
import { IconButton, Spinner } from '../../components';
import { looksLikeOshash } from '../../lib/oshash';
import './Hashes.css';

export interface PickedVideo {
  id: string;
  title: string;
}

interface VideoPickerProps {
  label: string;
  hint?: string;
  value: PickedVideo | null;
  onChange: (video: PickedVideo | null) => void;
  /** Videos that cannot be chosen, such as the video the OSHash belongs to now. */
  exclude?: readonly string[];
  error?: string;
  /** The ID of the search input, for focusing it from an error. */
  id?: string;
  /** The record type to search; videos by default. Merges pick a record of any type. */
  type?: RecordType;
}

/**
 * Searches published videos by title and requires an explicit choice among the results. A typed OSHash is never sent
 * as a search: it would put the hash into a request URL.
 */
export function VideoPicker({
  label,
  hint,
  value,
  onChange,
  exclude = [],
  error,
  id: providedId,
  type = 'video',
}: VideoPickerProps) {
  const noun = type === 'video' ? 'video' : type === 'person' ? 'person' : type;
  const generatedId = useId();
  const id = providedId ?? generatedId;
  const [text, setText] = useState('');
  const [query, setQuery] = useState('');
  const hashLike = looksLikeOshash(text);

  useEffect(() => {
    const trimmed = text.trim();
    if (looksLikeOshash(trimmed)) return;
    const timer = window.setTimeout(() => setQuery(trimmed), 250);
    return () => window.clearTimeout(timer);
  }, [text]);

  const search = useRecordSearch(type, hashLike ? '' : query);
  const results: LinkCandidate[] = (search.data?.items ?? []).filter(
    (candidate) => !exclude.includes(candidate.id),
  );
  const describedBy = [hint ? `${id}-hint` : null, error ? `${id}-error` : null]
    .filter(Boolean)
    .join(' ');

  if (value) {
    return (
      <div className={['field', error && 'field-invalid'].filter(Boolean).join(' ')}>
        <span className="field-label">{label}</span>
        <div className="picked-video">
          <span className="picked-video-title">{value.title}</span>
          <IconButton
            label={`Clear ${value.title}`}
            icon={<X />}
            onClick={() => {
              onChange(null);
              window.setTimeout(() => document.getElementById(id)?.focus(), 0);
            }}
          />
        </div>
        {error && (
          <p className="field-error" id={`${id}-error`}>
            {error}
          </p>
        )}
      </div>
    );
  }

  return (
    <div className={['field', 'video-picker', error && 'field-invalid'].filter(Boolean).join(' ')}>
      <div className="field-label-row">
        <label className="field-label" htmlFor={id}>
          {label}
        </label>
      </div>
      <div className="video-picker-input">
        <Search aria-hidden="true" />
        <input
          id={id}
          type="search"
          role="searchbox"
          className="input"
          value={text}
          onChange={(event) => setText(event.target.value)}
          placeholder={type === 'video' ? 'Search by title…' : 'Search by name…'}
          autoComplete="off"
          aria-invalid={error ? true : undefined}
          aria-describedby={describedBy || undefined}
        />
      </div>
      {hint && (
        <p className="field-hint" id={`${id}-hint`}>
          {hint}
        </p>
      )}
      {hashLike && <p className="field-hint">Search by the video’s title, not by an OSHash.</p>}
      {search.isFetching && query && <Spinner label="Searching" />}
      {query && !hashLike && search.data && results.length === 0 && (
        <p className="text-secondary">
          No published {noun} matches “{query}”.
        </p>
      )}
      {results.length > 0 && (
        <ul
          className="video-picker-results"
          aria-label={`${type === 'video' ? 'Videos' : 'Records'} matching ${query}`}
        >
          {results.map((candidate) => (
            <li key={candidate.id}>
              <button
                type="button"
                className="video-picker-option"
                onClick={() => onChange({ id: candidate.id, title: candidate.name })}
              >
                <span>{candidate.name}</span>
                {(candidate.matchedName || candidate.context) && (
                  <span className="text-meta">
                    {candidate.matchedName ? `Also known as ${candidate.matchedName}` : ''}
                    {candidate.matchedName && candidate.context ? ' · ' : ''}
                    {candidate.context ?? ''}
                  </span>
                )}
                <span className="visually-hidden">, choose this {noun}</span>
              </button>
            </li>
          ))}
        </ul>
      )}
      {error && (
        <p className="field-error" id={`${id}-error`}>
          {error}
        </p>
      )}
    </div>
  );
}
