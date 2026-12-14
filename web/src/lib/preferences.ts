import { DEFAULT_PAGE_SIZE, PAGE_SIZES } from './paging';

// Display preferences only. Nothing sensitive is ever stored in the browser.

function pageSizeKey(memberId: string): string {
  return `metashare.pageSize.${memberId}`;
}

export function readPageSize(memberId: string): number {
  try {
    const stored = Number(window.localStorage.getItem(pageSizeKey(memberId)));
    return (PAGE_SIZES as readonly number[]).includes(stored) ? stored : DEFAULT_PAGE_SIZE;
  } catch {
    return DEFAULT_PAGE_SIZE;
  }
}

export function writePageSize(memberId: string, pageSize: number): void {
  try {
    window.localStorage.setItem(pageSizeKey(memberId), String(pageSize));
  } catch {
    // Storage can be unavailable, for example in private windows. The choice then lasts the visit.
  }
}
