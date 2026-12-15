import type { ProposalItem } from '../../api';

// When a new proposal is saved for the first time, the editor moves to the draft's address. The
// open work moves with it in memory only, so changes typed during the first save are not lost.
// Nothing is written to browser storage or history state.

export interface EditorHandoff {
  items: ProposalItem[];
  focusRef?: string;
}

const handoffs = new Map<string, EditorHandoff>();

export function handOff(draftId: string, handoff: EditorHandoff): void {
  handoffs.set(draftId, handoff);
}

/** The work handed to this draft's editor, if any. */
export function peekHandoff(draftId: string): EditorHandoff | null {
  return handoffs.get(draftId) ?? null;
}

/** Forgets the handoff once the editor has taken it over. */
export function clearHandoff(draftId: string): void {
  handoffs.delete(draftId);
}
