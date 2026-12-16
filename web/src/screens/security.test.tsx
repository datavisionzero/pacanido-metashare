import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import type { AccessState, AccountSecurity, Bootstrap, MemberDetail, Role } from '../api';
import { consequencesOf } from './admin/settings/settingFields';
import { roleChangeConsequences } from './admin/members/memberLabels';
import {
  bootstrap,
  emptyHome,
  json,
  mockFetch,
  renderApp,
  session,
  testLocation,
} from '../test/utils';

const access: AccessState = {
  restriction: 'none',
  emailVerificationRequired: false,
  pendingAcknowledgments: [],
};

function signedIn(role: Role, overrides: Partial<Bootstrap> = {}): Bootstrap {
  return bootstrap({ session: session(role), access, ...overrides });
}

function member(overrides: Partial<MemberDetail> = {}): MemberDetail {
  return {
    id: 'm-2',
    username: 'casey',
    displayName: null,
    role: 'contributor',
    status: 'active',
    emailVerified: false,
    createdAt: '2026-01-01T00:00:00Z',
    passwordChangedAt: '2026-01-01T00:00:00Z',
    twoFactorEnabled: false,
    twoFactorRequired: false,
    activeApiKeys: 1,
    ...overrides,
  };
}

describe('two-step sign-in', () => {
  it('asks for the second factor, explains a wrong code, and opens the app after a backup code', async () => {
    let state: 'out' | 'pending' | 'in' = 'out';
    const calls = mockFetch({
      'GET /api/web/bootstrap': () =>
        json(
          200,
          state === 'in'
            ? signedIn('reader')
            : state === 'pending'
              ? bootstrap({
                  nextStep: 'two_factor_code',
                  signIn: { step: 'two_factor_code', expiresAt: '2099-01-01T00:00:00Z' },
                })
              : bootstrap(),
        ),
      'POST /api/web/session': () => {
        state = 'pending';
        return json(202, { step: 'two_factor_code', expiresAt: '2099-01-01T00:00:00Z' });
      },
      'POST /api/web/session/second-factor': (call) => {
        const body = call.body as { code?: string; backupCode?: string };
        if (body.backupCode === 'ABCD-EFGH-JKMN-PQRS') {
          state = 'in';
          return json(200, session('reader'));
        }
        return json(400, {
          code: 'invalid_code',
          message: 'The code is not valid.',
          errors: { code: ['The code is not valid.'] },
        });
      },
      'GET /api/web/home': json(200, emptyHome()),
    });
    const user = userEvent.setup();
    renderApp('/');

    await user.type(await screen.findByLabelText('Username'), 'tester');
    await user.type(screen.getByLabelText('Password'), 'correct horse');
    await user.click(screen.getByRole('button', { name: 'Sign in' }));

    const code = await screen.findByLabelText('Authentication code');
    await user.type(code, '123 456');
    await user.click(screen.getByRole('button', { name: 'Verify and sign in' }));
    expect(
      await screen.findByText(/The code is incorrect or was already used/),
    ).toBeInTheDocument();
    expect(calls.find((call) => call.path.endsWith('/second-factor'))?.body).toEqual({
      code: '123456',
    });

    await user.click(screen.getByRole('button', { name: 'Use a backup code instead' }));
    await user.type(screen.getByLabelText('Backup code'), 'ABCD-EFGH-JKMN-PQRS');
    await user.click(screen.getByRole('button', { name: 'Verify and sign in' }));

    expect(await screen.findByRole('navigation', { name: /Main/i })).toBeInTheDocument();
  });

  it('explains a suspension at sign-in', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap()),
      'POST /api/web/session': json(403, {
        code: 'account_suspended',
        message: 'This account is suspended until an Administrator lifts the suspension.',
      }),
    });
    const user = userEvent.setup();
    renderApp('/');

    await user.type(await screen.findByLabelText('Username'), 'tester');
    await user.type(screen.getByLabelText('Password'), 'correct horse');
    await user.click(screen.getByRole('button', { name: 'Sign in' }));

    expect(await screen.findByText('Your account is suspended')).toBeInTheDocument();
    expect(screen.getByText(/until an Administrator lifts the suspension/)).toBeInTheDocument();
  });
});

