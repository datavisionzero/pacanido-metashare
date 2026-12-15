import { useEffect, useRef } from 'react';

// The temporary browsing context behind "Back to results" (vision: orientation and return paths): the scroll position
// and the result the member opened, per results address. It lives in this tab's session storage only, apart from
// saved searches, and never holds a lookup hash: list addresses cannot contain one.

const PREFIX = 'metashare.results.';

interface ResultPosition {
  scrollY: number;
  recordId: string | null;
}

/** Remembers where the member was in a result list before opening a record. */
export function rememberResultPosition(from: string, recordId: string | null): void {
  try {
    window.sessionStorage.setItem(
      PREFIX + from,
      JSON.stringify({ scrollY: Math.round(window.scrollY), recordId } satisfies ResultPosition),
    );
  } catch {
    // Storage can be unavailable; the list then opens at the top.
  }
}

function readResultPosition(from: string): ResultPosition | null {
  try {
    const raw = window.sessionStorage.getItem(PREFIX + from);
    if (!raw) return null;
    const value = JSON.parse(raw) as Partial<ResultPosition>;
    return typeof value.scrollY === 'number'
      ? {
          scrollY: value.scrollY,
          recordId: typeof value.recordId === 'string' ? value.recordId : null,
        }
      : null;
  } catch {
    return null;
  }
}

/**
 * Restores the scroll position and focus once the results are on screen, when the member returns to the list. The
 * record they opened gets the focus, so the keyboard continues from there.
 */
export function useRestoreResultPosition(from: string, returning: boolean, ready: boolean): void {
  const done = useRef(false);
  useEffect(() => {
    if (!returning || !ready || done.current) return;
    const position = readResultPosition(from);
    if (!position) return;
    // After the shell's own scroll reset for the new page.
    const timer = window.setTimeout(() => {
      done.current = true;
      window.scrollTo(0, position.scrollY);
      if (position.recordId) {
        const link = document.querySelector<HTMLElement>(
          `[data-record-id="${CSS.escape(position.recordId)}"] a[href]`,
        );
        link?.focus({ preventScroll: true });
      }
    }, 0);
    return () => window.clearTimeout(timer);
  }, [from, returning, ready]);
}

/** The ID of the first result whose row or card is visible, to keep it in sight when the view changes. */
export function firstVisibleResult(): string | null {
  const items = document.querySelectorAll<HTMLElement>('.browse-results [data-record-id]');
  for (const item of items) {
    const box = item.getBoundingClientRect();
    if (box.bottom > 80 && box.top < window.innerHeight) return item.dataset.recordId ?? null;
  }
  return null;
}

export function scrollResultIntoView(recordId: string): void {
  window.requestAnimationFrame(() => {
    document
      .querySelector<HTMLElement>(`.browse-results [data-record-id="${CSS.escape(recordId)}"]`)
      ?.scrollIntoView({ block: 'start' });
  });
}
