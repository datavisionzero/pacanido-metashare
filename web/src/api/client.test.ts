import { describe, expect, it } from 'vitest';
import { json, mockFetch } from '../test/utils';
import { ApiError, apiRequest, fieldErrorMap, setCsrfToken } from './client';
import { api } from './endpoints';

describe('apiRequest', () => {
  it('sends the forgery header on unsafe methods with the session token', async () => {
    const calls = mockFetch({
      'POST /api/web/admin/invitations': json(201, {
        id: 'i',
        role: 'reader',
        expiresAt: '',
        link: '',
      }),
      'DELETE /api/web/account/api-keys/k%201': json(204),
    });
    setCsrfToken('token-123');

    await api.createInvitation({ role: 'reader', validDays: 7 });
    await api.revokeApiKey('k 1');

    expect(calls[0]?.headers['x-metashare-csrf']).toBe('token-123');
    expect(calls[0]?.headers['content-type']).toBe('application/json');
    expect(calls[0]?.body).toEqual({ role: 'reader', validDays: 7 });
    expect(calls[1]?.path).toBe('/api/web/account/api-keys/k%201');
    expect(calls[1]?.headers['x-metashare-csrf']).toBe('token-123');
  });

  it('does not send the forgery header on safe or anonymous requests', async () => {
    const calls = mockFetch({
      'GET /api/web/account/api-keys': json(200, { apiBaseUrl: '/api/', items: [] }),
      'POST /api/web/session': json(200, { member: {}, csrfToken: 'new' }),
    });
    setCsrfToken('token-123');

    await api.listApiKeys();
    await api.signIn({ username: 'a', password: 'b' });

    expect(calls[0]?.headers['x-metashare-csrf']).toBeUndefined();
    expect(calls[1]?.headers['x-metashare-csrf']).toBeUndefined();
  });

  it('uses same-origin credentials', async () => {
    mockFetch({ 'GET /api/web/bootstrap': json(200, {}) });
    await api.getBootstrap();
    const init = (globalThis.fetch as unknown as { mock: { calls: [string, RequestInit][] } }).mock
      .calls[0]?.[1];
    expect(init?.credentials).toBe('same-origin');
  });

  it('maps an error body to ApiError with code, message, and fields', async () => {
    mockFetch({
      'POST /api/web/setup': json(422, {
        code: 'validation_failed',
        message: 'Some fields are invalid.',
        fields: [
          { field: 'administrator.username', code: 'too_short', message: 'Too short.' },
          { field: 'shareName', code: 'required', message: 'Enter a name.' },
        ],
      }),
    });

    const error = await api
      .completeSetup({
        setupCode: 'x',
        shareName: '',
        administrator: { username: 'a', password: 'b' },
      })
      .catch((caught: unknown) => caught);

    expect(error).toBeInstanceOf(ApiError);
    const apiError = error as ApiError;
    expect(apiError.status).toBe(422);
    expect(apiError.code).toBe('validation_failed');
    expect(apiError.message).toBe('Some fields are invalid.');
    expect(fieldErrorMap(apiError)).toEqual({
      'administrator.username': 'Too short.',
      shareName: 'Enter a name.',
    });
  });

  it('reads Retry-After on throttled requests', async () => {
    mockFetch({
      'POST /api/web/session': json(
        429,
        { code: 'too_many_attempts', message: 'Slow down.' },
        { 'Retry-After': '90' },
      ),
    });
    const error = (await api
      .signIn({ username: 'a', password: 'b' })
      .catch((e: unknown) => e)) as ApiError;
    expect(error.code).toBe('too_many_attempts');
    expect(error.retryAfter).toBe(90);
  });

  it('keeps the details of a conflict', async () => {
    mockFetch({
      'POST /api/web/contributions/drafts': json(409, {
        code: 'draft_exists',
        message: 'You already have a draft.',
        details: { draftId: 'd-1' },
      }),
    });
    const error = (await api.createDraft([]).catch((e: unknown) => e)) as ApiError;
    expect(error.code).toBe('draft_exists');
    expect(error.detail('draftId')).toBe('d-1');
    expect(error.detail('missing')).toBeNull();
  });

  it('maps a response without an error body to a stable code', async () => {
    mockFetch({ 'GET /api/web/bootstrap': { status: 502, body: undefined } });
    const error = (await api.getBootstrap().catch((e: unknown) => e)) as ApiError;
    expect(error.status).toBe(502);
    expect(error.code).toBe('service_unavailable');
  });

  it('maps a network failure to network_error', async () => {
    const original = globalThis.fetch;
    globalThis.fetch = () => Promise.reject(new TypeError('Failed to fetch'));
    try {
      const error = (await apiRequest('GET', '/api/web/bootstrap').catch(
        (e: unknown) => e,
      )) as ApiError;
      expect(error.code).toBe('network_error');
      expect(error.status).toBe(0);
    } finally {
      globalThis.fetch = original;
    }
  });

  it('returns undefined for 204 responses', async () => {
    mockFetch({ 'DELETE /api/web/session': json(204) });
    await expect(api.signOut()).resolves.toBeUndefined();
  });
});
