import { useEffect, useEffectEvent, useState } from 'react';
import { ListSearchField } from './FilterBar';
import { looksLikeOshash } from '../lib/oshash';

export function DebouncedSearch({
  label,
  query,
  onChange,
}: {
  label: string;
  query: string;
  onChange: (query: string) => void;
}) {
  const [value, setValue] = useState(query);
  const search = useEffectEvent(onChange);
  const term = value.trim();
  const hash = looksLikeOshash(term);
  useEffect(() => {
    if (hash || term === query) return;
    const timer = window.setTimeout(() => search(term), 300);
    return () => window.clearTimeout(timer);
  }, [term, hash, query]);
  return (
    <div className="list-search">
      <ListSearchField
        label={label}
        placeholder={label + '…'}
        value={value}
        onChange={(event) => setValue(event.target.value)}
      />
      {hash && (
        <p role="status" className="list-search-hint">
          Use Identify a video to check an OSHash.
        </p>
      )}
    </div>
  );
}
