import { describe, expect, it } from 'vitest';
import { bootstrap, json, mockFetch, session } from '../test/utils';
import { sessionStep } from '../app/nextStep';
import { ApiError, setCsrfToken } from './client';
import { api } from './endpoints';
import { startSession } from './hooks';
import { needsBootstrapReload } from './queryClient';
import { isSignInStep, securityApi } from './security';

const memberId = 'm 2';
const encodedMember = '/api/web/admin/members/m%202';

describe('isSignInStep', () => {
  it('tells a second-factor step from a started session', () => {
    expect(isSignInStep({ step: 'two_factor_code', expiresAt: '2026-01-01T00:05:00Z' })).toBe(true);
    expect(isSignInStep(session('reader'))).toBe(false);
  });
});

describe('startSession', () => {
  it('returns the step and no session when the password needs a second factor', async () => {
    const pending = bootstrap({ nextStep: 'two_factor_code' });
    mockFetch({
      'POST /api/web/session': json(202, {
        step: 'two_factor_code',
        expiresAt: '2026-01-01T00:05:00Z',
      }),
      'GET /api/web/bootstrap': json(200, pending),
    });

    const started = await startSession(api.signIn)({ username: 'tester', password: 'pw' });

    expect(started.session).toBeNull();
    expect(started.step).toEqual({ step: 'two_factor_code', expiresAt: '2026-01-01T00:05:00Z' });
    expect(started.bootstrap).toEqual(pending);
  });
});

describe('securityApi', () => {
  it('sends the second factor without a forgery header, exactly one kind of code', async () => {
    const calls = mockFetch({
      'POST /api/web/session/second-factor': json(200, session('reader')),
    });
    setCsrfToken('token-1');

    await securityApi.completeSecondFactor({ code: '123456' });
    await securityApi.completeSecondFactor({ backupCode: 'ABCD-EFGH-JKMN-PQRS' });

    expect(calls[0]?.body).toEqual({ code: '123456' });
    expect(calls[1]?.body).toEqual({ backupCode: 'ABCD-EFGH-JKMN-PQRS' });
    expect(calls[0]?.headers['x-metashare-csrf']).toBeUndefined();
  });

  it('sends password recovery anonymously', async () => {
    const calls = mockFetch({
      'POST /api/web/password-recovery/email': json(202, { accepted: true }),
      'POST /api/web/password-recovery/email/reset': json(200, { reset: true }),
      'POST /api/web/password-recovery/code': json(200, { reset: true }),
    });
    setCsrfToken('token-1');

    await securityApi.requestEmailReset('tester');
    await securityApi.resetWithEmailToken('tok', 'a new password');
    await securityApi.resetWithCode({ username: 'tester', code: 'C', newPassword: 'p' });

    expect(calls.map((call) => call.body)).toEqual([
      { username: 'tester' },
      { token: 'tok', newPassword: 'a new password' },
      { username: 'tester', code: 'C', newPassword: 'p' },
    ]);
    for (const call of calls) expect(call.headers['x-metashare-csrf']).toBeUndefined();
  });

  it('re-authenticates account security changes with the current password', async () => {
    const calls = mockFetch({
      'POST /api/web/account/two-factor/enrollment': json(200, {
        secret: 'S',
        otpauthUri: 'otpauth://totp/x',
        digits: 6,
        periodSeconds: 30,
      }),
      'POST /api/web/account/two-factor/enrollment/verify': json(200, { backupCodes: [] }),
      'POST /api/web/account/two-factor/disable': json(204),
      'POST /api/web/account/recovery-codes': json(200, { recoveryCodes: [] }),
      'POST /api/web/account/deletion': json(200, { status: 'deletion_pending' }),
    });
    setCsrfToken('token-1');

    await securityApi.startEnrollment('pw');
    await securityApi.verifyEnrollment('654321');
    await securityApi.disableTwoFactor('pw');
    await securityApi.generateRecoveryCodes('pw');
    await securityApi.requestDeletion('pw');

    expect(calls.map((call) => call.body)).toEqual([
      { currentPassword: 'pw' },
      { code: '654321' },
      { currentPassword: 'pw' },
      { currentPassword: 'pw' },
      { currentPassword: 'pw', confirm: true },
    ]);
    expect(calls[0]?.headers['x-metashare-csrf']).toBe('token-1');
  });

  it('encodes member ids and confirms identity verification for recovery actions', async () => {
    const calls = mockFetch({
      [`PUT ${encodedMember}/role`]: json(200, {}),
      [`POST ${encodedMember}/suspension`]: json(200, {}),
      [`DELETE ${encodedMember}/suspension`]: json(200, {}),
      [`POST ${encodedMember}/recovery-code`]: json(200, { code: 'C', expiresAt: 'x' }),
      [`POST ${encodedMember}/two-factor/reset`]: json(200, {}),
    });

    await securityApi.changeRole(memberId, 'reader');
    await securityApi.suspend(memberId, {
      until: null,
      openSubmissions: 'close',
      revokeApiKeys: false,
    });
    await securityApi.liftSuspension(memberId);
    await securityApi.issueRecoveryCode(memberId);
    await securityApi.resetTwoFactor(memberId);

    expect(calls.map((call) => call.body)).toEqual([
      { role: 'reader' },
      { until: null, openSubmissions: 'close', revokeApiKeys: false },
      undefined,
      { identityVerified: true },
      { identityVerified: true },
    ]);
  });

  it('puts only set member filters into the query string', async () => {
    const calls = mockFetch({
      'GET /api/web/admin/members': json(200, { items: [], total: 0, page: 1, pageSize: 50 }),
    });

    await securityApi.listMembers({ query: '  ali ', role: '', status: 'suspended', page: 2 });

    const query = new URLSearchParams(calls[0]?.query);
    expect(query.get('query')).toBe('ali');
    expect(query.get('status')).toBe('suspended');
    expect(query.get('page')).toBe('2');
    expect(query.has('role')).toBe(false);
  });
});

describe('sessionStep', () => {
  it('follows nextStep first and maps limitedTo as the fallback', () => {
    expect(sessionStep(bootstrap())).toBeNull();
    expect(sessionStep(bootstrap({ nextStep: 'two_factor_code' }))).toBe('two_factor_code');
    expect(
      sessionStep(bootstrap({ session: session(), nextStep: 'deletion_pending' as const })),
    ).toBe('deletion_pending');
    expect(
      sessionStep(
        bootstrap({
          session: session(),
          access: {
            restriction: 'none',
            emailVerificationRequired: false,
            pendingAcknowledgments: [],
            limitedTo: 'two_factor_enrollment_required',
          },
        }),
      ),
    ).toBe('two_factor_enrollment');
    expect(sessionStep(bootstrap({ session: session(), nextStep: 'brand_new' as never }))).toBe(
      'unknown',
    );
  });
});

describe('needsBootstrapReload for security limits', () => {
  it('reloads when the server limits the session to enrollment or a pending deletion', () => {
    for (const code of ['two_factor_enrollment_required', 'deletion_pending']) {
      expect(needsBootstrapReload(new ApiError(403, code, 'Limited.'))).toBe(true);
    }
  });
});
