import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import type { AccessState, Account, Landing, Settings } from '../api';
import {
  bootstrap,
  emptyHome,
  json,
  mockFetch,
  renderApp,
  session,
  testLocation,
} from '../test/utils';

const rules = { kind: 'community_rules' as const, title: 'Community rules', revision: 2 };

function landing(overrides: Partial<Landing> = {}): Landing {
  return { documents: [], registrationDocuments: [], ...overrides };
}

function signedIn(role: 'reader' | 'contributor' | 'administrator', access: Partial<AccessState>) {
  return bootstrap({
    session: session(role),
    access: {
      restriction: 'none',
      emailVerificationRequired: false,
      pendingAcknowledgments: [],
      ...access,
    },
  });
}

const rulesDocument = {
  ...rules,
  publishedAt: '2026-01-01T00:00:00Z',
  requiredForRegistration: true,
  body: '# Be kind\n\nTreat everyone with respect.',
};

describe('landing page', () => {
  it('shows the description, documents, counts, and the registration link in open mode', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(
        200,
        bootstrap({
          share: { ...bootstrap().share, registration: 'open' },
          landing: landing({
            description: 'A community for **careful** cataloguers.',
            documents: [rules],
            counts: { videos: 1200, members: 15 },
          }),
        }),
      ),
    });
    renderApp('/');

    expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
    expect(screen.getByText('careful').tagName).toBe('STRONG');
    const totals = screen.getByRole('list', { name: 'Catalog totals' });
    expect(within(totals).getByText(/1,200/)).toBeInTheDocument();
    expect(within(totals).queryByText(/Studios/)).not.toBeInTheDocument();
    const documents = screen.getByRole('navigation', { name: 'Community documents' });
    expect(within(documents).getByRole('link', { name: /Community rules/ })).toHaveAttribute(
      'href',
      '/help/documents/community_rules',
    );
    expect(screen.getByRole('link', { name: 'Create an account' })).toBeInTheDocument();
  });

  it('offers no registration link when joining needs an invitation', async () => {
    mockFetch({ 'GET /api/web/bootstrap': json(200, bootstrap({ landing: landing() })) });
    renderApp('/');

    expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Create an account' })).not.toBeInTheDocument();
  });
});

describe('open registration with required documents', () => {
  it('asks to accept each required document and sends the accepted revisions', async () => {
    const open = bootstrap({
      share: { ...bootstrap().share, registration: 'open' },
      landing: landing({ registrationDocuments: [rules] }),
    });
    let signedUp = false;
    const calls = mockFetch({
      'GET /api/web/bootstrap': () => json(200, signedUp ? signedIn('reader', {}) : open),
      'GET /api/web/documents/community_rules': json(200, rulesDocument),
      'POST /api/web/registration': () => {
        signedUp = true;
        return json(201, session('reader'));
      },
      'GET /api/web/home': json(200, emptyHome()),
    });
    const user = userEvent.setup();
    renderApp('/join');
    await user.type(await screen.findByLabelText('Username'), 'newbie');
    await user.type(screen.getByLabelText('Password'), 'a long password');
    await user.type(screen.getByLabelText('Confirm password'), 'a long password');
    await user.click(screen.getByRole('button', { name: 'Create account' }));

    const checkbox = screen.getByRole('checkbox', {
      name: 'I have read and accept the Community rules',
    });
    expect(checkbox).toHaveAccessibleDescription(/Read and accept the Community rules to join\./);
    expect(calls.some((call) => call.path === '/api/web/registration')).toBe(false);

    await user.click(screen.getByRole('button', { name: /Read/ }));
    const dialog = await screen.findByRole('dialog');
    expect(await within(dialog).findByText('Treat everyone with respect.')).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Accept' }));
    expect(checkbox).toBeChecked();
    await user.click(screen.getByRole('button', { name: 'Create account' }));

    await waitFor(() =>
      expect(calls.find((call) => call.path === '/api/web/registration')?.body).toEqual({
        username: 'newbie',
        password: 'a long password',
        acknowledgedDocuments: [{ kind: 'community_rules', revision: 2 }],
      }),
    );
  });
});