describe('limited session steps', () => {
  it('offers only enrollment and sign-out when the policy requires 2FA', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(
        200,
        signedIn('moderator', {
          nextStep: 'two_factor_enrollment',
          access: { ...access, limitedTo: 'two_factor_enrollment_required' },
        }),
      ),
    });
    renderApp('/review');

    expect(
      await screen.findByRole('heading', { name: 'Set up two-factor authentication' }),
    ).toBeInTheDocument();
    expect(screen.queryByRole('navigation', { name: /Main/i })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Sign out' })).toBeInTheDocument();
  });

  it('lets a member with a pending deletion cancel it', async () => {
    let pending = true;
    const calls = mockFetch({
      'GET /api/web/bootstrap': () =>
        json(
          200,
          pending
            ? signedIn('reader', {
                nextStep: 'deletion_pending',
                access: {
                  ...access,
                  limitedTo: 'deletion_pending',
                  deletionFinalAt: '2027-01-01T00:00:00Z',
                },
              })
            : signedIn('reader'),
        ),
      'POST /api/web/account/deletion/cancel': () => {
        pending = false;
        return json(204);
      },
      'GET /api/web/home': json(200, emptyHome()),
    });
    const user = userEvent.setup();
    renderApp('/');

    expect(
      await screen.findByRole('heading', { name: 'Your account is scheduled for deletion' }),
    ).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Cancel deletion' }));

    expect(await screen.findByRole('navigation', { name: /Main/i })).toBeInTheDocument();
    expect(calls.some((call) => call.path.endsWith('/deletion/cancel'))).toBe(true);
  });
});

describe('forgot password', () => {
  it('gives the same answer for the email method whether or not the account exists', async () => {
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap()),
      'POST /api/web/password-recovery/email': json(202, { accepted: true }),
    });
    const user = userEvent.setup();
    renderApp('/forgot-password');

    await user.type(await screen.findByLabelText('Username'), 'nobody');
    await user.click(screen.getByRole('button', { name: 'Send reset link' }));

    expect(await screen.findByText('Check your email')).toBeInTheDocument();
    expect(calls.at(-1)?.body).toEqual({ username: 'nobody' });
  });

  it('resets with a recovery code and returns to sign-in with a notice', async () => {
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(
        200,
        bootstrap({ share: { ...bootstrap().share, emailPolicy: 'disabled' } }),
      ),
      'POST /api/web/password-recovery/code': json(200, { reset: true }),
    });
    const user = userEvent.setup();
    renderApp('/forgot-password');

    expect(await screen.findByText(/Two-factor authentication stays in place/)).toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: 'Email link' })).not.toBeInTheDocument();
    await user.type(screen.getByRole('textbox', { name: 'Username' }), 'tester');
    await user.type(screen.getByRole('textbox', { name: 'Recovery code' }), 'abcd-efgh-jkmn-pqrs');
    await user.type(screen.getByLabelText('New password'), 'a much longer password');
    await user.click(screen.getByRole('button', { name: 'Set new password' }));

    expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
    expect(testLocation().pathname).toBe('/');
    expect(calls.at(-1)?.body).toMatchObject({
      username: 'tester',
      newPassword: 'a much longer password',
    });
  });
});

