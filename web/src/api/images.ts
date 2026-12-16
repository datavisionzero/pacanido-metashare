import { ApiError, apiRequest, CSRF_HEADER, getCsrfToken } from './client';
import type { ErrorBody } from './types';

// Images (decision record 0017): catalog artwork, profile pictures, the share logo, and the storage connection.
// Every image the browser shows comes from the application after its own authorization check; the storage
// connection and its credentials never reach the web app.

const web = '/api/web';

export type CatalogImagePurpose = 'video' | 'portrait' | 'logo';

export const imagePaths = {
  upload: (purpose: CatalogImagePurpose) => `${web}/images?purpose=${purpose}`,
  image: (id: string) => `${web}/images/${encodeURIComponent(id)}`,
  thumbnail: (id: string) => `${web}/images/${encodeURIComponent(id)}/thumbnail`,
  profilePicture: `${web}/account/picture`,
  shareLogo: `${web}/admin/share-logo`,
  storage: `${web}/admin/storage`,
  storageVerify: `${web}/admin/storage/verify`,
  artworkDisablePreview: `${web}/admin/artwork/disable-preview`,
  missingImages: `${web}/admin/images/missing`,
  duplicates: (ids: readonly string[]) =>
    `${web}/images/duplicates?ids=${ids.map(encodeURIComponent).join(',')}`,
} as const;

/** The largest accepted upload: 20 MB, counted as 20 × 1024 × 1024 bytes like the server. */
export const MAX_IMAGE_BYTES = 20 * 1024 * 1024;

/** The input formats the server decodes. Animated images keep their first frame. */
export const ACCEPTED_IMAGE_TYPES = ['image/jpeg', 'image/png', 'image/webp', 'image/gif'] as const;

/** A video holds at most this many images, the cover included. */
export const MAX_VIDEO_IMAGES = 20;

/** An accepted catalog upload: the new use's ID and the optimized result. */
export interface UploadedImage {
  id: string;
  purpose: CatalogImagePurpose;
  width: number;
  height: number;
  bytes: number;
  thumbnail: { width: number; height: number; bytes: number } | null;
  heldUntil: string;
}

export interface ProfilePicture {
  imageId: string | null;
  /** Whether members can upload a picture now: the setting is on and storage is configured. */
  available: boolean;
  width?: number | null;
  height?: number | null;
}

export interface ShareLogoInfo {
  present: boolean;
  width?: number | null;
  height?: number | null;
  updatedAt?: string | null;
}

export type StorageState = 'not_configured' | 'unverified' | 'available' | 'unreachable';

/** The storage connection as Administrators see it. It never contains a credential. */
export interface StorageStatus {
  configured: boolean;
  state: StorageState;
  endpoint: string | null;
  bucket: string | null;
  region: string | null;
  pathStyle: boolean | null;
  verified: boolean;
  verifiedAt: string | null;
  lastError: string | null;
  lastFailureAt: string | null;
  lastSuccessAt: string | null;
  artworkEnabled: boolean;
  profilePicturesEnabled: boolean;
  usage: { files: number; bytes: number };
}

export interface StorageVerification {
  verified: boolean;
  step?: string | null;
  error?: string | null;
  message?: string | null;
}

export interface ArtworkRequirement {
  key: string;
  description: string;
}

export interface PendingImageChange {
  submissionId: string;
  revision: number;
  automaticApprovalScheduled: boolean;
}

export interface ArtworkDisablePreview {
  artworkEnabled: boolean;
  blockingRequirements: ArtworkRequirement[];
  pendingImageChanges: PendingImageChange[];
  canDisable: boolean;
}

/** Images of a list that hold the same stored file, each group in the list's order. */
export interface ImageDuplicates {
  groups: string[][];
}

export interface MissingImage {
  imageId: string;
  purpose: string;
  recordIds: string[];
  profilePicture: boolean;
}

export interface MissingImages {
  checkedAt: string;
  files: number;
  items: MissingImage[];
}

/**
 * Checks a file before it is sent, mirroring the server's rules: a supported type and at most 20 MB. The server stays
 * the authority; a file without a declared type is left for it to decide.
 */
export function checkImageFile(file: Pick<File, 'type' | 'size'>): string | null {
  if (file.size === 0) return 'This file is empty.';
  if (file.type && !(ACCEPTED_IMAGE_TYPES as readonly string[]).includes(file.type)) {
    return 'This image format is not supported. Upload a JPEG, PNG, WebP, or GIF image.';
  }
  if (file.size > MAX_IMAGE_BYTES) {
    return `Images can be at most ${(MAX_IMAGE_BYTES / (1024 * 1024)).toString()} MB. This file has ${(file.size / (1024 * 1024)).toFixed(1)} MB.`;
  }
  return null;
}

export interface UploadOptions {
  method?: 'POST' | 'PUT';
  /** Called with the share of bytes sent, from 0 to 1. */
  onProgress?: (fraction: number) => void;
  signal?: AbortSignal;
}

