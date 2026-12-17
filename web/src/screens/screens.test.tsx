import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import {
  bootstrap,
  emptyHome,
  json,
  mockFetch,
  renderApp,
  session,
  testLocation,
} from '../test/utils';

describe('setup wizard', () => {
  const pending = bootstrap({ setup: 'pending', share: { ...bootstrap().share, name: null } });

  async function fillDetails(user: ReturnType<typeof userEvent.setup>) {
    await user.type(await screen.findByLabelText('Setup code'), 'code-1');
    await user.type(screen.getByLabelText('Share name'), 'Our Share');
    await user.type(screen.getByLabelText('Username'), 'admin');
    await user.type(screen.getByLabelText('Password'), 'a long password');
    await user.type(screen.getByLabelText('Confirm password'), 'a long password');
  }

  async function skipOptionalSteps(user: ReturnType<typeof userEvent.setup>) {
    for (const next of [
      'Email',
      'Catalog and moderation',
      'API limits and audit log',
      'Review the defaults',
    ]) {
      await user.click(await screen.findByRole('button', { name: 'Skip and use defaults' }));
      await screen.findByRole('heading', { name: next });
    }
  }

  async function continueTo(user: ReturnType<typeof userEvent.setup>, heading: string) {
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    expect(await screen.findByRole('heading', { name: heading })).toBeInTheDocument();
  }

  it('checks required fields and matching passwords before continuing', async () => {
    mockFetch({ 'GET /api/web/bootstrap': json(200, pending) });
    const user = userEvent.setup();
    renderApp('/setup');
    await user.type(await screen.findByLabelText('Password'), 'one');
    await user.type(screen.getByLabelText('Confirm password'), 'two');
    await user.click(screen.getByRole('button', { name: 'Continue' }));

    const summary = await screen.findByRole('alert');
    expect(
      within(summary).getByRole('link', { name: 'The passwords do not match.' }),
    ).toBeInTheDocument();
    expect(screen.getByLabelText('Setup code')).toHaveAttribute('aria-invalid', 'true');
    expect(screen.getByLabelText('Confirm password')).toHaveAccessibleDescription(
      'The passwords do not match.',
    );
  });

  it('shows the defaults, then places server field errors beside the fields', async () => {
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(200, pending),
      'POST /api/web/setup': json(422, {
        code: 'validation_failed',
        message: 'Check the fields.',
        fields: [
          {
            field: 'administrator.username',
            code: 'invalid',
            message: 'Use letters and numbers only.',
          },
        ],
      }),
    });
    const user = userEvent.setup();
    renderApp('/setup');
    await fillDetails(user);
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    await skipOptionalSteps(user);

    expect(await screen.findByRole('heading', { name: 'Review the defaults' })).toBeInTheDocument();
    expect(screen.getByText(/Invitation only/)).toBeInTheDocument();
    expect(screen.getByText(/No email server \(SMTP\) is needed/)).toBeInTheDocument();
    expect(
      screen.getByText(
        'On when the operator configured object storage and its connection test passes, otherwise off until storage is connected.',
      ),
    ).toBeInTheDocument();
    expect(screen.getByText('Standard.')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Finish setup' }));

    const username = await screen.findByLabelText('Username');
    expect(username).toHaveAttribute('aria-invalid', 'true');
    expect(username).toHaveAccessibleDescription('Use letters and numbers only.');
    const post = calls.find((call) => call.method === 'POST');
    expect(post?.body).toEqual({
      setupCode: 'code-1',
      shareName: 'Our Share',
      administrator: { username: 'admin', password: 'a long password' },
    });
    expect(post?.headers['x-metashare-csrf']).toBeUndefined();
  });

  it('explains next steps after completion', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(200, pending),
      'POST /api/web/setup': json(201, {}),
    });
    const user = userEvent.setup();
    renderApp('/setup');
    await fillDetails(user);
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    await skipOptionalSteps(user);
    await user.click(await screen.findByRole('button', { name: 'Finish setup' }));

    expect(await screen.findByRole('heading', { name: 'Setup complete' })).toBeInTheDocument();
    expect(screen.getByText('Invite members', { exact: false })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Sign in' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Customize the metadata profile' })).toHaveAttribute(
      'href',
      '/admin/metadata-profile',
    );
  });

  it('offers moderation rules and daily API limits, checks them, and returns to the step the server names', async () => {
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(200, pending),
      'POST /api/web/setup': json(422, {
        code: 'validation_failed',
        message: 'Check the fields.',
        fields: [
          {
            field: 'settings.dailyApiLimits.moderator',
            code: 'out_of_range',
            message: 'Choose 0 to 10,000,000 requests per day.',
          },
        ],
      }),
    });
    const user = userEvent.setup();
    renderApp('/setup');
    await fillDetails(user);
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    await user.click(await screen.findByRole('button', { name: 'Skip and use defaults' }));
    await user.click(await screen.findByRole('button', { name: 'Skip and use defaults' }));

    expect(
      await screen.findByRole('heading', { name: 'Catalog and moderation' }),
    ).toBeInTheDocument();
    expect(screen.getByText('Step 4 of 6 · Optional')).toBeInTheDocument();
    expect(screen.getByLabelText('Allow direct publication for trusted roles')).toBeChecked();
    await user.click(screen.getByRole('radio', { name: 'Off' }));
    await user.clear(screen.getByLabelText('Confirmations before a match is exact'));
    await user.type(screen.getByLabelText('Confirmations before a match is exact'), '2');
    await user.click(screen.getByLabelText('Allow direct publication for trusted roles'));
    await user.click(
      screen.getByLabelText('Approve submissions automatically when no reviewer decides'),
    );
    await user.clear(screen.getByLabelText('Hours before automatic approval'));
    await user.type(screen.getByLabelText('Hours before automatic approval'), '72');
    await user.clear(screen.getByLabelText('Correction reminder after'));
    await user.type(screen.getByLabelText('Correction reminder after'), '60');
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    expect(screen.getByLabelText('Correction reminder after')).toHaveAccessibleDescription(
      expect.stringMatching(/must come before the submission closes/) as string,
    );
    await user.clear(screen.getByLabelText('Correction reminder after'));
    await user.type(screen.getByLabelText('Correction reminder after'), '12');
    await continueTo(user, 'API limits and audit log');

    await user.clear(screen.getByLabelText('Readers'));
    await user.type(screen.getByLabelText('Readers'), '1000');
    await user.clear(screen.getByLabelText('Keep audit log entries for'));
    await user.type(screen.getByLabelText('Keep audit log entries for'), '0');
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    expect(screen.getByLabelText('Keep audit log entries for')).toHaveAccessibleDescription(
      expect.stringMatching(/Choose 1 to 3,650 days/) as string,
    );
    await user.clear(screen.getByLabelText('Keep audit log entries for'));
    await user.type(screen.getByLabelText('Keep audit log entries for'), '30');
    await continueTo(user, 'Review the defaults');
    expect(screen.getByText(/Entries are kept for 30 days/)).toBeInTheDocument();
    expect(screen.getByText(/Off\. You can turn it on later/)).toBeInTheDocument();
    expect(screen.getByText(/after 2 independent confirmations/)).toBeInTheDocument();
    expect(
      screen.getByText('Every edit waits for another Moderator or Administrator.'),
    ).toBeInTheDocument();
    expect(screen.getByText(/Readers: 1,000/)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Finish setup' }));

    expect(
      await screen.findByRole('heading', { name: 'API limits and audit log' }),
    ).toBeInTheDocument();
    expect(screen.getByLabelText('Moderators')).toHaveAccessibleDescription(
      'Choose 0 to 10,000,000 requests per day.',
    );
    const post = calls.find((call) => call.method === 'POST');
    expect((post?.body as { settings: object }).settings).toEqual({
      artworkEnabled: false,
      minimumConfirmations: 2,
      directPublication: false,
      automaticApprovalEnabled: true,
      automaticApprovalHours: 72,
      correctionReminderHours: 12,
      dailyApiLimits: { reader: 1000 },
      auditRetentionDays: 30,
    });
  });

  it('sends only changed options, shows the confirmation recommendation, and the server warnings', async () => {
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(200, pending),
      'POST /api/web/setup': json(201, {
        warnings: [
          {
            code: 'minimum_confirmations_recommended',
            message: 'Consider requiring at least 1 independent confirmation.',
            keys: ['matches.minimum_confirmations'],
          },
        ],
      }),
    });
    const user = userEvent.setup();
    renderApp('/setup');
    await fillDetails(user);
    await user.click(screen.getByRole('button', { name: 'Continue' }));

    expect(await screen.findByRole('heading', { name: 'Registration' })).toBeInTheDocument();
    expect(screen.getByText('Step 2 of 6 · Optional')).toBeInTheDocument();
    expect(screen.queryByText('Recommendation')).not.toBeInTheDocument();
    await user.click(screen.getByRole('radio', { name: /Open registration/ }));
    expect(screen.getByText('Recommendation')).toBeInTheDocument();
    expect(screen.getByLabelText('Invitations are valid for')).toHaveValue(7);
    await user.clear(screen.getByLabelText('Invitations are valid for'));
    await user.type(screen.getByLabelText('Invitations are valid for'), '91');
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    expect(screen.getByLabelText('Invitations are valid for')).toHaveAccessibleDescription(
      expect.stringMatching(/Choose 1 to 90 days/) as string,
    );
    await user.clear(screen.getByLabelText('Invitations are valid for'));
    await user.type(screen.getByLabelText('Invitations are valid for'), '14');
    await user.click(screen.getByRole('button', { name: 'Continue' }));

    expect(await screen.findByRole('heading', { name: 'Email' })).toBeInTheDocument();
    await continueTo(user, 'Catalog and moderation');
    await continueTo(user, 'API limits and audit log');
    await continueTo(user, 'Review the defaults');
    expect(screen.getByText(/Open registration\. New members join as Reader/)).toBeInTheDocument();
    expect(screen.getByText(/Invitations are valid for 14 days/)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Finish setup' }));

    expect(await screen.findByRole('heading', { name: 'Setup complete' })).toBeInTheDocument();
    expect(
      screen.getByText('Consider requiring at least 1 independent confirmation.'),
    ).toBeInTheDocument();
    expect(screen.getByText('Welcome members', { exact: false })).toBeInTheDocument();
    const post = calls.find((call) => call.method === 'POST');
    expect(post?.body).toMatchObject({
      settings: { registration: 'open', invitationValidityDays: 14 },
    });
    expect((post?.body as { settings: object }).settings).not.toHaveProperty('smtp');
  });

  it('requires an email server and an Administrator address for required email', async () => {
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(200, pending),
      'POST /api/web/setup': json(422, {
        code: 'validation_failed',
        message: 'Check the fields.',
        fields: [
          {
            field: 'settings.smtp',
            code: 'email_delivery_failed',
            message: 'The test message could not be delivered.',
          },
        ],
      }),
    });
    const user = userEvent.setup();
    renderApp('/setup');
    await fillDetails(user);
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    await user.click(await screen.findByRole('button', { name: 'Skip and use defaults' }));
    await user.click(await screen.findByRole('radio', { name: /Required and verified/ }));
    await user.click(screen.getByRole('button', { name: 'Continue' }));

    expect(screen.getByLabelText('Server')).toHaveAccessibleDescription('Enter the SMTP server.');
    expect(screen.getAllByText(/Required and verified needs your own email address/).length).toBe(
      2,
    );

    await user.click(screen.getByRole('button', { name: 'Back' }));
    await user.click(await screen.findByRole('button', { name: 'Back' }));
    await user.type(await screen.findByLabelText(/^Email/), 'admin@example.org');
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    await user.click(await screen.findByRole('button', { name: 'Continue' }));
    await user.type(await screen.findByLabelText('Server'), 'smtp.example.org');
    await user.type(screen.getByLabelText('Sender address'), 'share@example.org');
    await user.type(screen.getByLabelText(/^Password/), 'smtp-secret');
    await continueTo(user, 'Catalog and moderation');
    await continueTo(user, 'API limits and audit log');
    await continueTo(user, 'Review the defaults');
    await user.click(screen.getByRole('button', { name: 'Finish setup' }));

    expect(await screen.findByText('The test message could not be delivered.')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Email' })).toBeInTheDocument();
    const post = calls.find((call) => call.method === 'POST');
    expect(post?.body).toMatchObject({
      administrator: { email: 'admin@example.org' },
      settings: {
        emailPolicy: 'required',
        smtp: {
          host: 'smtp.example.org',
          port: 587,
          security: 'start_tls',
          password: 'smtp-secret',
          senderAddress: 'share@example.org',
        },
      },
    });
  });
});

