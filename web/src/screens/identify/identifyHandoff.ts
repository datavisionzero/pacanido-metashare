import type { ProposedVersionInput } from '../../api';

// When a Contributor chooses to propose a new video for a file without a published match, the
// calculated OSHash moves to Add → Video in memory only: never through the URL, history state, or
// browser storage. Add takes it once; reloading the page or leaving the flow forgets it.

let pending: ProposedVersionInput | null = null;

export function handOffVersion(version: ProposedVersionInput): void {
  pending = version;
}

/** The file version handed over from Identify a video, if any. */
export function peekHandedOffVersion(): ProposedVersionInput | null {
  return pending;
}

/** Forgets the handed-over version once the editor has taken it over. */
export function clearHandedOffVersion(): void {
  pending = null;
}

// A search field that recognizes an OSHash hands it to Identify a video the same way: in memory
// only, taken once by the next Identify page, and gone after a reload.

let pendingHash: string | null = null;

export function handOffHash(oshash: string): void {
  pendingHash = oshash;
}

/** The OSHash handed over from a search field, if any. */
export function peekHandedOffHash(): string | null {
  return pendingHash;
}

/** Forgets the handed-over OSHash once Identify a video has taken it over. */
export function clearHandedOffHash(): void {
  pendingHash = null;
}
