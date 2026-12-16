import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { imageApi, type UploadOptions } from './images';
import { bumpShareLogoRevision } from './paths';
import { queryKeys } from './queryKeys';

// Query keys of the image screens. They live here so the shared key list stays untouched.
export const imageKeys = {
  storage: ['admin', 'storage'] as const,
  disablePreview: ['admin', 'storage', 'disable-preview'] as const,
  missingImages: ['admin', 'storage', 'missing-images'] as const,
  profilePicture: ['account', 'picture'] as const,
  duplicates: (ids: readonly string[]) =>
    ['images', 'duplicates', [...ids].sort().join(',')] as const,
};

/**
 * The images of a gallery that hold the same stored file, so a draft reopened later still flags a picture added twice
 * (vision: duplicate images in a gallery). Only images the member may view count. Nothing is asked for fewer than two.
 */
export function useImageDuplicates(ids: readonly string[]) {
  return useQuery({
    queryKey: imageKeys.duplicates(ids),
    queryFn: ({ signal }) => imageApi.getDuplicates(ids, signal),
    enabled: ids.length > 1,
    staleTime: Infinity,
    retry: false,
  });
}

// ---- Storage and artwork administration ----

export function useStorageStatus() {
  return useQuery({
    queryKey: imageKeys.storage,
    queryFn: ({ signal }) => imageApi.getStorage(signal),
    // The server probes the bucket live, so each visit shows the storage as it is now.
    staleTime: 0,
  });
}

export function useVerifyStorage() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => imageApi.verifyStorage(),
    onSettled: () => {
      void queryClient.invalidateQueries({ queryKey: imageKeys.storage });
      void queryClient.invalidateQueries({ queryKey: queryKeys.adminSettings });
      void queryClient.invalidateQueries({ queryKey: queryKeys.auditAll });
    },
  });
}

export function useArtworkDisablePreview(enabled: boolean) {
  return useQuery({
    queryKey: imageKeys.disablePreview,
    queryFn: ({ signal }) => imageApi.getDisablePreview(signal),
    staleTime: 0,
    enabled,
  });
}

export function useMissingImages(enabled: boolean) {
  return useQuery({
    queryKey: imageKeys.missingImages,
    queryFn: ({ signal }) => imageApi.getMissingImages(signal),
    staleTime: 0,
    enabled,
  });
}

// ---- Profile picture ----

export function useProfilePicture() {
  return useQuery({
    queryKey: imageKeys.profilePicture,
    queryFn: ({ signal }) => imageApi.getProfilePicture(signal),
  });
}

export function useSetProfilePicture() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ file, ...options }: { file: Blob } & UploadOptions) =>
      imageApi.setProfilePicture(file, options),
    onSuccess: (picture) => queryClient.setQueryData(imageKeys.profilePicture, picture),
    onSettled: () => void queryClient.invalidateQueries({ queryKey: imageKeys.profilePicture }),
  });
}

export function useRemoveProfilePicture() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => imageApi.removeProfilePicture(),
    onSettled: () => void queryClient.invalidateQueries({ queryKey: imageKeys.profilePicture }),
  });
}

// ---- Share logo ----

function useLogoChanged() {
  const queryClient = useQueryClient();
  return () => {
    // The logo keeps its address, so a new revision makes every page load it again.
    bumpShareLogoRevision();
    void queryClient.invalidateQueries({ queryKey: queryKeys.bootstrap });
    void queryClient.invalidateQueries({ queryKey: queryKeys.auditAll });
  };
}

export function useSetShareLogo() {
  const changed = useLogoChanged();
  return useMutation({
    mutationFn: ({ file, ...options }: { file: Blob } & UploadOptions) =>
      imageApi.setShareLogo(file, options),
    onSuccess: changed,
  });
}

export function useRemoveShareLogo() {
  const changed = useLogoChanged();
  return useMutation({
    mutationFn: () => imageApi.removeShareLogo(),
    onSuccess: changed,
  });
}
