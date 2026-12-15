import { describe, expect, it } from 'vitest';
import {
  computeOshash,
  isOshash,
  OSHASH_BLOCK_BYTES,
  OSHASH_MIN_BYTES,
  OshashError,
  oshashFromBlocks,
} from './oshash';

// Expected values were computed independently with a short Python implementation of the
// OpenSubtitles definition (size plus little-endian 64-bit words of the first and last 64 KiB).

function bytes(size: number, at: (index: number) => number): Uint8Array<ArrayBuffer> {
  const data = new Uint8Array(size);
  for (let i = 0; i < size; i++) data[i] = at(i);
  return data;
}

describe('computeOshash', () => {
  it('matches known vectors', async () => {
    const cases: [Uint8Array<ArrayBuffer>, string][] = [
      [new Uint8Array(131_072), '0000000000020000'],
      [bytes(131_072, () => 0xff), '000000000001c000'],
      [bytes(200_000, (i) => i % 251), 'e19d5212c9812cd6'],
      [bytes(131_072, (i) => (i * 7 + 3) % 256), '60a0df1f5fa1c000'],
      [bytes(1_000_003, (i) => (i * 31) % 256), '3f7fc000408ee243'],
    ];
    for (const [data, expected] of cases) {
      const hash = await computeOshash(new Blob([data]));
      expect(hash).toBe(expected);
      expect(isOshash(hash)).toBe(true);
    }
  });

  it('accepts exactly the minimum size and rejects one byte less', async () => {
    expect(OSHASH_MIN_BYTES).toBe(131_072);
    await expect(computeOshash(new Blob([new Uint8Array(OSHASH_MIN_BYTES)]))).resolves.toBe(
      '0000000000020000',
    );
    const small = computeOshash(new Blob([new Uint8Array(OSHASH_MIN_BYTES - 1)]));
    await expect(small).rejects.toBeInstanceOf(OshashError);
    await expect(small).rejects.toMatchObject({ reason: 'too_small' });
    await expect(computeOshash(new Blob([]))).rejects.toMatchObject({ reason: 'too_small' });
  });

  it('reads only the first and last block and reports progress', async () => {
    const reads: [number, number][] = [];
    const size = 5_000_000;
    const data = bytes(size, (i) => (i * 31) % 256);
    const blob = new Blob([data]);
    const tracked = {
      size,
      slice: (start: number, end: number) => {
        reads.push([start, end]);
        return blob.slice(start, end);
      },
    } as unknown as Blob;
    const progress: number[] = [];
    const hash = await computeOshash(tracked, { onProgress: (p) => progress.push(p.read) });
    expect(hash).toBe(await computeOshash(blob));
    expect(reads).toEqual([
      [0, OSHASH_BLOCK_BYTES],
      [size - OSHASH_BLOCK_BYTES, size],
    ]);
    expect(progress).toEqual([0, OSHASH_BLOCK_BYTES, 2 * OSHASH_BLOCK_BYTES]);
  });

  it('turns a read failure into an unreadable error, never a hash', async () => {
    const broken = {
      size: 200_000,
      slice: () => ({
        arrayBuffer: () => Promise.reject(new DOMException('gone', 'NotReadableError')),
      }),
    } as unknown as Blob;
    await expect(computeOshash(broken)).rejects.toMatchObject({ reason: 'unreadable' });
  });

  it('stops when cancelled', async () => {
    const controller = new AbortController();
    controller.abort();
    await expect(
      computeOshash(new Blob([new Uint8Array(OSHASH_MIN_BYTES)]), { signal: controller.signal }),
    ).rejects.toMatchObject({ name: 'AbortError' });
  });

  it('rejects blocks of the wrong length', () => {
    expect(() => oshashFromBlocks(200_000, new ArrayBuffer(10), new ArrayBuffer(10))).toThrow(
      OshashError,
    );
  });
});
