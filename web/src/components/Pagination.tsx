import { useId, type ReactNode } from 'react';
import { ChevronLeft, ChevronRight } from 'lucide-react';
import { IconButton } from './IconButton';
import { PAGE_SIZES, pageRange } from '../lib/paging';
import { formatCount } from '../lib/format';
import './Pagination.css';

interface PageControls {
  /** One-based page number. */
  page: number;
  pageSize: number;
  onPageChange: (page: number) => void;
  onPageSizeChange: (pageSize: number) => void;
  pageSizes?: readonly number[];
  /** Names the list for assistive technology, for example "Videos". */
  label?: string;
}

interface NavigationProps extends PageControls {
  hasNext: boolean;
  previousLabel?: string;
  nextLabel?: string;
  disabled?: boolean;
}

const format = (value: number) => value.toLocaleString('en');

/** The total for the current search and filters, independent of the visible page. */
export function ListCount({
  total,
  singular,
  plural,
}: {
  total: number;
  singular: string;
  plural?: string;
}) {
  return (
    <span className="list-count" aria-live="polite">
      {formatCount(total, singular, plural)}
    </span>
  );
}

/** The standard results layout keeps the footer outside a wide table's scroll area. */
export function ListResults({
  children,
  count,
  paging,
}: {
  children: ReactNode;
  /** Rows on this page. Without paging the list is complete. */
  count: number;
  paging?: NavigationProps & { total?: number };
}) {
  const complete = !paging || (paging.page === 1 && !paging.hasNext);
  let footer: ReactNode = null;
  if (count > 0) {
    if (paging && (!complete || count > PAGE_SIZES[0])) {
      const offset = (paging.page - 1) * paging.pageSize;
      const range = `${format(offset + 1)}–${format(offset + count)}`;
      const total = paging.total ?? (complete ? count : undefined);
      footer = (
        <PageNavigation
          {...paging}
          summary={total === undefined ? range : `${range} of ${format(total)}`}
        />
      );
    } else {
      footer = (
        <p className="pagination" aria-live="polite">
          {formatCount(count, 'result')}
        </p>
      );
    }
  }
  return (
    <div className="list-results">
      {children}
      {footer}
    </div>
  );
}

/** Shows the visible range, the total count, the page size, and previous and next buttons. */
export function Pagination({ total, ...props }: PageControls & { total: number }) {
  const { start, end, pages } = pageRange(total, props.page, props.pageSize);
  return (
    <PageNavigation
      {...props}
      hasNext={props.page < pages}
      summary={total === 0 ? 'No results' : `${format(start)}–${format(end)} of ${format(total)}`}
    />
  );
}

function PageNavigation({
  summary,
  page,
  pageSize,
  onPageChange,
  onPageSizeChange,
  pageSizes = PAGE_SIZES,
  label = 'Results',
  previousLabel = 'Previous page',
  nextLabel = 'Next page',
  hasNext,
  disabled = false,
}: NavigationProps & { summary: string }) {
  const sizeId = useId();
  return (
    <nav className="pagination" aria-label={`${label} pages`}>
      <p className="pagination-range" aria-live="polite">
        {summary}
      </p>
      <label className="pagination-size" htmlFor={sizeId}>
        Per page
        <select
          id={sizeId}
          disabled={disabled}
          value={pageSize}
          onChange={(event) => onPageSizeChange(Number(event.target.value))}
        >
          {pageSizes.map((size) => (
            <option key={size} value={size}>
              {size}
            </option>
          ))}
        </select>
      </label>
      <div className="pagination-buttons">
        <IconButton
          label={previousLabel}
          icon={<ChevronLeft />}
          size="small"
          tooltip="top"
          disabled={disabled || page <= 1}
          onClick={() => onPageChange(page - 1)}
        />
        <IconButton
          label={nextLabel}
          icon={<ChevronRight />}
          size="small"
          tooltip="top"
          disabled={disabled || !hasNext}
          onClick={() => onPageChange(page + 1)}
        />
      </div>
    </nav>
  );
}
