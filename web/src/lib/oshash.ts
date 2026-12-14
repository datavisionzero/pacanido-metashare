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
