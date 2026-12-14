export const PAGE_SIZES = [25, 50, 100] as const;
export const DEFAULT_PAGE_SIZE = 50;

/** The visible one-based range and page count for a server-side result list. */
export function pageRange(total: number, page: number, pageSize: number) {
  if (total <= 0) return { start: 0, end: 0, pages: 1 };
  const pages = Math.max(1, Math.ceil(total / pageSize));
  const current = Math.min(Math.max(1, page), pages);
  const start = (current - 1) * pageSize + 1;
  const end = Math.min(total, current * pageSize);
  return { start, end, pages };
}
