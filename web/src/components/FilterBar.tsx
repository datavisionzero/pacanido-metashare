import { useId, useState, type InputHTMLAttributes, type ReactNode } from 'react';
import { ArrowDownUp, ChevronDown, Ellipsis, Search, SlidersHorizontal, X } from 'lucide-react';
import { Button } from './Button';
import { Dialog } from './Dialog';
import { Menu, type MenuItem } from './Menu';
import './FilterBar.css';

export function ListSearchField({
  label,
  ...props
}: InputHTMLAttributes<HTMLInputElement> & { label: string }) {
  return (
    <label className="list-search-field">
      <Search aria-hidden="true" />
      <input type="search" autoComplete="off" aria-label={label} {...props} />
    </label>
  );
}

export function ListSelect<T extends string>({
  label,
  value,
  options,
  onChange,
  sort = false,
}: {
  label: string;
  value: T;
  options: readonly { value: T; label: string }[];
  onChange: (value: T) => void;
  sort?: boolean;
}) {
  return (
    <label className={sort ? 'list-select list-sort' : 'list-select'}>
      {sort && <ArrowDownUp aria-hidden="true" />}
      <select
        aria-label={label}
        value={value}
        onChange={(event) => onChange(event.target.value as T)}
      >
        {options.map((option) => (
          <option key={option.value} value={option.value}>
            {option.label}
          </option>
        ))}
      </select>
      <ChevronDown aria-hidden="true" />
    </label>
  );
}

export function ViewOptions({ items, header }: { items: MenuItem[]; header?: ReactNode }) {
  return (
    <Menu
      label="View options"
      triggerClassName="view-options"
      trigger={<Ellipsis aria-hidden="true" />}
      header={header}
      items={items}
    />
  );
}

export interface FilterChip<T> {
  key: string;
  label: string;
  /** Applied values with this condition (including any dependent fields) removed. */
  without: T;
}

interface FilterBarProps<T> {
  primary?: ReactNode;
  actions?: ReactNode;
  value: T;
  empty: T;
  chips: FilterChip<T>[];
  onApply: (next: T) => void;
  children: (draft: T, change: (next: T) => void) => ReactNode;
}

/** Keep edits local to the panel. Closing it never changes the query or the page. */
export function FilterBar<T extends object>({
  primary,
  actions,
  value,
  empty,
  chips,
  onApply,
  children,
}: FilterBarProps<T>) {
  const [draft, setDraft] = useState<T | null>(null);
  const [expanded, setExpanded] = useState(false);
  // Remount the fields on Clear so unfinished autocomplete text is cleared too.
  const [reset, setReset] = useState(0);
  const formId = useId();
  const close = () => setDraft(null);
  const apply = (next: T) => {
    onApply(next);
    setExpanded(false);
    close();
  };
  return (
    <div className="filter-bar">
      <div className="list-toolbar">
        {primary}
        <Button
          icon={<SlidersHorizontal />}
          aria-haspopup="dialog"
          className={chips.length ? 'filters-active' : ''}
          onClick={() => setDraft(value)}
        >
          Filters{chips.length > 0 && <span className="filter-count">{chips.length}</span>}
        </Button>
        {actions && <div className="list-actions">{actions}</div>}
      </div>
      {chips.length > 0 && (
        <div className="active-filters" aria-label="Active filters" role="group">
          <ul>
            {(expanded ? chips : chips.slice(0, 3)).map((chip) => (
              <li key={chip.key} className="active-filter">
                <span title={chip.label}>{chip.label}</span>
                <button
                  type="button"
                  aria-label={`Remove filter: ${chip.label}`}
                  title="Remove this filter"
                  onClick={() => onApply(chip.without)}
                >
                  <X aria-hidden="true" />
                </button>
              </li>
            ))}
          </ul>
          {chips.length > 3 && (
            <Button
              size="small"
              variant="quiet"
              aria-expanded={expanded}
              onClick={() => setExpanded(!expanded)}
            >
              {expanded ? 'Show less' : `+${chips.length - 3} more`}
            </Button>
          )}
          <Button size="small" variant="quiet" onClick={() => apply(empty)}>
            Clear filters
          </Button>
        </div>
      )}
      {draft !== null && (
        <Dialog
          open
          placement="end"
          title={
            <>
              <SlidersHorizontal aria-hidden="true" />
              Filters
            </>
          }
          onClose={close}
          footer={
            <>
              <Button
                className="clear-filter-draft"
                variant="quiet"
                onClick={() => {
                  setDraft(empty);
                  setReset((current) => current + 1);
                }}
              >
                Clear
              </Button>
              <Button onClick={close}>Cancel</Button>
              <Button variant="primary" type="submit" form={formId}>
                Apply filters
              </Button>
            </>
          }
        >
          <form
            key={reset}
            id={formId}
            className="panel-content filter-fields"
            onSubmit={(event) => {
              event.preventDefault();
              apply(draft);
            }}
          >
            {children(draft, setDraft)}
          </form>
        </Dialog>
      )}
    </div>
  );
}
