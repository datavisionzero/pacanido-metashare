import type { SuggestionOption, SuggestionSection } from './useSuggestionOptions';
import './SearchSuggestions.css';

/** The listbox under the search field. The field keeps focus; the active option is announced through it. */
export function SearchSuggestions({
  id,
  sections,
  activeId,
  loading,
  onChoose,
}: {
  id: string;
  sections: SuggestionSection[];
  activeId: string | null;
  loading: boolean;
  onChoose: (option: SuggestionOption) => void;
}) {
  const hasRecords = sections.some((section) => section.label !== '');
  return (
    <div className="search-suggestions">
      {!hasRecords && (
        <p className="search-suggestions-status" role="status">
          {loading ? 'Searching…' : 'No suggestions. Search anyway with Enter.'}
        </p>
      )}
      <ul id={id} role="listbox" aria-label="Suggestions" className="search-suggestions-list">
        {sections.map((section, index) => (
          <li key={section.label || `all-${index}`} role="presentation">
            {section.label && (
              <p className="search-suggestions-group" aria-hidden="true">
                {section.label}
              </p>
            )}
            <ul role="group" aria-label={section.label || 'Search'}>
              {section.options.map((option) => (
                <li
                  key={option.id}
                  id={option.id}
                  role="option"
                  aria-selected={option.id === activeId}
                  className={
                    option.id === activeId
                      ? 'search-suggestion search-suggestion-active'
                      : 'search-suggestion'
                  }
                  // Choosing with the pointer must not blur the field first, or the list would close.
                  onMouseDown={(event) => event.preventDefault()}
                  onClick={() => onChoose(option)}
                >
                  <span className="search-suggestion-label">{option.label}</span>
                  {option.meta && <span className="search-suggestion-meta">{option.meta}</span>}
                </li>
              ))}
            </ul>
          </li>
        ))}
      </ul>
    </div>
  );
}