describe('limited sessions', () => {
  const account: Account = {
    id: 'm-1',
    username: 'tester',
    role: 'reader',
    email: 'tester@example.org',
    emailVerified: false,
    emailPolicy: 'required',
    emailDeliveryAvailable: true,
  };

  it('shows only the verification step and explains resend throttling', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(
        200,
        signedIn('reader', {
          emailVerificationRequired: true,
          limitedTo: 'email_verification_required',
        }),
      ),
      'GET /api/web/account': json(200, account),
      'POST /api/web/account/email/verification': json(
        429,
        { code: 'too_many_attempts', message: 'Too many.' },
        { 'Retry-After': '1200' },
      ),
    });
    const user = userEvent.setup();
    renderApp('/catalog');

    expect(
      await screen.findByRole('heading', { name: 'Verify your email address' }),
    ).toBeInTheDocument();
    expect(screen.queryByRole('navigation', { name: /Main/i })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Sign out' })).toBeInTheDocument();
    await user.click(await screen.findByRole('button', { name: 'Send the link again' }));

    expect(
      await screen.findByText(/You can ask for another one in 20 minutes/),
    ).toBeInTheDocument();
  });

  it('opens the app after the last fully restricting document is acknowledged', async () => {
    let acknowledged = false;
    const calls = mockFetch({
      'GET /api/web/bootstrap': () =>
        json(
          200,
          acknowledged
            ? signedIn('reader', {})
            : signedIn('reader', {
                restriction: 'full',
                pendingAcknowledgments: [{ ...rules, restriction: 'full' }],
                limitedTo: 'acknowledgment_required',
              }),
        ),
      'GET /api/web/documents/community_rules': json(200, rulesDocument),
      'POST /api/web/documents/community_rules/acknowledgment': () => {
        acknowledged = true;
        return json(200, { ...rules, acknowledgedAt: '2026-01-02T00:00:00Z', restriction: 'none' });
      },
      'GET /api/web/home': json(200, emptyHome()),
    });
    const user = userEvent.setup();
    renderApp('/');

    expect(
      await screen.findByRole('heading', { name: 'Updated community documents' }),
    ).toBeInTheDocument();
    expect(await screen.findByText('Treat everyone with respect.')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'I have read the Community rules' }));

    expect(
      await screen.findByRole('heading', { name: 'Welcome to Test Share' }),
    ).toBeInTheDocument();
    expect(calls.find((call) => call.path.endsWith('/acknowledgment'))?.body).toEqual({
      revision: 2,
    });
  });

  it('keeps reading open and pauses changes while a document asks for read-only access', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(
        200,
        signedIn('contributor', {
          restriction: 'read_only',
          pendingAcknowledgments: [{ ...rules, restriction: 'read_only' }],
        }),
      ),
      'GET /api/web/home': json(200, emptyHome()),
    });
    renderApp('/add');

    expect(await screen.findByRole('heading', { name: 'Changes are paused' })).toBeInTheDocument();
    expect(screen.getAllByRole('link', { name: /acknowledge/i }).length).toBeGreaterThan(0);
  });
});

describe('verification link', () => {
  it('verifies once without a session', async () => {
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap({ landing: landing() })),
      'POST /api/web/account/email/verify': json(200, { email: 'tester@example.org' }),
    });
    renderApp('/verify-email#token-1');

    expect(
      await screen.findByRole('heading', { name: 'Email address verified' }),
    ).toBeInTheDocument();
    expect(calls.filter((call) => call.path === '/api/web/account/email/verify')).toHaveLength(1);
    expect(calls.find((call) => call.method === 'POST')?.body).toEqual({ token: 'token-1' });
  });
});

