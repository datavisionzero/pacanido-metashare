import { fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { DateField } from './DateField';
import { calendarToday, isDay, shortcuts } from '../lib/calendar';

const button = (name: string) => screen.getByRole('button', { name });
const input = (name: string) => screen.getByRole('textbox', { name });
const fill = (name: string, value: string) => fireEvent.change(input(name), { target: { value } });

afterEach(() => vi.useRealTimers());

describe('calendar dates', () => {
  it('distinguishes days ago from an inclusive period across the year boundary', () => {
    const day = '2026-01-03';
    expect(shortcuts(day, false, false)).toContainEqual({
      label: '7 days ago',
      from: '2025-12-27',
      until: '',
    });
    expect(shortcuts(day, true, false)).toEqual(
      expect.arrayContaining([
        { label: 'Last 7 days', from: '2025-12-28', until: day },
        { label: 'Last month', from: '2025-12-01', until: '2025-12-31' },
        { label: 'Month to date', from: '2026-01-01', until: day },
      ]),
    );
    expect(shortcuts('2024-03-01', true, false)).toContainEqual({
      label: 'Last month',
      from: '2024-02-01',
      until: '2024-02-29',
    });
  });
  it('keeps the calendar day in the requested zone and rejects normalized or partial dates', () => {
    const now = new Date('2026-04-04T23:45:00Z');
    vi.spyOn(now, 'getTimezoneOffset').mockReturnValue(-120);
    expect(calendarToday(false, now)).toBe('2026-04-05');
    expect(calendarToday(true, now)).toBe('2026-04-04');
    for (const date of [
      '0000-01-01',
      '2025-02-29',
      '2026-04-31',
      '2026-2-2',
      '2026-12-1',
      '2026-01-01x',
    ])
      expect(isDay(date)).toBe(false);
  });
});

describe('DateField', () => {
  it('keeps changes private until Done and returns focus on dismissal', async () => {
    const user = userEvent.setup();
    const change = vi.fn();
    render(<DateField label="Release date" value="2024-02-03" onChange={change} />);
    const trigger = screen.getByLabelText('Release date');
    await user.click(trigger);
    await user.click(button('Yesterday'));
    await user.keyboard('{Escape}');
    expect(trigger).toHaveFocus();
    await user.click(trigger);
    expect(input('Exact date')).toHaveValue('2024-02-03');
    await user.click(button('Clear date'));
    await user.click(button('Cancel'));
    expect(change).not.toHaveBeenCalled();
    await user.click(trigger);
    await user.click(button('Next month'));
    await user.click(button('Mar 3, 2024'));
    await user.click(button('Done'));
    expect(change).toHaveBeenCalledExactlyOnceWith('2024-03-03');
  });
  it('accepts an exact replacement after a shortcut and blocks invalid dates', async () => {
    vi.setSystemTime(new Date('2026-12-17T12:00Z'));
    const user = userEvent.setup();
    const change = vi.fn();
    render(<DateField label="Since" utc value="" onChange={change} />);
    await user.click(screen.getByLabelText('Since'));
    await user.click(button('7 days ago'));
    expect(input('Exact date')).toHaveValue('2026-12-10');
    fill('Exact date', '2025-02-29');
    expect(button('Done')).toBeDisabled();
    expect(screen.getByRole('alert')).toHaveTextContent('YYYY-MM-DD');
    fill('Exact date', '2024-02-29');
    await user.click(input('Exact date'));
    await user.keyboard('{Enter}');
    expect(change).toHaveBeenCalledExactlyOnceWith('2024-02-29');
  });
  it('allows same-day and open ranges while rejecting reversed bounds', async () => {
    const user = userEvent.setup();
    const change = vi.fn();
    render(<DateField range label="Submitted" value={{ from: '', until: '' }} onChange={change} />);
    await user.click(screen.getByLabelText('Submitted'));
    await user.click(button('Last 7 days'));
    expect(screen.getByText('7 days')).toBeVisible();
    fill('From', '2026-01-02');
    fill('Until', '2026-01-01');
    expect(button('Done')).toBeDisabled();
    fill('Until', '2026-01-02');
    expect(screen.getByText('1 day')).toBeVisible();
    await user.click(button('Clear From'));
    await user.click(button('Done'));
    expect(change).toHaveBeenCalledExactlyOnceWith({ from: '', until: '2026-01-02' });
  });
  it('chooses both bounds across months and clears them together', async () => {
    const user = userEvent.setup();
    const change = vi.fn();
    render(
      <DateField
        range
        label="Submitted"
        value={{ from: '2024-02-01', until: '' }}
        onChange={change}
      />,
    );
    await user.click(screen.getByLabelText('Submitted'));
    await user.click(button('Feb 29, 2024'));
    await user.click(button('Next month'));
    await user.click(button('Mar 5, 2024'));
    expect(screen.getByText('6 days')).toBeVisible();
    await user.click(button('Done'));
    expect(change).toHaveBeenCalledWith({ from: '2024-02-29', until: '2024-03-05' });
    await user.click(screen.getByLabelText('Submitted'));
    await user.click(button('Clear dates'));
    await user.click(button('Done'));
    expect(change).toHaveBeenLastCalledWith({ from: '', until: '' });
  });
  it('enforces expiry limits in shortcuts, typed dates and the calendar', async () => {
    vi.setSystemTime(new Date(2026, 11, 17, 12));
    const user = userEvent.setup();
    const change = vi.fn();
    render(<DateField label="Expires on" min="tomorrow" value="" onChange={change} />);
    await user.click(screen.getByLabelText('Expires on'));
    expect(screen.queryByRole('button', { name: 'Today' })).not.toBeInTheDocument();
    expect(button('Dec 17, 2026')).toBeDisabled();
    fill('Exact date', '2026-12-17');
    expect(button('Done')).toBeDisabled();
    await user.click(button('Tomorrow'));
    await user.click(button('Done'));
    expect(change).toHaveBeenCalledExactlyOnceWith('2026-12-18');
  });
});