describe('join page', () => {
  it('reads the token from the fragment, removes it, and shows the assigned role', async () => {
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap()),
      'POST /api/web/invitations/inspect': json(200, {
        role: 'contributor',
        expiresAt: '2030-01-01T00:00:00Z',
        emailRestricted: false,
      }),
    });
    renderApp('/join#secret-token');

    expect(await screen.findByText('Contributor')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Join Test Share' })).toBeInTheDocument();
    expect(screen.getByLabelText(/Email/)).toBeInTheDocument();
    // The location probe reports after its effect runs, which can trail the render under load.
    await waitFor(() => expect(testLocation().hash).toBe(''));
    const inspect = calls.find((call) => call.path === '/api/web/invitations/inspect');
    expect(inspect?.body).toEqual({ token: 'secret-token' });
  });

  it('hides the email field when the share does not collect email', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(
        200,
        bootstrap({ share: { ...bootstrap().share, emailPolicy: 'disabled' } }),
      ),
      'POST /api/web/invitations/inspect': json(200, {
        role: 'reader',
        expiresAt: '2030-01-01T00:00:00Z',
        emailRestricted: false,
      }),
    });
    renderApp('/join#t');
    expect(await screen.findByText('Reader')).toBeInTheDocument();
    expect(screen.queryByLabelText(/Email/)).not.toBeInTheDocument();
  });

  it('registers with the token and opens the shell', async () => {
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap()),
      'POST /api/web/invitations/inspect': json(200, {
        role: 'reader',
        expiresAt: '2030-01-01T00:00:00Z',
        emailRestricted: false,
      }),
      'POST /api/web/registration': json(201, session('reader', { username: 'newbie' })),
      'GET /api/web/home': json(200, emptyHome()),
    });
    const user = userEvent.setup();
    renderApp('/join#tok');
    await user.type(await screen.findByLabelText('Username'), 'newbie');
    await user.type(screen.getByLabelText('Password'), 'a long password');
    await user.type(screen.getByLabelText('Confirm password'), 'a long password');
    await user.click(screen.getByRole('button', { name: 'Create account' }));

    expect(
      await screen.findByRole('heading', { name: 'Welcome to Test Share' }),
    ).toBeInTheDocument();
    const registration = calls.find((call) => call.path === '/api/web/registration');
    expect(registration?.body).toEqual({
      invitationToken: 'tok',
      username: 'newbie',
      password: 'a long password',
    });
  });

  it('shows one clear message for an unavailable invitation', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap()),
      'POST /api/web/invitations/inspect': json(404, {
        code: 'invitation_unavailable',
        message: 'Unavailable.',
      }),
    });
    renderApp('/join#expired');
    expect(
      await screen.findByRole('heading', { name: 'This invitation is not available' }),
    ).toBeInTheDocument();
  });

  it('shows the same message without a token in invitation-only mode', async () => {
    mockFetch({ 'GET /api/web/bootstrap': json(200, bootstrap()) });
    renderApp('/join');
    expect(
      await screen.findByRole('heading', { name: 'This invitation is not available' }),
    ).toBeInTheDocument();
  });
});

