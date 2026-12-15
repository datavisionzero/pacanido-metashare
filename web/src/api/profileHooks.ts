import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { membershipApi } from './membership';
import { profileApi } from './profile';
import type {
  CatalogRequirementSet,
  ProfileDraftMode,
  SaveProfileDraftRequest,
} from './profileTypes';

/** Query keys of the profile features, kept here so the shared key list stays untouched. */
export const profileKeys = {
  active: ['profile', 'active'] as const,
  slots: ['admin', 'profile', 'slots'] as const,
  draft: ['admin', 'profile', 'draft'] as const,
  requirements: ['admin', 'catalog', 'requirements'] as const,
  restoreReview: ['admin', 'restore-review'] as const,
  restoreAudit: ['admin', 'restore-review', 'audit'] as const,
};

/** The active profile: its labels, slots, codes, and the share requirements that forms mark. */
export function useActiveProfile(enabled = true) {
  return useQuery({
    queryKey: profileKeys.active,
    queryFn: ({ signal }) => profileApi.getActive(signal),
    staleTime: 60_000,
    enabled,
  });
}

export function useProfileSlots() {
  return useQuery({
    queryKey: profileKeys.slots,
    queryFn: ({ signal }) => profileApi.getSlots(signal),
    staleTime: Infinity,
  });
}

export function useProfileDraft() {
  return useQuery({
    queryKey: profileKeys.draft,
    queryFn: ({ signal }) => profileApi.getDraft(signal),
  });
}

export function useStartProfileDraft() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (mode: ProfileDraftMode) => profileApi.startDraft(mode),
    onSuccess: (draft) => queryClient.setQueryData(profileKeys.draft, draft),
  });
}

export function useSaveProfileDraft() {
  return useMutation({
    mutationFn: (body: SaveProfileDraftRequest) => profileApi.saveDraft(body),
  });
}

export function useDiscardProfileDraft() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (version: number) => profileApi.discardDraft(version),
    onSuccess: () => queryClient.setQueryData(profileKeys.draft, null),
  });
}

export function usePreviewProfileDraft() {
  return useMutation({
    mutationFn: ({
      version,
      requirements,
    }: {
      version: number;
      requirements?: CatalogRequirementSet;
    }) => profileApi.previewDraft(version, requirements),
  });
}

export function usePublishProfileDraft() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({
      version,
      previewToken,
      requirements,
    }: {
      version: number;
      previewToken: string;
      requirements?: CatalogRequirementSet;
    }) => profileApi.publishDraft(version, previewToken, requirements),
    onSuccess: () => {
      queryClient.setQueryData(profileKeys.draft, null);
      void queryClient.invalidateQueries({ queryKey: profileKeys.active });
      void queryClient.invalidateQueries({ queryKey: profileKeys.requirements });
    },
  });
}

export function useCatalogRequirements() {
  return useQuery({
    queryKey: profileKeys.requirements,
    queryFn: ({ signal }) => profileApi.getRequirements(signal),
  });
}

export function usePreviewRequirements() {
  return useMutation({
    mutationFn: (requirements: CatalogRequirementSet) =>
      profileApi.previewRequirements(requirements),
  });
}

export function useUpdateRequirements() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (requirements: CatalogRequirementSet) =>
      profileApi.updateRequirements(requirements),
    onSuccess: (view) => {
      queryClient.setQueryData(profileKeys.requirements, view);
      void queryClient.invalidateQueries({ queryKey: profileKeys.active });
    },
  });
}

/** The review state after a restore. Only Administrators may ask. */
export function useRestoreReview(enabled: boolean) {
  return useQuery({
    queryKey: profileKeys.restoreReview,
    queryFn: ({ signal }) => profileApi.getRestoreReview(signal),
    enabled,
    staleTime: 60_000,
  });
}

/**
 * Whether the restore kept API keys, from the restore's entry in the administration log. The review state itself does
 * not say; null when the entry is not available.
 */
export function useRestoreKeptApiKeys(enabled: boolean) {
  return useQuery({
    queryKey: profileKeys.restoreAudit,
    queryFn: async ({ signal }) => {
      const page = await membershipApi.listAudit({ action: 'share.restored', limit: 1 }, signal);
      const kept = page.items[0]?.details?.apiKeysKept;
      return typeof kept === 'boolean' ? kept : null;
    },
    enabled,
    staleTime: Infinity,
    retry: false,
  });
}

export function useReopenAfterRestore() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => profileApi.reopenAfterRestore(),
    onSuccess: (state) => queryClient.setQueryData(profileKeys.restoreReview, state),
  });
}
