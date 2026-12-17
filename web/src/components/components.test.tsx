import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { Button } from './Button';
import { TextArea, TextField } from './Field';
import { characterCount, lengthErrors, passwordTooShort, tooLong } from '../lib/forms';
import { CopyField } from './CopyField';
import { ConfirmDialog } from './Dialog';
import { Menu } from './Menu';
import { MemberName } from './MemberName';
import { creditedName } from './creditedName';
import { ScrollFooter } from './ScrollFooter';
import { ListCount, ListResults } from './Pagination';
import { StatusLabel } from './StatusLabel';
import { MemoryRouter } from 'react-router';

describe('Button', () => {
  it('prevents duplicate submission while loading', async () => {
    const onClick = vi.fn();
    render(
      <Button loading onClick={onClick}>
        Save
      </Button>,
    );
    const button = screen.getByRole('button', { name: 'Save' });
    expect(button).toBeDisabled();
    expect(button).toHaveAttribute('aria-busy', 'true');
    await userEvent.click(button);
    expect(onClick).not.toHaveBeenCalled();
  });
});

describe('ConfirmDialog', () => {
  it('names the consequence and confirms or cancels', async () => {
    const onConfirm = vi.fn();
    function Harness() {
      const [open, setOpen] = useState(true);
      return (
        <ConfirmDialog
          open={open}
          title="Revoke key?"
          confirmLabel="Revoke key"
          onConfirm={onConfirm}
          onCancel={() => setOpen(false)}
        >
          <p>Applications stop working.</p>
        </ConfirmDialog>
      );
    }
    const user = userEvent.setup();
    render(<Harness />);
    expect(screen.getByRole('dialog', { name: 'Revoke key?' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Revoke key' }));
    expect(onConfirm).toHaveBeenCalledTimes(1);
    await user.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
});

describe('ListCount', () => {
  it('names the filtered total, including zero and irregular plurals', () => {
    const { rerender } = render(<ListCount total={0} singular="entry" plural="entries" />);
    expect(screen.getByText('0 entries')).toBeVisible();
    rerender(<ListCount total={1} singular="entry" plural="entries" />);
    expect(screen.getByText('1 entry')).toBeVisible();
    rerender(<ListCount total={1280} singular="document" />);
    expect(screen.getByText('1,280 documents')).toBeVisible();
  });
});

describe('ListResults', () => {
  it('omits empty footers and only counts complete short lists', () => {
    const { rerender } = render(<ListResults count={0}>No results</ListResults>);
    expect(screen.queryByText('0 results')).not.toBeInTheDocument();
    rerender(<ListResults count={1}>Document</ListResults>);
    expect(screen.getByText('1 result')).toBeVisible();
    expect(screen.queryByLabelText('Per page')).not.toBeInTheDocument();
  });
});

describe('ScrollFooter', () => {
  const list = {
    hasNextPage: true,
    isFetchingNextPage: false,
    isFetchNextPageError: false,
    fetchNextPage: vi.fn(async () => {}),
  };
  it('waits for movement even when the first batch already fits the viewport', async () => {
    render(<ScrollFooter list={list} count={20} />);
    expect(list.fetchNextPage).not.toHaveBeenCalled();
    await userEvent.click(screen.getByRole('button', { name: 'Load more' }));
    expect(list.fetchNextPage).toHaveBeenCalledTimes(1);
  });
  it('keeps retry available after an interrupted request', async () => {
    const retry = vi.fn(async () => {});
    render(
      <ScrollFooter
        list={{ ...list, isFetchNextPageError: true, fetchNextPage: retry }}
        count={40}
      />,
    );
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(retry).toHaveBeenCalledTimes(1);
  });
  it('disables the continuation during a request', () => {
    render(<ScrollFooter list={{ ...list, isFetchingNextPage: true }} count={20} />);
    expect(screen.getByRole('button')).toBeDisabled();
  });
  it('indicates the end without offering further requests', () => {
    render(<ScrollFooter list={{ ...list, hasNextPage: false }} count={47} />);
    expect(screen.getByText('All 47 results loaded')).toBeVisible();
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });
});

describe('CopyField', () => {
  it('copies the value and confirms it', async () => {
    const user = userEvent.setup();
    const writeText = vi.spyOn(navigator.clipboard, 'writeText');
    render(<CopyField label="Invitation link" value="https://share.test/join#x" />);
    await user.click(screen.getByRole('button', { name: 'Copy invitation link' }));
    expect(writeText).toHaveBeenCalledWith('https://share.test/join#x');
    expect(await screen.findByText('Copied to the clipboard.')).toBeInTheDocument();
  });
});

describe('Menu', () => {
  it('opens with the keyboard, moves with arrows, and closes with Escape', async () => {
    const user = userEvent.setup();
    const onSelect = vi.fn();
    render(
      <MemoryRouter>
        <Menu
          label="Account menu"
          trigger="Me"
          items={[
            { key: 'a', label: 'API access', to: '/account/api-access' },
            { key: 'b', label: 'Sign out', onSelect },
          ]}
        />
      </MemoryRouter>,
    );
    const trigger = screen.getByRole('button', { name: 'Account menu' });
    trigger.focus();
    await user.keyboard('{Enter}');
    expect(screen.getByRole('menuitem', { name: 'API access' })).toHaveFocus();
    await user.keyboard('{ArrowDown}');
    expect(screen.getByRole('menuitem', { name: 'Sign out' })).toHaveFocus();
    await user.keyboard('{Escape}');
    expect(screen.queryByRole('menu')).not.toBeInTheDocument();
    expect(trigger).toHaveFocus();
  });
});

describe('StatusLabel', () => {
  it('uses text as well as color', () => {
    render(
      <>
        <StatusLabel change="added" />
        <StatusLabel change="changed" />
        <StatusLabel change="removed" />
      </>,
    );
    expect(screen.getByText('Added')).toBeInTheDocument();
    expect(screen.getByText('Changed')).toBeInTheDocument();
    expect(screen.getByText('Removed')).toBeInTheDocument();
  });
});

describe('character limits', () => {
  function Limited({ initial = '' }: { initial?: string }) {
    const [value, setValue] = useState(initial);
    return (
      <>
        <TextField
          id="limited-name"
          label="Name"
          limit={10}
          value={value}
          onChange={(event) => setValue(event.target.value)}
        />
        <TextArea id="limited-bio" label="Bio" limit={10} value={value} readOnly />
      </>
    );
  }

  it('counts characters as members see them', () => {
    expect(characterCount('e\u0301')).toBe(1);
    expect(characterCount('\u{1F3AC}\u{1F3AC}')).toBe(2);
    expect(characterCount('👩‍👩‍👧')).toBe(1);
    // A letter under 40 combining marks counts as its code points / 16, like the server, so a database backstop of
    // 16 code points per character can never refuse what the form allowed.
    expect(characterCount('e' + '\u0301'.repeat(40))).toBe(3);
    expect(characterCount('e' + '\u0301'.repeat(15))).toBe(1);
    expect(tooLong(' abc ', 3)).toBeNull();
    expect(tooLong('abcd', 3)).toBe('Use at most 3 characters. This text has 4.');
    expect(lengthErrors({ a: ['ab', 1], b: ['b', 1] })).toEqual({
      a: 'Use at most 1 characters. This text has 2.',
    });
  });

  it('counts a password minimum in characters like the server', () => {
    // Five emoji are ten UTF-16 units but five characters: too short. Ten accented letters are ten characters.
    expect(passwordTooShort('\u{1F3AC}'.repeat(5))).toBe(true);
    expect(passwordTooShort('e\u0301'.repeat(9))).toBe(true);
    expect(passwordTooShort('e\u0301'.repeat(10))).toBe(false);
  });

  it('never cuts pasted text and shows a counter near and past the limit', async () => {
    const user = userEvent.setup();
    render(<Limited />);
    const input = screen.getByLabelText('Name');
    expect(input).not.toHaveAttribute('maxLength');
    expect(screen.getByLabelText('Bio')).not.toHaveAttribute('maxLength');
    await user.click(input);
    await user.paste('1234567');
    expect(screen.queryByText(/of 10 characters/)).not.toBeInTheDocument();
    await user.paste('8');
    expect(input).toHaveAccessibleDescription('8 of 10 characters');
    await user.paste('9012345');
    expect(input).toHaveValue('123456789012345');
    expect(input).toHaveAccessibleDescription('15 of 10 characters. Remove 5 to save.');
  });
});

describe('MemberName', () => {
  it('credits the role next to the username when the server sends it', () => {
    render(
      <MemoryRouter>
        <MemberName member={{ username: 'carla', role: 'trusted_contributor' }} />
        <MemberName member={{ username: 'dana' }} />
      </MemoryRouter>,
    );
    expect(screen.getByText('carla').parentElement).toHaveTextContent('carlaTrusted Contributor');
    expect(screen.getByText('dana').parentElement).toHaveTextContent(/^dana$/);
    expect(creditedName({ username: 'carla', role: 'moderator' })).toBe('carla (Moderator)');
    expect(creditedName({ username: 'dana', role: null })).toBe('dana');
  });
});