describe('share settings', () => {
  function settings(overrides: Partial<Settings> = {}): Settings {
    return {
      groups: [
        {
          id: 'general',
          title: 'General',
          settings: [
            {
              key: 'share.name',
              description: 'Shown in the header.',
              value: 'Test Share',
              secret: false,
            },
          ],
        },
        {
          id: 'registration',
          title: 'Registration',
          settings: [
            {
              key: 'registration.email_policy',
              description: 'Whether members give an address.',
              value: 'optional',
              default: 'optional',
              secret: false,
            },
          ],
        },
        {
          id: 'email',
          title: 'Email',
          settings: [
            {
              key: 'email.smtp.password',
              description: 'SMTP password.',
              secret: true,
              isSet: true,
            },
          ],
        },
      ],
      warnings: [],
      email: { deliveryConfigured: true, deliveryTested: true },
      ...overrides,
    };
  }

  it('never shows a stored secret and saves one group at a time', async () => {
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(200, signedIn('administrator', {})),
      'GET /api/web/admin/settings': json(200, settings()),
      'PATCH /api/web/admin/settings': json(200, settings()),
    });
    const user = userEvent.setup();
    renderApp('/admin/settings#settings-email');

    const password = await screen.findByLabelText(/SMTP password/);
    expect(password).toHaveValue('');
    expect(password).toHaveAttribute('placeholder', 'Stored. Enter a new password to replace it.');

    expect(testLocation().pathname).toBe('/admin/settings/email');
    expect(screen.queryByRole('form', { name: 'General' })).not.toBeInTheDocument();
    await user.click(screen.getByRole('link', { name: 'General' }));
    expect(screen.queryByLabelText(/SMTP password/)).not.toBeInTheDocument();
    const general = screen.getByRole('form', { name: 'General' });
    const save = within(general).getByRole('button', { name: 'Save general' });
    expect(save).toBeDisabled();
    const name = within(general).getByLabelText(/Share name/);
    await user.clear(name);
    await user.type(name, 'Renamed Share');
    await user.click(screen.getByRole('link', { name: 'Registration' }));
    expect(screen.queryByLabelText(/Share name/)).not.toBeInTheDocument();
    const unsaved = screen.getByRole('link', { name: /General · Unsaved changes/ });
    await user.click(unsaved);
    expect(screen.getByLabelText(/Share name/)).toHaveValue('Renamed Share');
    await user.click(screen.getByRole('button', { name: 'Save general' }));

    await waitFor(() =>
      expect(calls.find((call) => call.method === 'PATCH')?.body).toEqual({
        values: { 'share.name': 'Renamed Share' },
      }),
    );
  });

  it('links a validation error to its own page and keeps the original edit', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(200, signedIn('administrator', {})),
      'GET /api/web/admin/settings': json(200, settings()),
      'PATCH /api/web/admin/settings': json(422, {
        code: 'validation_failed',
        message: 'Check the settings.',
        fields: [
          {
            field: 'registration.email_policy',
            code: 'invalid',
            message: 'Check the email policy.',
          },
        ],
      }),
    });
    const user = userEvent.setup();
    renderApp('/admin/settings');
    await user.type(await screen.findByLabelText(/Share name/), ' draft');
    await user.click(screen.getByRole('button', { name: 'Save general' }));
    await user.click(await screen.findByRole('link', { name: /in Registration/ }));
    expect(testLocation().pathname).toBe('/admin/settings/registration');
    expect(screen.getByText('Check the email policy.')).toBeInTheDocument();
    await waitFor(() =>
      expect(document.activeElement?.id).toBe('setting-registration-email-policy'),
    );
    await user.click(screen.getByRole('link', { name: /General/ }));
    expect(screen.getByLabelText(/Share name/)).toHaveValue('Test Share draft');
  });

  it('says that new SMTP settings send a test message while email is required', async () => {
    const required = settings();
    required.groups[1]!.settings[0]!.value = 'required';
    mockFetch({
      'GET /api/web/bootstrap': json(200, signedIn('administrator', {})),
      'GET /api/web/admin/settings': json(200, required),
    });
    renderApp('/admin/settings/email');
    const group = await screen.findByRole('form', { name: 'Email' });
    expect(
      within(group).getByText(/new SMTP settings are saved only after they deliver a test message/),
    ).toBeInTheDocument();
  });

  it('says nothing about a test on save while email is optional', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(200, signedIn('administrator', {})),
      'GET /api/web/admin/settings': json(200, settings()),
    });
    renderApp('/admin/settings/email');
    const group = await screen.findByRole('form', { name: 'Email' });
    expect(within(group).queryByText(/Saving sends it/)).not.toBeInTheDocument();
  });

  it('confirms required verification and shows cross-setting errors beside the field', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(200, signedIn('administrator', {})),
      'GET /api/web/admin/settings': json(200, settings()),
      'PATCH /api/web/admin/settings': json(422, {
        code: 'validation_failed',
        message: 'Check the settings.',
        fields: [
          {
            field: 'registration.email_policy',
            code: 'own_email_unverified',
            message: 'Verify your own email address first.',
          },
        ],
      }),
    });
    const user = userEvent.setup();
    renderApp('/admin/settings/registration');

    const group = await screen.findByRole('form', { name: 'Registration' });
    await user.click(within(group).getByRole('radio', { name: /Required and verified/ }));
    await user.click(within(group).getByRole('button', { name: 'Save registration' }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText(/must verify an email address/)).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Save changes' }));

    expect(
      await within(group).findByText('Verify your own email address first.'),
    ).toBeInTheDocument();
  });
});
