import { apiRequest } from './client';
import type {
  ActiveProfile,
  CatalogRequirementSet,
  CatalogRequirementsView,
  ProfileDraft,
  ProfileDraftMode,
  ProfilePreview,
  ProfilePublishResult,
  ProfileSlot,
  RequirementsPreview,
  RestoreReview,
  SaveProfileDraftRequest,
} from './profileTypes';

const web = '/api/web';

/** The endpoints of the metadata profile, the share requirements, and the review after a restore. */
export const profilePaths = {
  profile: `${web}/profile`,
  profileExport: `${web}/profile/export`,
  slots: `${web}/admin/profile/slots`,
  draft: `${web}/admin/profile/draft`,
  draftPreview: `${web}/admin/profile/draft/preview`,
  draftPublish: `${web}/admin/profile/draft/publish`,
  requirements: `${web}/admin/catalog/requirements`,
  requirementsPreview: `${web}/admin/catalog/requirements/preview`,
  restoreReview: `${web}/admin/restore-review`,
  restoreReviewReopen: `${web}/admin/restore-review/reopen`,
} as const;

export const profileApi = {
  /** The active profile with its forms and the share requirements. Every member with catalog access can read it. */
  getActive: (signal?: AbortSignal) =>
    apiRequest<ActiveProfile>('GET', profilePaths.profile, { signal }),

  getSlots: (signal?: AbortSignal) =>
    apiRequest<ProfileSlot[]>('GET', profilePaths.slots, { signal }),

  /** The working copy, or null when there is none (204). */
  getDraft: async (signal?: AbortSignal) =>
    (await apiRequest<ProfileDraft | undefined>('GET', profilePaths.draft, { signal })) ?? null,

  startDraft: (mode: ProfileDraftMode) =>
    apiRequest<ProfileDraft>('POST', profilePaths.draft, { body: { mode } }),

  /** Saves name, description, and definition. The ID and the publisher revision are never sent. */
  saveDraft: (body: SaveProfileDraftRequest) =>
    apiRequest<ProfileDraft>('PUT', profilePaths.draft, { body }),

  discardDraft: (version: number) =>
    apiRequest<undefined>('DELETE', `${profilePaths.draft}?version=${encodeURIComponent(version)}`),

  previewDraft: (version: number, requirements?: CatalogRequirementSet) =>
    apiRequest<ProfilePreview>('POST', profilePaths.draftPreview, {
      body: requirements ? { version, requirements } : { version },
    }),

  publishDraft: (version: number, previewToken: string, requirements?: CatalogRequirementSet) =>
    apiRequest<ProfilePublishResult>('POST', profilePaths.draftPublish, {
      body: requirements ? { version, previewToken, requirements } : { version, previewToken },
    }),

  getRequirements: (signal?: AbortSignal) =>
    apiRequest<CatalogRequirementsView>('GET', profilePaths.requirements, { signal }),

  previewRequirements: (requirements: CatalogRequirementSet) =>
    apiRequest<RequirementsPreview>('POST', profilePaths.requirementsPreview, {
      body: { requirements },
    }),

  updateRequirements: (requirements: CatalogRequirementSet) =>
    apiRequest<CatalogRequirementsView>('PUT', profilePaths.requirements, {
      body: { requirements },
    }),

  getRestoreReview: (signal?: AbortSignal) =>
    apiRequest<RestoreReview>('GET', profilePaths.restoreReview, { signal }),

  reopenAfterRestore: () =>
    apiRequest<RestoreReview>('POST', profilePaths.restoreReviewReopen, { body: {} }),
};
