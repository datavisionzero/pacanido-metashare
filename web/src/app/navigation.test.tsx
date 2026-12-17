import userEvent from '@testing-library/user-event';
import { screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { Role } from '../api';
import { bootstrap, emptyHome, json, mockFetch, renderApp, session } from '../test/utils';
import { canAdd, navigationFor } from './navigation';

function labels(role: Role) {
  return navigationFor(role).map((group) => ({
    group: group.id,
    items: group.items.map((item) => item.label),
  }));
}

describe('navigationFor', () => {
  it('gives Readers only the everyday destinations', () => {
    expect(labels('reader')).toEqual([
      { group: 'main', items: ['Home', 'Browse', 'Identify a video'] },
    ]);
    expect(canAdd('reader')).toBe(false);
  });

  it('adds My contributions and Add for Contributors and Trusted Contributors', () => {
    for (const role of ['contributor', 'trusted_contributor'] as const) {
      expect(labels(role)).toEqual([
        { group: 'main', items: ['Home', 'Browse', 'Identify a video', 'My contributions'] },
      ]);
      expect(canAdd(role)).toBe(true);
    }
  });

  it('adds a separate Review group for Moderators', () => {
    const groups = labels('moderator');
    expect(groups.map((group) => group.group)).toEqual(['main', 'review']);
    expect(groups[1]?.items).toContain('Submissions');
    expect(groups[1]?.items).toContain('Archived records');
  });

  it('adds a separate Administration group for Administrators', () => {
    const groups = labels('administrator');
    expect(groups.map((group) => group.group)).toEqual(['main', 'review', 'administration']);
    expect(groups[2]?.items).toContain('Invitations');
    expect(groups[2]?.items).toContain('Share settings');
    // Administration → Metadata Profile, as the vision names it.
    expect(groups[2]?.items).toContain('Metadata Profile');
    expect(groups[2]?.items).not.toContain('Catalog');
    const profile = navigationFor('administrator')[2]?.items.find(
      (item) => item.label === 'Metadata Profile',
    );
    expect(profile?.to).toBe('/admin/metadata-profile');
  });
});

function renderShell(role: Role, path = '/') {
  mockFetch({
    'GET /api/web/bootstrap': json(200, bootstrap({ session: session(role) })),
    'GET /api/web/home': json(200, emptyHome()),
  });
  return renderApp(path);
}

describe('app shell', () => {
  it('shows a Reader no Add action, no Review, and no Administration', async () => {
    renderShell('reader');
    const nav = await screen.findByRole('navigation', { name: 'Main' });
    expect(within(nav).getByRole('link', { name: 'Home' })).toHaveAttribute('aria-current', 'page');
    expect(within(nav).queryByRole('link', { name: 'My contributions' })).not.toBeInTheDocument();
    expect(within(nav).queryByRole('button', { name: 'Review' })).not.toBeInTheDocument();
    expect(within(nav).queryByRole('button', { name: 'Administration' })).not.toBeInTheDocument();
    expect(within(nav).getByRole('link', { name: 'Help & community rules' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Add' })).not.toBeInTheDocument();
  });

  it('shows a Contributor the Add action and My contributions', async () => {
    renderShell('contributor');
    const nav = await screen.findByRole('navigation', { name: 'Main' });
    expect(within(nav).getByRole('link', { name: 'My contributions' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Add' })).toHaveAttribute('href', '/add');
  });

  it('shows an Administrator both groups', async () => {
    renderShell('administrator');
    const nav = await screen.findByRole('navigation', { name: 'Main' });
    expect(within(nav).getByRole('button', { name: 'Review' })).toBeInTheDocument();
    expect(within(nav).getByRole('button', { name: 'Administration' })).toBeInTheDocument();
    await userEvent.click(within(nav).getByRole('button', { name: 'Administration' }));
    expect(within(nav).queryByRole('link', { name: 'Browse' })).not.toBeInTheDocument();
    expect(within(nav).getByRole('link', { name: 'Invitations' })).toBeInTheDocument();
  });

  it('shows a permission restriction when a Reader opens an administration link', async () => {
    renderShell('reader', '/admin/invitations');
    expect(
      await screen.findByRole('heading', { name: 'You do not have access to this page' }),
    ).toBeInTheDocument();
  });

  it('opens Identify a video with the file chooser for every member', async () => {
    renderShell('reader', '/identify');
    expect(
      await screen.findByRole('heading', { name: 'Identify a video', level: 1 }),
    ).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Choose a video file' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Not available yet' })).not.toBeInTheDocument();
  });

  it('shows the share name, the notification bell, and the account menu', async () => {
    renderShell('reader');
    const header = await screen.findByRole('banner');
    expect(within(header).getByRole('link', { name: 'Notifications' })).toBeInTheDocument();
    expect(within(header).getByRole('button', { name: 'Account menu' })).toBeInTheDocument();
    expect(within(header).queryByRole('search')).not.toBeInTheDocument();
    expect(screen.getByRole('search')).toBeVisible();
    expect(screen.getAllByText('Test Share').length).toBeGreaterThan(0);
  });
});
