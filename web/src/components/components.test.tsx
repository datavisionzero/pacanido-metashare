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
import { ListCount, ListResults, Pagination } from './Pagination';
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
  const paging = {
    page: 1,
    pageSize: 50,
    hasNext: false,
    onPageChange: vi.fn(),
    onPageSizeChange: vi.fn(),
  };

  it('omits empty footers and only counts complete short lists', () => {
    const { rerender } = render(<ListResults count={0}>No results</ListResults>);
    expect(screen.queryByText('0 results')).not.toBeInTheDocument();
    rerender(<ListResults count={1}>Document</ListResults>);
    expect(screen.getByText('1 result')).toBeVisible();
    rerender(
      <ListResults count={25} paging={paging}>
        Entries
      </ListResults>,
    );
    expect(screen.getByText('25 results')).toBeVisible();
    expect(screen.queryByLabelText('Per page')).not.toBeInTheDocument();
  });

  it('keeps the size selector when a smaller page is possible', () => {
    render(
      <ListResults count={26} paging={paging}>
        Entries
      </ListResults>,
    );
    expect(screen.getByText('1–26 of 26')).toBeVisible();
    expect(screen.getByLabelText('Per page')).toHaveValue('50');
    expect(screen.getByRole('button', { name: 'Next page' })).toBeDisabled();
  });

  it('shows the full filtered total alongside the current range', () => {
    render(
      <ListResults count={38} paging={{ ...paging, total: 238, page: 5 }}>
        Entries
      </ListResults>,
    );
    expect(screen.getByText('201–238 of 238')).toBeVisible();
  });

  it('keeps navigation on a short final cursor page without inventing a total', () => {
    render(
      <ListResults count={3} paging={{ ...paging, page: 2 }}>
        Entries
      </ListResults>,
    );
    expect(screen.getByText('51–53')).toBeVisible();
    expect(screen.getByRole('button', { name: 'Previous page' })).toBeEnabled();
    expect(screen.getByRole('button', { name: 'Next page' })).toBeDisabled();
  });
});

describe('Pagination', () => {
  it('shows the range and total and offers 25, 50, and 100 per page', async () => {
    const onPageChange = vi.fn();
    const onPageSizeChange = vi.fn();
    render(
      <Pagination
        total={230}
        page={2}
        pageSize={50}
        onPageChange={onPageChange}
        onPageSizeChange={onPageSizeChange}
      />,
    );
    expect(screen.getByText('51–100 of 230')).toBeInTheDocument();
    const select = screen.getByLabelText('Per page');
    expect(Array.from((select as HTMLSelectElement).options).map((option) => option.value)).toEqual(
      ['25', '50', '100'],
    );
    await userEvent.selectOptions(select, '100');
    expect(onPageSizeChange).toHaveBeenCalledWith(100);
    await userEvent.click(screen.getByRole('button', { name: 'Next page' }));
    expect(onPageChange).toHaveBeenCalledWith(3);
  });

  it('disables previous on the first page', () => {
    render(
      <Pagination
        total={10}
        page={1}
        pageSize={25}
        onPageChange={vi.fn()}
        onPageSizeChange={vi.fn()}
      />,
    );
    expect(screen.getByText('1–10 of 10')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Previous page' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Next page' })).toBeDisabled();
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
