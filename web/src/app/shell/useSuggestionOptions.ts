import { useEffect, useState } from 'react';
import { useSuggestions, type NamedSummary, type VideoSummary } from '../../api';
import { collectionInfo, recordPath } from '../../lib/records';

// Suggestions under the catalog search box (Vision: simple search first). They come from the shared catalog search,
// grouped by record type, and are never stored. Typing pauses briefly before asking, and each answer belongs to
// its own query, so a late answer to older text never replaces the current suggestions.

const PAUSE_MS = 150;

/** One selectable row: a record, a group's full list, or the complete search. */
export interface SuggestionOption {
  id: string;
  path: string;
  label: string;
  meta?: string;
}

export interface SuggestionSection {
  label: string;
  options: SuggestionOption[];
}

function useSettled(value: string): string {
  const [settled, setSettled] = useState(value);
  useEffect(() => {
    const timer = window.setTimeout(() => setSettled(value), PAUSE_MS);
    return () => window.clearTimeout(timer);
  }, [value]);
  return settled;
}

function nameOf(item: VideoSummary | NamedSummary): string {
  return 'title' in item ? item.title : item.name;
}

/** The context under a suggestion: a child category's parent and the alternative name that matched. */
function metaOf(item: VideoSummary | NamedSummary): string | undefined {
  const parts = [
    'parent' in item && item.parent ? `In ${item.parent.name}` : null,
    item.matchedName ? `Matches “${item.matchedName}”` : null,
  ].filter((part): part is string => part !== null);
  return parts.length > 0 ? parts.join(' · ') : undefined;
}

/** Loads suggestions for the typed text and lays them out as sections of options plus "Show all results". */
export function useSuggestionOptions(text: string): {
  sections: SuggestionSection[];
  options: SuggestionOption[];
  loading: boolean;
} {
  const settled = useSettled(text.trim());
  const suggestions = useSuggestions(settled);
  const current = text.trim();
  if (current.length < 2) return { sections: [], options: [], loading: false };

  const sections: SuggestionSection[] = [];
  for (const group of suggestions.data?.groups ?? []) {
    const collection = collectionInfo(group.collection);
    if (!collection || group.items.length === 0) continue;
    const options: SuggestionOption[] = group.items.map((item) => ({
      id: `suggestion-${item.id}`,
      path: recordPath(collection.type, item.id),
      label: nameOf(item),
      meta: metaOf(item),
    }));
    if (group.total > group.items.length) {
      options.push({
        id: `suggestion-all-${collection.id}`,
        path: `/browse/${collection.id}?q=${encodeURIComponent(current)}`,
        label: `Show all ${group.total.toLocaleString('en')} ${collection.label.toLowerCase()}`,
      });
    }
    sections.push({ label: collection.label, options });
  }
  // All results open the first type with matches; Browse then shows the counts of every type in its tabs.
  const first = suggestions.data?.groups.find((group) => group.total > 0)?.collection ?? 'videos';
  const all: SuggestionOption = {
    id: 'suggestion-all',
    path: `/browse/${first}?q=${encodeURIComponent(current)}`,
    label: 'Show all results',
    meta: `for “${current}”`,
  };
  sections.push({ label: '', options: [all] });
  return {
    sections,
    options: sections.flatMap((section) => section.options),
    loading: suggestions.isFetching || settled !== current,
  };
}
