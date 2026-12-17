import { useEffect, useEffectEvent, useState } from 'react';
import { Search } from 'lucide-react';
import { looksLikeOshash } from '../../lib/oshash';

export function ReportSearch({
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
      <label className="list-search-field">
        <Search aria-hidden="true" />
        <input
          type="search"
          aria-label={label}
          autoComplete="off"
          placeholder={label + '…'}
          value={value}
          onChange={(event) => setValue(event.target.value)}
        />
      </label>
      {hash && (
        <p role="status" className="list-search-hint">
          Use Identify a video to check an OSHash.
        </p>
      )}
    </div>
  );
}
