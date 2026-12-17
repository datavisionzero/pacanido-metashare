import { describe, expect, it } from 'vitest';
import { json, mockFetch } from '../test/utils';
import { ApiError, setCsrfToken } from './client';
import { membershipApi } from './membership';
import { needsBootstrapReload } from './queryClient';

describe('membershipApi', () => {
  it('verifies an email address without a session or forgery header', async () => {
    const calls = mockFetch({
      'POST /api/web/account/email/verify': json(200, { email: 'member@example.org' }),
    });
    setCsrfToken('token-1');

    await expect(membershipApi.verifyEmail('tok')).resolves.toEqual({
      email: 'member@example.org',
    });
    expect(calls[0]?.body).toEqual({ token: 'tok' });
    expect(calls[0]?.headers['x-metashare-csrf']).toBeUndefined();
  });

  it('sends settings as one values object and the test recipient only when given', async () => {
    const calls = mockFetch({
      'PATCH /api/web/admin/settings': json(200, { groups: [], warnings: [], email: {} }),
      'POST /api/web/admin/settings/email/test': json(200, { delivered: true, recipient: 'a' }),
    });
    setCsrfToken('token-1');

    await membershipApi.updateSettings({ 'share.name': 'New name' });
    await membershipApi.sendTestEmail();
    await membershipApi.sendTestEmail('ops@example.org');

    expect(calls[0]?.body).toEqual({ values: { 'share.name': 'New name' } });
    expect(calls[0]?.headers['x-metashare-csrf']).toBe('token-1');
    expect(calls[1]?.body ?? {}).toEqual({});
    expect(calls[2]?.body).toEqual({ recipient: 'ops@example.org' });
  });

  it('encodes document kinds and acknowledges a revision', async () => {
    const calls = mockFetch({
      'POST /api/web/documents/community_rules/acknowledgment': json(200, {
        kind: 'community_rules',
        revision: 2,
        acknowledgedAt: '2026-01-01T00:00:00Z',
        restriction: 'none',
      }),
      'POST /api/web/admin/documents/community_rules/publish': json(200, {
        kind: 'community_rules',
        revision: 3,
        acknowledgment: 'full',
        membersAsked: 4,
      }),
    });

    await membershipApi.acknowledgeDocument('community_rules', 2);
    await membershipApi.publishDocument('community_rules', {
      draftVersion: 5,
      acknowledgment: 'full',
    });

    expect(calls[0]?.body).toEqual({ revision: 2 });
    expect(calls[1]?.body).toEqual({ draftVersion: 5, acknowledgment: 'full' });
  });

  it('puts only set audit filters into the query string', async () => {
    const calls = mockFetch({
      'GET /api/web/admin/audit': json(200, { items: [], total: 0, retentionDays: 365 }),
    });

    await membershipApi.listAudit({ action: 'setting.', outcome: 'success', cursor: 'c1' });

    const query = new URLSearchParams(calls[0]?.query);
    expect(query.get('action')).toBe('setting.');
    expect(query.get('outcome')).toBe('success');
    expect(query.get('cursor')).toBe('c1');
    expect(query.has('actor')).toBe(false);
  });
});

describe('needsBootstrapReload', () => {
  it('reloads for an ended session and for changed access, not for other refusals', () => {
    expect(needsBootstrapReload(new ApiError(401, 'unauthorized', 'Signed out.'))).toBe(true);
    expect(
      needsBootstrapReload(new ApiError(403, 'acknowledgment_required', 'Acknowledge first.')),
    ).toBe(true);
    expect(
      needsBootstrapReload(new ApiError(403, 'email_verification_required', 'Verify first.')),
    ).toBe(true);
    expect(needsBootstrapReload(new ApiError(403, 'forbidden', 'No.'))).toBe(false);
    expect(needsBootstrapReload(new Error('network'))).toBe(false);
  });
});
