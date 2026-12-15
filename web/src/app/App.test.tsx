import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { bootstrap, json, mockFetch, renderApp, session, testLocation } from '../test/utils';

describe('boot', () => {
  it('opens the setup wizard while setup is pending', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(
        200,
        bootstrap({ setup: 'pending', share: { ...bootstrap().share, name: null } }),
      ),
    });
    renderApp('/browse');
    expect(await screen.findByRole('heading', { name: 'Set up Metashare' })).toBeInTheDocument();
    // The redirect lands after the wizard's heading can already be found, so wait for the location.
    await waitFor(() => expect(testLocation().pathname).toBe('/setup'));
  });

  it('shows only the sign-in form when signed out in invitation mode', async () => {
    mockFetch({ 'GET /api/web/bootstrap': json(200, bootstrap()) });
    renderApp('/');
    expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
    expect(screen.getByText('Test Share')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Create an account' })).not.toBeInTheDocument();
  });

  it('offers registration when registration is open', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(
        200,
        bootstrap({ share: { ...bootstrap().share, registration: 'open' } }),
      ),
    });
    renderApp('/');
    expect(await screen.findByRole('link', { name: 'Create an account' })).toBeInTheDocument();
  });

  it('returns to the requested page after sign-in', async () => {
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap()),
      'POST /api/web/session': json(200, session('reader')),
      'GET /api/web/account/api-keys': json(200, {
        apiBaseUrl: 'https://share.test/api/',
        items: [],
      }),
    });
    const user = userEvent.setup();
    renderApp('/account/api-access');

    await user.type(await screen.findByLabelText('Username'), 'tester');
    await user.type(screen.getByLabelText('Password'), 'correct horse');
    await user.click(screen.getByRole('button', { name: 'Sign in' }));

    expect(
      await screen.findByRole('heading', { name: 'API access', level: 1 }),
    ).toBeInTheDocument();
    await waitFor(() => expect(testLocation().pathname).toBe('/account/api-access'));
    const signIn = calls.find((call) => call.method === 'POST');
    expect(signIn?.body).toEqual({ username: 'tester', password: 'correct horse' });

    // The new session's forgery token is used for the next unsafe request.
    expect(await screen.findByText('No API keys yet')).toBeInTheDocument();
  });

  it('explains invalid credentials', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap()),
      'POST /api/web/session': json(401, { code: 'invalid_credentials', message: 'Invalid.' }),
    });
    const user = userEvent.setup();
    renderApp('/');
    await user.type(await screen.findByLabelText('Username'), 'tester');
    await user.type(screen.getByLabelText('Password'), 'wrong');
    await user.click(screen.getByRole('button', { name: 'Sign in' }));
    expect(await screen.findByText('The username or password is incorrect.')).toBeInTheDocument();
    expect(screen.getByLabelText('Password')).toHaveValue('');
  });

  it('explains throttling with the wait from Retry-After', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap()),
      'POST /api/web/session': json(
        429,
        { code: 'too_many_attempts', message: 'Too many attempts.' },
        { 'Retry-After': '120' },
      ),
    });
    const user = userEvent.setup();
    renderApp('/');
    await user.type(await screen.findByLabelText('Username'), 'tester');
    await user.type(screen.getByLabelText('Password'), 'x');
    await user.click(screen.getByRole('button', { name: 'Sign in' }));
    expect(
      await screen.findByText('Too many sign-in attempts. Try again in 2 minutes.'),
    ).toBeInTheDocument();
  });

  it('signs out from the account menu and shows the sign-in page', async () => {
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap({ session: session('contributor') })),
      'DELETE /api/web/session': json(204),
    });
    const user = userEvent.setup();
    renderApp('/');
    await user.click(await screen.findByRole('button', { name: 'Account menu' }));
    await user.click(screen.getByRole('menuitem', { name: 'Sign out' }));
    expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
    expect(await screen.findByText('You are signed out.')).toBeInTheDocument();
    expect(calls.find((call) => call.method === 'DELETE')?.headers['x-metashare-csrf']).toBe(
      'csrf-test-token',
    );
  });

  it('shows a service failure with a retry when bootstrap fails', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(503, {
        code: 'unavailable',
        message: 'Down for maintenance.',
      }),
    });
    renderApp('/');
    expect(
      await screen.findByRole('heading', { name: 'This could not be loaded' }),
    ).toBeInTheDocument();
    expect(screen.getByText('Down for maintenance.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Try again' })).toBeInTheDocument();
  });
});