function errorFrom(status: number, text: string, retryAfter: string | null): ApiError {
  let body: unknown;
  try {
    body = text ? JSON.parse(text) : undefined;
  } catch {
    body = undefined;
  }
  const seconds = retryAfter && Number.isFinite(Number(retryAfter)) ? Number(retryAfter) : null;
  if (typeof body === 'object' && body !== null) {
    const candidate = body as Partial<Omit<ErrorBody, 'details'>> & { details?: unknown };
    if (typeof candidate.code === 'string' && typeof candidate.message === 'string') {
      const details =
        typeof candidate.details === 'object' &&
        candidate.details !== null &&
        !Array.isArray(candidate.details)
          ? (candidate.details as Record<string, unknown>)
          : {};
      return new ApiError(
        status,
        candidate.code,
        candidate.message,
        candidate.fields ?? [],
        seconds,
        details,
      );
    }
  }
  if (status === 413) {
    return new ApiError(413, 'image_too_large', 'Images can be at most 20 MB.');
  }
  return new ApiError(
    status,
    status >= 500 ? 'service_unavailable' : 'unexpected_response',
    status >= 500
      ? 'The service is temporarily unavailable. Try again in a moment.'
      : 'The server returned an unexpected response.',
    [],
    seconds,
  );
}

/**
 * Sends an image file as the raw request body, as the server expects, with the session cookie and the forgery
 * header. It uses XMLHttpRequest because fetch cannot report upload progress.
 */
export function uploadImageFile<T>(
  path: string,
  file: Blob,
  options: UploadOptions = {},
): Promise<T> {
  return new Promise<T>((resolve, reject) => {
    const request = new XMLHttpRequest();
    request.open(options.method ?? 'POST', path);
    request.withCredentials = true;
    request.setRequestHeader('Accept', 'application/json');
    request.setRequestHeader('Content-Type', file.type || 'application/octet-stream');
    const token = getCsrfToken();
    if (token) request.setRequestHeader(CSRF_HEADER, token);
    request.upload.onprogress = (event) => {
      if (event.lengthComputable && event.total > 0)
        options.onProgress?.(event.loaded / event.total);
    };
    request.onload = () => {
      if (request.status >= 200 && request.status < 300) {
        options.onProgress?.(1);
        const text = request.responseText;
        try {
          resolve((text ? JSON.parse(text) : undefined) as T);
        } catch {
          reject(
            new ApiError(
              request.status,
              'unexpected_response',
              'The server returned an unexpected response.',
            ),
          );
        }
        return;
      }
      reject(
        errorFrom(request.status, request.responseText, request.getResponseHeader('Retry-After')),
      );
    };
    request.onerror = () =>
      reject(
        new ApiError(
          0,
          'network_error',
          'The upload did not reach the server. Check your connection and try again.',
        ),
      );
    request.onabort = () => reject(new DOMException('The upload was cancelled.', 'AbortError'));
    if (options.signal) {
      if (options.signal.aborted) {
        reject(new DOMException('The upload was cancelled.', 'AbortError'));
        return;
      }
      options.signal.addEventListener('abort', () => request.abort(), { once: true });
    }
    request.send(file);
  });
}

export const imageApi = {
  upload: (purpose: CatalogImagePurpose, file: Blob, options?: UploadOptions) =>
    uploadImageFile<UploadedImage>(imagePaths.upload(purpose), file, options),
  discard: (id: string) => apiRequest<undefined>('DELETE', imagePaths.image(id)),
  getProfilePicture: (signal?: AbortSignal) =>
    apiRequest<ProfilePicture>('GET', imagePaths.profilePicture, { signal }),
  setProfilePicture: (file: Blob, options?: UploadOptions) =>
    uploadImageFile<ProfilePicture>(imagePaths.profilePicture, file, { ...options, method: 'PUT' }),
  removeProfilePicture: () => apiRequest<undefined>('DELETE', imagePaths.profilePicture),
  setShareLogo: (file: Blob, options?: UploadOptions) =>
    uploadImageFile<ShareLogoInfo>(imagePaths.shareLogo, file, { ...options, method: 'PUT' }),
  removeShareLogo: () => apiRequest<undefined>('DELETE', imagePaths.shareLogo),
  getStorage: (signal?: AbortSignal) =>
    apiRequest<StorageStatus>('GET', imagePaths.storage, { signal }),
  verifyStorage: () => apiRequest<StorageVerification>('POST', imagePaths.storageVerify),
  getDuplicates: (ids: readonly string[], signal?: AbortSignal) =>
    apiRequest<ImageDuplicates>('GET', imagePaths.duplicates(ids), { signal }),
  getDisablePreview: (signal?: AbortSignal) =>
    apiRequest<ArtworkDisablePreview>('GET', imagePaths.artworkDisablePreview, { signal }),
  getMissingImages: (signal?: AbortSignal) =>
    apiRequest<MissingImages>('GET', imagePaths.missingImages, { signal }),
};
