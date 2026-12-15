// OSHash values are 16 lowercase hexadecimal digits. They never go into a URL, the browser history,
// or any storage; screens keep them in component state only.

const OSHASH = /^[0-9a-f]{16}$/;

/** Lowercases the input and removes spaces, so pasted values with stray whitespace still work. */
export function normalizeOshash(input: string): string {
  return input.replace(/\s+/g, '').toLowerCase();
}

export function isOshash(value: string): boolean {
  return OSHASH.test(value);
}

/** Whether free text looks like a complete OSHash, used to keep hashes out of search URLs. */
export function looksLikeOshash(text: string): boolean {
  return /^[0-9a-f]{16}$/i.test(text.trim());
}

// ---- Computing an OSHash in the browser ----
//
// The OpenSubtitles hash: the file size plus the little-endian unsigned 64-bit words of the first
// and the last 64 KiB, modulo 2^64, written as 16 hexadecimal digits. Only these two blocks are read,
// locally, through the File API. The file, its name, and its path never leave the device.

/** The size of each block that goes into the hash. */
export const OSHASH_BLOCK_BYTES = 65_536;

/** Files smaller than two blocks have no OSHash. */
export const OSHASH_MIN_BYTES = 2 * OSHASH_BLOCK_BYTES;

const MASK = (1n << 64n) - 1n;

export type OshashFailure = 'too_small' | 'unreadable';

/** Why a local calculation failed. Never a lookup result: the share was not asked. */
export class OshashError extends Error {
  readonly reason: OshashFailure;

  constructor(reason: OshashFailure) {
    super(
      reason === 'too_small'
        ? `The file is smaller than ${OSHASH_MIN_BYTES.toLocaleString('en-US')} bytes, so it has no OSHash.`
        : 'The file could not be read.',
    );
    this.name = 'OshashError';
    this.reason = reason;
  }
}

function sumWords(buffer: ArrayBuffer, start: bigint): bigint {
  const view = new DataView(buffer);
  let sum = start;
  for (let offset = 0; offset + 8 <= view.byteLength; offset += 8) {
    sum = (sum + view.getBigUint64(offset, true)) & MASK;
  }
  return sum;
}

/** The OSHash of a file from its size and its first and last 64 KiB. */
export function oshashFromBlocks(size: number, head: ArrayBuffer, tail: ArrayBuffer): string {
  if (size < OSHASH_MIN_BYTES) throw new OshashError('too_small');
  if (head.byteLength !== OSHASH_BLOCK_BYTES || tail.byteLength !== OSHASH_BLOCK_BYTES) {
    throw new OshashError('unreadable');
  }
  const sum = sumWords(tail, sumWords(head, BigInt(size) & MASK));
  return sum.toString(16).padStart(16, '0');
}

function abortError(): DOMException {
  return new DOMException('The calculation was cancelled.', 'AbortError');
}

async function readBlock(file: Blob, start: number, signal?: AbortSignal): Promise<ArrayBuffer> {
  if (signal?.aborted) throw abortError();
  let buffer: ArrayBuffer;
  try {
    buffer = await file.slice(start, start + OSHASH_BLOCK_BYTES).arrayBuffer();
  } catch {
    // NotReadableError, NotFoundError (the file moved), or a permission problem.
    throw new OshashError('unreadable');
  }
  if (signal?.aborted) throw abortError();
  return buffer;
}

export interface OshashProgress {
  /** Bytes read so far, out of `total`. */
  read: number;
  total: number;
}

/**
 * Calculates the OSHash of a local file. Rejects with an {@link OshashError} for a file that is too
 * small or cannot be read, and with an AbortError when the signal cancels the calculation.
 */
export async function computeOshash(
  file: Blob,
  options: { signal?: AbortSignal; onProgress?: (progress: OshashProgress) => void } = {},
): Promise<string> {
  const { signal, onProgress } = options;
  if (signal?.aborted) throw abortError();
  if (file.size < OSHASH_MIN_BYTES) throw new OshashError('too_small');
  const total = 2 * OSHASH_BLOCK_BYTES;
  onProgress?.({ read: 0, total });
  const head = await readBlock(file, 0, signal);
  onProgress?.({ read: OSHASH_BLOCK_BYTES, total });
  const tail = await readBlock(file, file.size - OSHASH_BLOCK_BYTES, signal);
  onProgress?.({ read: total, total });
  return oshashFromBlocks(file.size, head, tail);
}

// ---- Technical details the browser can read ----

export interface LocalFileDetails {
  fileSize: number;
  width?: number;
  height?: number;
  durationSeconds?: number;
}

/**
 * Reads the file size and, when the browser can decode the container, the resolution and duration.
 * The video is opened from a local object URL, so nothing is sent anywhere. Resolves with the size
 * alone when the browser cannot read more.
 */
export function readLocalDetails(file: File, timeoutMs = 4000): Promise<LocalFileDetails> {
  const base: LocalFileDetails = { fileSize: file.size };
  if (typeof document === 'undefined' || typeof URL.createObjectURL !== 'function') {
    return Promise.resolve(base);
  }
  return new Promise((resolve) => {
    const video = document.createElement('video');
    let url: string | null = null;
    let done = false;
    const finish = (details: LocalFileDetails) => {
      if (done) return;
      done = true;
      window.clearTimeout(timer);
      video.removeAttribute('src');
      video.load();
      if (url) URL.revokeObjectURL(url);
      resolve(details);
    };
    const timer = window.setTimeout(() => finish(base), timeoutMs);
    video.preload = 'metadata';
    video.muted = true;
    video.onloadedmetadata = () => {
      const details: LocalFileDetails = { ...base };
      if (video.videoWidth > 0 && video.videoHeight > 0) {
        details.width = video.videoWidth;
        details.height = video.videoHeight;
      }
      if (Number.isFinite(video.duration) && video.duration > 0) {
        details.durationSeconds = Math.round(video.duration);
      }
      finish(details);
    };
    video.onerror = () => finish(base);
    try {
      url = URL.createObjectURL(file);
      video.src = url;
    } catch {
      finish(base);
    }
  });
}