describe('two-factor enrollment on the account page', () => {
  it('shows the QR code and setup key, then backup codes once, and stores nothing in the browser', async () => {
    let enabled = false;
    const security = (): AccountSecurity => ({
      recoveryCodesRemaining: 0,
      twoFactor: {
        enabled,
        required: false,
        mayDisable: true,
        enrollmentPending: false,
        backupCodesRemaining: enabled ? 10 : 0,
        policy: 'optional',
      },
    });
    const backupCodes = Array.from({ length: 10 }, (_, index) => `BACK-CODE-0000-000${index}`);
    mockFetch({
      'GET /api/web/bootstrap': json(200, signedIn('reader')),
      'GET /api/web/account': json(200, {
        username: 'tester',
        role: 'reader',
        emailVerified: false,
        emailPolicy: 'optional',
        emailDeliveryAvailable: false,
      }),
      'GET /api/web/account/security': () => json(200, security()),
      'GET /api/web/account/deletion': json(200, {
        status: 'active',
        graceDays: 14,
        finalAt: '2027-01-01T00:00:00Z',
        immediate: false,
        removed: [],
        remains: [],
        publishedRevisions: 0,
      }),
      'GET /api/web/account/api-keys': json(200, {
        apiBaseUrl: 'https://share.test/api/',
        items: [],
      }),
      'POST /api/web/account/two-factor/enrollment': json(200, {
        secret: 'JBSWY3DPEHPK3PXP',
        otpauthUri:
          'otpauth://totp/Test%20Share:tester?secret=JBSWY3DPEHPK3PXP&issuer=Test%20Share',
        digits: 6,
        periodSeconds: 30,
      }),
      'POST /api/web/account/two-factor/enrollment/verify': () => {
        enabled = true;
        return json(200, { backupCodes });
      },
    });
    const user = userEvent.setup();
    renderApp('/account');

    await user.click(
      await screen.findByRole('button', { name: 'Set up two-factor authentication' }),
    );
    await user.type(screen.getByLabelText('Current password'), 'correct horse');
    await user.click(screen.getByRole('button', { name: 'Continue' }));

    expect(
      await screen.findByRole('img', { name: 'QR code for your authenticator app' }),
    ).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Setup key' })).toHaveValue('JBSW Y3DP EHPK 3PXP');
    await user.type(screen.getByLabelText('Code from the app'), '123456');
    await user.click(screen.getByRole('button', { name: 'Turn on two-factor authentication' }));

    const list = await screen.findByRole('list', { name: 'Backup codes' });
    expect(within(list).getAllByRole('listitem')).toHaveLength(10);
    for (const storage of [localStorage, sessionStorage]) {
      const stored = Array.from({ length: storage.length }, (_, index) => {
        const key = storage.key(index) ?? '';
        return `${key}=${storage.getItem(key) ?? ''}`;
      });
      expect(stored.join('\n')).not.toMatch(/BACK-CODE|JBSWY3DP/);
    }

    await user.click(screen.getByRole('button', { name: 'I saved these codes' }));
    await waitFor(() => expect(screen.queryByText('BACK-CODE-0000-0001')).not.toBeInTheDocument());
  });
});