describe('home', () => {
  function renderHome(role: Parameters<typeof session>[0]) {
    mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap({ session: session(role) })),
      'GET /api/web/home': json(200, emptyHome()),
    });
    return renderApp('/');
  }

  it('explains the empty share to a Reader without contribution actions', async () => {
    renderHome('reader');
    expect(
      await screen.findByRole('heading', { name: 'Welcome to Test Share' }),
    ).toBeInTheDocument();
    expect(screen.getByText(/No videos are published yet/)).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Add the first video' })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Invite members' })).not.toBeInTheDocument();
  });

  it('offers a Contributor the first video', async () => {
    renderHome('contributor');
    expect(await screen.findByRole('link', { name: 'Add the first video' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Invite members' })).not.toBeInTheDocument();
  });

  it('offers an Administrator an invitation shortcut', async () => {
    renderHome('administrator');
    expect(await screen.findByRole('link', { name: 'Invite members' })).toHaveAttribute(
      'href',
      '/admin/invitations',
    );
  });
});

describe('API access', () => {
  const activeKey = {
    id: 'k1',
    name: 'Living room library',
    permissions: ['read'],
    createdAt: '2026-12-01T10:00:00Z',
    lastUsedAt: null,
    expiresAt: null,
    status: 'active',
  };

  it('creates a key with only Read preselected and shows the secret once', async () => {
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap({ session: session('reader') })),
      'GET /api/web/account/api-keys': json(200, {
        apiBaseUrl: 'https://share.test/api/',
        items: [],
      }),
      'POST /api/web/account/api-keys': json(201, { key: activeKey, secret: 'mshr_k1_s3cr3t' }),
    });
    const user = userEvent.setup();
    renderApp('/account/api-access');

    expect(await screen.findByDisplayValue('https://share.test/api/')).toBeInTheDocument();
    expect(
      screen.getByText(/Metadata sources → Add source → Connect an API source/),
    ).toBeInTheDocument();

    await user.click(await screen.findByRole('button', { name: 'Create key' }));
    const dialog = await screen.findByRole('dialog', { name: 'Create an API key' });
    // Only Read is selected by default; members choose every other permission explicitly.
    expect(within(dialog).getByRole('checkbox', { name: 'Read' })).toBeChecked();
    expect(within(dialog).getByRole('checkbox', { name: 'Confirm' })).not.toBeChecked();
    // Readers cannot contribute, so those permissions are not offered.
    expect(within(dialog).queryByRole('checkbox', { name: 'Contribute' })).not.toBeInTheDocument();

    // A pasted name past the limit is kept whole and refused visibly, never cut.
    const longName = 'x'.repeat(120);
    await user.click(within(dialog).getByLabelText('Name'));
    await user.paste(longName);
    expect(within(dialog).getByLabelText('Name')).toHaveValue(longName);
    expect(
      within(dialog).getByText(/120 of 100 characters\. Remove 20 to save\./),
    ).toBeInTheDocument();
    // A key without any permission is refused too.
    await user.click(within(dialog).getByRole('checkbox', { name: 'Read' }));
    await user.click(within(dialog).getByRole('button', { name: 'Create key' }));
    expect(within(dialog).getByText('Choose at least one permission.')).toBeInTheDocument();
    expect(within(dialog).getByLabelText('Name')).toHaveAccessibleDescription(
      expect.stringMatching(/Use at most 100 characters\. This text has 120\./) as string,
    );
    expect(calls.some((call) => call.method === 'POST')).toBe(false);

    await user.clear(within(dialog).getByLabelText('Name'));
    await user.type(within(dialog).getByLabelText('Name'), 'Living room library');
    await user.click(within(dialog).getByRole('checkbox', { name: 'Read' }));
    await user.click(within(dialog).getByRole('button', { name: 'Create key' }));

    const secretDialog = await screen.findByRole('dialog', { name: 'Copy your new key' });
    expect(within(secretDialog).getByDisplayValue('mshr_k1_s3cr3t')).toBeInTheDocument();
    expect(within(secretDialog).getByText('This secret is shown only once')).toBeInTheDocument();
    const post = calls.find((call) => call.method === 'POST');
    expect(post?.body).toEqual({ name: 'Living room library', permissions: ['read'] });
    expect(post?.headers['x-metashare-csrf']).toBe('csrf-test-token');

    await user.click(within(secretDialog).getByRole('button', { name: 'Done' }));
    await waitFor(() =>
      expect(screen.queryByDisplayValue('mshr_k1_s3cr3t')).not.toBeInTheDocument(),
    );
  });

  it('revokes a key after confirmation', async () => {
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap({ session: session('reader') })),
      'GET /api/web/account/api-keys': json(200, { apiBaseUrl: '/api/', items: [activeKey] }),
      'DELETE /api/web/account/api-keys/k1': json(204),
    });
    const user = userEvent.setup();
    renderApp('/account/api-access');

    await user.click(await screen.findByRole('button', { name: 'Revoke Living room library' }));
    const dialog = await screen.findByRole('dialog', { name: 'Revoke Living room library?' });
    expect(within(dialog).getByText(/stop working immediately/)).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Revoke key' }));

    expect(await screen.findByText('Living room library was revoked.')).toBeInTheDocument();
    expect(calls.some((call) => call.method === 'DELETE')).toBe(true);
  });
});

