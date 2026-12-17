import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { FilterBar } from './FilterBar';

function setup() {
  const user = userEvent.setup();
  const onApply = vi.fn();
  const value = { actor: 'river', outcome: 'Success' };
  render(
    <FilterBar
      value={value}
      empty={{ actor: '', outcome: '' }}
      onApply={onApply}
      chips={[
        { key: 'actor', label: 'Actor: river', without: { ...value, actor: '' } },
        { key: 'outcome', label: 'Success', without: { ...value, outcome: '' } },
      ]}
    >
      {(draft, change) => (
        <>
          <input
            aria-label="Actor"
            value={draft.actor}
            onChange={(event) => change({ ...draft, actor: event.target.value })}
          />
          <input
            aria-label="Outcome"
            value={draft.outcome}
            onChange={(event) => change({ ...draft, outcome: event.target.value })}
          />
        </>
      )}
    </FilterBar>,
  );
  const open = async () => {
    await user.click(screen.getByRole('button', { name: /^Filters/ }));
    return within(screen.getByRole('dialog', { name: 'Filters' }));
  };
  return { user, open, onApply };
}

describe('FilterBar', () => {
  it('discards a cleared draft on Escape and a changed draft on backdrop click', async () => {
    const { user, open, onApply } = setup();
    const panel = await open();
    await user.click(panel.getByRole('button', { name: 'Clear' }));
    expect(panel.getByLabelText('Actor')).toHaveValue('');
    await user.keyboard('{Escape}');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    const reopened = await open();
    expect(reopened.getByLabelText('Actor')).toHaveValue('river');
    await user.type(reopened.getByLabelText('Actor'), 's');
    await user.click(screen.getByRole('dialog'));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(onApply).not.toHaveBeenCalled();
  });

  it('commits all fields together and lets a chip remove just one condition', async () => {
    const { user, open, onApply } = setup();
    const panel = await open();
    await user.clear(panel.getByLabelText('Actor'));
    await user.type(panel.getByLabelText('Actor'), 'sky');
    await user.clear(panel.getByLabelText('Outcome'));
    expect(onApply).not.toHaveBeenCalled();
    await user.click(panel.getByRole('button', { name: 'Apply filters' }));
    expect(onApply).toHaveBeenCalledExactlyOnceWith({ actor: 'sky', outcome: '' });
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Remove filter: Actor: river' }));
    expect(onApply).toHaveBeenLastCalledWith({ actor: '', outcome: 'Success' });
    await user.click(screen.getByRole('button', { name: 'Clear filters' }));
    expect(onApply).toHaveBeenLastCalledWith({ actor: '', outcome: '' });
  });
});
