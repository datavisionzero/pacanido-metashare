import { describe, expect, it } from 'vitest';
import { json, mockFetch } from '../test/utils';
import { ApiError, setCsrfToken } from './client';
import { profileApi } from './profile';
import { needsBootstrapReload } from './queryClient';

describe('profileApi', () => {
  it('reads a missing draft as null and discards a draft by version', async () => {
    const calls = mockFetch({
      'GET /api/web/admin/profile/draft': json(204),
      'DELETE /api/web/admin/profile/draft': json(204),
    });
    setCsrfToken('token-1');

    await expect(profileApi.getDraft()).resolves.toBeNull();
    await profileApi.discardDraft(7);

    expect(calls[1]?.query).toBe('version=7');
    expect(calls[1]?.headers['x-metashare-csrf']).toBe('token-1');
  });

  it('sends the draft version, the preview token, and requirements only when given', async () => {
    const calls = mockFetch({
      'POST /api/web/admin/profile/draft': json(201, { version: 1 }),
      'POST /api/web/admin/profile/draft/preview': json(200, { errors: [] }),
      'POST /api/web/admin/profile/draft/publish': json(200, { id: 'x', publisherRevision: 1 }),
    });

    await profileApi.startDraft('customize');
    await profileApi.previewDraft(3);
    await profileApi.previewDraft(3, { video: ['studios'] });
    await profileApi.publishDraft(3, 'token-a');

    expect(calls.map((call) => call.body)).toEqual([
      { mode: 'customize' },
      { version: 3 },
      { version: 3, requirements: { video: ['studios'] } },
      { version: 3, previewToken: 'token-a' },
    ]);
  });

  it('saves name, description, and definition without an ID or revision', async () => {
    const calls = mockFetch({ 'PUT /api/web/admin/profile/draft': json(200, { version: 2 }) });

    await profileApi.saveDraft({
      version: 1,
      name: 'Film archive',
      description: '',
      definition: { externalIds: { 'people.externalId1': 'IMDb' } },
    });

    expect(calls[0]?.body).toEqual({
      version: 1,
      name: 'Film archive',
      description: '',
      definition: { externalIds: { 'people.externalId1': 'IMDb' } },
    });
  });

  it('previews and stores requirements wrapped in one object and reopens with an empty body', async () => {
    const calls = mockFetch({
      'POST /api/web/admin/catalog/requirements/preview': json(200, {}),
      'PUT /api/web/admin/catalog/requirements': json(200, {}),
      'POST /api/web/admin/restore-review/reopen': json(200, { underReview: false }),
    });

    await profileApi.previewRequirements({ person: ['birthDate'] });
    await profileApi.updateRequirements({ person: ['birthDate'] });
    await expect(profileApi.reopenAfterRestore()).resolves.toEqual({ underReview: false });

    expect(calls.map((call) => call.body)).toEqual([
      { requirements: { person: ['birthDate'] } },
      { requirements: { person: ['birthDate'] } },
      {},
    ]);
  });

  it('treats a review after a restore as a change of access', () => {
    const error = new ApiError(403, 'share_under_review', 'The share was restored from a backup.');
    expect(needsBootstrapReload(error)).toBe(true);
  });
});
