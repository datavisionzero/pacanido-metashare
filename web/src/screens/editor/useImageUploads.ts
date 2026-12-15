import { useCallback, useEffect, useRef, useState } from 'react';
import {
  checkImageFile,
  imageApi,
  isApiError,
  type ApiError,
  type CatalogImagePurpose,
  type UploadedImage,
} from '../../api';

export interface PendingUpload {
  key: string;
  name: string;
  /** A local preview of the chosen file, until the server's processed image replaces it. */
  previewUrl: string | null;
  status: 'waiting' | 'uploading' | 'failed';
  /** From 0 to 1 while uploading. */
  progress: number;
  error: string | null;
  /** The server's refusal, for refusals that need more than a message, such as a reached limit. */
  failure: ApiError | null;
  /** The image this upload replaces, if any. */
  replaces: string | null;
}

export interface AddOptions {
  /** The image the first accepted file replaces, keeping its position. */
  replaces?: string | null;
  /** How many more images fit, for galleries. Files beyond are refused with `fullMessage`. */
  room?: number;
  fullMessage?: string;
  /** Image IDs already shown, for flagging files the member already added in this session. */
  present?: readonly string[];
}

let counter = 0;

function nextKey(): string {
  counter += 1;
  return `upload-${counter.toString()}`;
}

function previewOf(file: File): string | null {
  try {
    return typeof URL.createObjectURL === 'function' ? URL.createObjectURL(file) : null;
  } catch {
    return null;
  }
}

function revoke(url: string | null | undefined) {
  if (url && typeof URL.revokeObjectURL === 'function') URL.revokeObjectURL(url);
}

/** A digest of the file's bytes, to flag the same file added twice. Null when the browser cannot compute it. */
async function digestOf(file: File): Promise<string | null> {
  try {
    const subtle: SubtleCrypto | undefined = (globalThis.crypto as Crypto | undefined)?.subtle;
    if (!subtle || typeof file.arrayBuffer !== 'function') return null;
    const hash = await subtle.digest('SHA-256', await file.arrayBuffer());
    return Array.from(new Uint8Array(hash), (byte) => byte.toString(16).padStart(2, '0')).join('');
  } catch {
    return null;
  }
}

export function uploadErrorMessage(error: unknown): string {
  if (!isApiError(error)) return 'The upload failed. Try again.';
  switch (error.code) {
    case 'artwork_disabled':
      return 'Catalog artwork is turned off on this share, so images cannot be uploaded.';
    case 'storage_unavailable':
    case 'object_storage_not_configured':
      return 'Image storage is not available right now. Your draft is kept; try the upload again later.';
    default:
      return error.message;
  }
}

interface Job {
  file: File;
  entry: PendingUpload;
  digest: string | null;
}

/**
 * Uploads images one after another, so each result joins the draft in the order chosen and progress is clear.
 * Files that break the client-side rules are refused before sending; the server stays the authority.
 */
export function useImageUploads(
  purpose: CatalogImagePurpose,
  onUploaded: (image: UploadedImage, replaces: string | null) => void,
) {
  const [uploads, setUploads] = useState<PendingUpload[]>([]);
  const queue = useRef<Job[]>([]);
  const running = useRef<{ job: Job; abort: AbortController } | null>(null);
  // Digests of files uploaded in this editor session, by image ID.
  const digests = useRef(new Map<string, string>());
  const callback = useRef(onUploaded);
  useEffect(() => {
    callback.current = onUploaded;
  });

  const update = (key: string, patch: Partial<PendingUpload>) =>
    setUploads((current) =>
      current.map((entry) => (entry.key === key ? { ...entry, ...patch } : entry)),
    );
  const drop = (key: string) =>
    setUploads((current) => current.filter((entry) => entry.key !== key));

  // Runs the waiting uploads one after another. Kept in a ref so it can start the next upload from inside itself.
  const pumpRef = useRef<() => void>(() => undefined);
  const pump = useCallback(() => pumpRef.current(), []);
  useEffect(() => {
    pumpRef.current = () => {
      if (running.current) return;
      const job = queue.current.shift();
      if (!job) return;
      const abort = new AbortController();
      running.current = { job, abort };
      const { key } = job.entry;
      update(key, { status: 'uploading', progress: 0 });
      imageApi
        .upload(purpose, job.file, {
          signal: abort.signal,
          onProgress: (fraction) => update(key, { progress: fraction }),
        })
        .then((image) => {
          if (job.digest) digests.current.set(image.id, job.digest);
          drop(key);
          revoke(job.entry.previewUrl);
          callback.current(image, job.entry.replaces);
        })
        .catch((error: unknown) => {
          if (error instanceof DOMException && error.name === 'AbortError') {
            drop(key);
            revoke(job.entry.previewUrl);
            return;
          }
          update(key, {
            status: 'failed',
            error: uploadErrorMessage(error),
            failure: isApiError(error) ? error : null,
          });
        })
        .finally(() => {
          running.current = null;
          pumpRef.current();
        });
    };
  });

  const add = useCallback(
    async (chosen: readonly File[], options: AddOptions = {}) => {
      let room = options.room ?? Number.POSITIVE_INFINITY;
      let replaces = options.replaces ?? null;
      const present = new Set(options.present ?? []);
      const queuedDigests = new Set(
        [...queue.current, ...(running.current ? [running.current.job] : [])].map(
          (job) => job.digest,
        ),
      );
      const added: PendingUpload[] = [];
      const jobs: Job[] = [];
      for (const file of chosen) {
        const base = {
          key: nextKey(),
          name: file.name || 'Pasted image',
          progress: 0,
          failure: null,
          replaces: null,
          previewUrl: null,
        };
        const refuse = (error: string) => added.push({ ...base, status: 'failed', error });
        const problem = checkImageFile(file);
        if (problem) {
          refuse(problem);
          continue;
        }
        const digest = await digestOf(file);
        if (digest) {
          const known = [...digests.current.entries()].some(
            ([id, value]) => value === digest && present.has(id) && id !== replaces,
          );
          if (known || queuedDigests.has(digest)) {
            refuse('This image is already in the gallery.');
            continue;
          }
          queuedDigests.add(digest);
        }
        if (!replaces && room <= 0) {
          refuse(options.fullMessage ?? 'No more images fit.');
          continue;
        }
        const entry: PendingUpload = {
          ...base,
          previewUrl: previewOf(file),
          status: 'waiting',
          error: null,
          replaces,
        };
        if (replaces) replaces = null;
        else room -= 1;
        added.push(entry);
        jobs.push({ file, entry, digest });
      }
      setUploads((current) => [...current, ...added]);
      queue.current.push(...jobs);
      pump();
    },
    [pump],
  );

  const dismiss = useCallback((key: string) => {
    if (running.current?.job.entry.key === key) {
      // Cancelling the running upload removes its entry once the request stops.
      running.current.abort.abort();
      return;
    }
    const waiting = queue.current.find((job) => job.entry.key === key);
    queue.current = queue.current.filter((job) => job.entry.key !== key);
    revoke(waiting?.entry.previewUrl);
    setUploads((current) => current.filter((entry) => entry.key !== key));
  }, []);

  // Cancels a running upload when the editor closes.
  useEffect(
    () => () => {
      queue.current = [];
      running.current?.abort.abort();
    },
    [],
  );

  const active = uploads.filter((entry) => entry.status !== 'failed').length;
  return { uploads, add, dismiss, active };
}
