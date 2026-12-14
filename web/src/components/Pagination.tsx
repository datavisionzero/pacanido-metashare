import { useId } from 'react';
import { ChevronLeft, ChevronRight } from 'lucide-react';
import { IconButton } from './IconButton';
import { PAGE_SIZES, pageRange } from '../lib/paging';
import './Pagination.css';

interface PaginationProps {
  /** Total number of results on the server. */
  total: number;
  /** One-based page number. */
  page: number;
  pageSize: number;
  onPageChange: (page: number) => void;
  onPageSizeChange: (pageSize: number) => void;
  pageSizes?: readonly number[];
  /** Names the list for assistive technology, for example "Videos". */
  label?: string;
}

/** Shows the visible range, the total count, the page size, and previous and next buttons. */
export function Pagination({
  total,
  page,
  pageSize,
  onPageChange,
  onPageSizeChange,
  pageSizes = PAGE_SIZES,
  label = 'Results',
}: PaginationProps) {
  const sizeId = useId();
  const { start, end, pages } = pageRange(total, page, pageSize);
  const format = (value: number) => value.toLocaleString('en');

  return (
    <nav className="pagination" aria-label={`${label} pages`}>
      <p className="pagination-range" aria-live="polite">
        {total === 0 ? 'No results' : `${format(start)}–${format(end)} of ${format(total)}`}
      </p>
      <label className="pagination-size" htmlFor={sizeId}>
        Per page
        <select
          id={sizeId}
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
          label="Previous page"
          icon={<ChevronLeft />}
          size="small"
          tooltip="top"
          disabled={page <= 1}
          onClick={() => onPageChange(page - 1)}
        />
        <IconButton
          label="Next page"
          icon={<ChevronRight />}
          size="small"
          tooltip="top"
          disabled={page >= pages}
          onClick={() => onPageChange(page + 1)}
        />
      </div>
    </nav>
  );
}
