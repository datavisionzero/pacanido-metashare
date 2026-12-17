import { fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { ScrollFooter } from './ScrollFooter';

function scrollTo(y: number) {
  vi.stubGlobal('scrollY', y);
  fireEvent.scroll(window);
}

function setup() {
  vi.useFakeTimers();
  const list = {
    hasNextPage: true,
    isFetchingNextPage: false,
    isFetchNextPageError: false,
    fetchNextPage: vi.fn(async () => {}),
  };
  const view = render(<ScrollFooter list={list} count={20} />);
  const position = vi.spyOn(screen.getByRole('status').parentElement!, 'getBoundingClientRect');
  const placeFooter = (distance: number) =>
    position.mockReturnValue(new DOMRect(0, window.innerHeight + distance, 100, 40));
  placeFooter(360);
  return { ...view, list, placeFooter };
}

afterEach(() => vi.useRealTimers());

describe('automatic list loading', () => {
  it('starts immediately near the end and combines rapid movement into one advance at 300 ms', () => {
    const { list, rerender, placeFooter } = setup();
    placeFooter(361);
    scrollTo(1);
    expect(list.fetchNextPage).not.toHaveBeenCalled();
    placeFooter(360);
    scrollTo(2);
    expect(list.fetchNextPage).toHaveBeenCalledExactlyOnceWith({ cancelRefetch: false });
    rerender(<ScrollFooter list={{ ...list, isFetchingNextPage: true }} count={20} />);
    vi.advanceTimersByTime(80);
    rerender(<ScrollFooter list={list} count={40} />);
    for (let y = 3; y < 103; y++) scrollTo(y);
    vi.advanceTimersByTime(219);
    scrollTo(103);
    expect(list.fetchNextPage).toHaveBeenCalledTimes(1);
    vi.advanceTimersByTime(1);
    expect(list.fetchNextPage).toHaveBeenCalledTimes(2);
    vi.advanceTimersByTime(3000);
    expect(list.fetchNextPage).toHaveBeenCalledTimes(2);
  });

  it('lets a manual request replace a pending automatic one immediately', () => {
    const { list } = setup();
    scrollTo(1);
    scrollTo(2);
    fireEvent.click(screen.getByRole('button', { name: 'Load more' }));
    expect(list.fetchNextPage).toHaveBeenCalledTimes(2);
    vi.advanceTimersByTime(300);
    expect(list.fetchNextPage).toHaveBeenCalledTimes(2);
  });

  it.each(['up', 'outside', 'loading', 'failed', 'end', 'unmount'])(
    'discards a pending advance when the list changes (%s)',
    (change) => {
      const { list, rerender, unmount, placeFooter } = setup();
      scrollTo(1);
      scrollTo(2);
      if (change === 'up') scrollTo(1);
      if (change === 'outside') placeFooter(361);
      if (change === 'unmount') unmount();
      if (change === 'loading' || change === 'failed' || change === 'end') {
        rerender(
          <ScrollFooter
            list={{
              ...list,
              isFetchingNextPage: change === 'loading',
              isFetchNextPageError: change === 'failed',
              hasNextPage: change !== 'end',
            }}
            count={40}
          />,
        );
        scrollTo(3);
      }
      vi.advanceTimersByTime(600);
      expect(list.fetchNextPage).toHaveBeenCalledTimes(1);
    },
  );
});