describe('member administration', () => {
  it('offers an assisted recovery code only when the member has no self-service method', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(200, signedIn('administrator')),
      'GET /api/web/admin/members/m-2': json(
        200,
        member({ selfServiceRecovery: 'recovery_codes' }),
      ),
      'GET /api/web/admin/members/m-3': json(
        200,
        member({ id: 'm-3', selfServiceRecovery: 'email' }),
      ),
      'GET /api/web/admin/members/m-4': json(200, member({ id: 'm-4' })),
    });
    const first = renderApp('/admin/members/m-2');
    expect(await screen.findByRole('button', { name: 'Issue a recovery code…' })).toBeDisabled();
    expect(screen.getByText(/still has unused personal recovery codes/)).toBeInTheDocument();
    first.unmount();

    const second = renderApp('/admin/members/m-3');
    expect(await screen.findByRole('button', { name: 'Issue a recovery code…' })).toBeDisabled();
    expect(screen.getByText(/can use Forgot password on the sign-in page/)).toBeInTheDocument();
    second.unmount();

    renderApp('/admin/members/m-4');
    expect(await screen.findByRole('button', { name: 'Issue a recovery code…' })).toBeEnabled();
    expect(screen.queryByText(/Issue a recovery code only when/)).not.toBeInTheDocument();
  });

  it('preselects closing open submissions and never preselects key revocation', async () => {
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(200, signedIn('administrator')),
      'GET /api/web/admin/members/m-2': json(200, member()),
      'POST /api/web/admin/members/m-2/suspension': json(
        200,
        member({ status: 'suspended', suspension: { since: '2026-01-01T00:00:00Z' } }),
      ),
    });
    const user = userEvent.setup();
    renderApp('/admin/members/m-2');

    await user.click(await screen.findByRole('button', { name: 'Suspend…' }));
    const dialog = await screen.findByRole('dialog', { name: 'Suspend casey?' });
    expect(within(dialog).getByRole('radio', { name: 'Until I lift it' })).toBeChecked();
    expect(within(dialog).getByRole('radio', { name: 'Close all open submissions' })).toBeChecked();
    expect(
      within(dialog).getByRole('checkbox', { name: 'Also revoke all API keys permanently' }),
    ).not.toBeChecked();
    await user.click(within(dialog).getByRole('button', { name: 'Suspend casey' }));

    await waitFor(() =>
      expect(calls.find((call) => call.method === 'POST')?.body).toEqual({
        until: null,
        openSubmissions: 'close',
        revokeApiKeys: false,
      }),
    );
  });

  it('shows the current profile picture the server sends and initials otherwise', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(200, signedIn('administrator')),
      'GET /api/web/admin/members': json(200, {
        items: [
          member({ id: 'm-2', username: 'casey', pictureImageId: 'pic-casey' }),
          member({ id: 'm-3', username: 'robin', pictureImageId: null }),
        ],
        total: 2,
        page: 1,
        pageSize: 50,
      }),
      'GET /api/web/admin/members/m-2': json(200, member({ pictureImageId: 'pic-casey' })),
    });
    const { container } = renderApp('/admin/members');

    const casey = await screen.findByRole('link', { name: 'casey' });
    expect(casey.querySelector('img')?.getAttribute('src')).toBe('/api/web/images/pic-casey');
    const robin = screen.getByRole('link', { name: 'robin' });
    expect(robin.querySelector('img')).toBeNull();
    expect(robin.querySelector('[data-initials="RO"]')).not.toBeNull();

    await userEvent.setup().click(casey);
    await screen.findByRole('heading', { name: /casey/ });
    expect(container.querySelector('.account-facts img')?.getAttribute('src')).toBe(
      '/api/web/images/pic-casey',
    );
  });

  it('shows a last-Administrator refusal in the role dialog', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(200, signedIn('administrator')),
      'GET /api/web/admin/members/m-2': json(200, member({ role: 'administrator' })),
      'PUT /api/web/admin/members/m-2/role': json(409, {
        code: 'last_administrator',
        message:
          'The share must keep an active Administrator. Appoint another Administrator first.',
      }),
    });
    const user = userEvent.setup();
    renderApp('/admin/members/m-2');

    await user.selectOptions(await screen.findByRole('combobox', { name: 'Role' }), 'reader');
    await user.click(screen.getByRole('button', { name: 'Change role' }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText(/open submissions are closed/)).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Change role' }));

    expect(
      await within(dialog).findByText(/Appoint another Administrator first/),
    ).toBeInTheDocument();
  });
});

describe('plain-language consequences', () => {
  it('explains demotion to Reader and that a promotion publishes nothing', () => {
    expect(roleChangeConsequences('casey', 'contributor', 'reader', false).join(' ')).toMatch(
      /open submissions are closed/,
    );
    expect(
      roleChangeConsequences('casey', 'contributor', 'trusted_contributor', false).join(' '),
    ).toMatch(/A promotion publishes nothing/);
  });

  it('names who must enroll after a 2FA policy change and warns about immediate deletion', () => {
    expect(
      consequencesOf(
        { 'security.two_factor_policy': 'privileged_accounts' },
        {
          'security.two_factor_policy': 'optional',
        },
      ).join(' '),
    ).toMatch(/Moderators and Administrators without two-factor authentication must set it up/);
    expect(
      consequencesOf({ 'accounts.deletion_grace_days': 0 }, { 'accounts.deletion_grace_days': 14 }),
    ).toContain(
      'Account deletion becomes immediate and irreversible. Members can no longer cancel a deletion.',
    );
  });
});