describe('invitations', () => {
  it('creates an invitation and shows the link once', async () => {
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap({ session: session('administrator') })),
      'GET /api/web/admin/invitations': json(200, { items: [] }),
      'POST /api/web/admin/invitations': json(201, {
        id: 'i1',
        role: 'contributor',
        expiresAt: '2030-01-08T00:00:00Z',
        link: 'https://share.test/join#abc',
      }),
    });
    const user = userEvent.setup();
    renderApp('/admin/invitations');

    expect(await screen.findByText('No invitations yet')).toBeInTheDocument();
    expect(screen.queryByLabelText('Valid for (days)')).not.toBeInTheDocument();
    const trigger = screen.getByRole('button', { name: 'Create invitation' });
    await user.click(trigger);
    const panel = screen.getByRole('dialog', { name: 'Create invitation' });
    expect(screen.getByLabelText('Valid for (days)')).toHaveValue(7);
    await user.click(screen.getByRole('radio', { name: 'Contributor' }));
    await user.click(within(panel).getByRole('button', { name: 'Create invitation' }));

    expect(await screen.findByDisplayValue('https://share.test/join#abc')).toBeInTheDocument();
    const post = calls.find((call) => call.method === 'POST');
    expect(post?.body).toEqual({ role: 'contributor', validDays: 7 });
    await user.keyboard('{Escape}');
    await user.click(screen.getByRole('button', { name: 'Done' }));
    expect(screen.queryByLabelText('Invitation link')).not.toBeInTheDocument();
    expect(trigger).toHaveFocus();
    await user.click(trigger);
    expect(screen.getByRole('radio', { name: 'Reader' })).toBeChecked();
    expect(screen.queryByLabelText('Invitation link')).not.toBeInTheDocument();
  });
});
