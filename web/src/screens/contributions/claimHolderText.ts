import type { ClaimHolder } from '../../api';
import { typeLabel } from '../../lib/records';

export const HOLDER_STATE_TEXT: Partial<Record<string, string>> = {
  published: 'published',
  archived: 'archived',
};

const STATE_TEXT = HOLDER_STATE_TEXT;

/** The holder as one short sentence, for places that show plain text such as a field message. */
export function holderText(holder: ClaimHolder): string {
  if (holder.kind === 'pending_proposal') return 'Claimed by a pending proposal.';
  const type = holder.type ? typeLabel(holder.type) : 'Record';
  const state = STATE_TEXT[holder.state ?? ''] ?? holder.state ?? '';
  if (holder.state === 'published' && holder.name) {
    return `Held by ${type.toLowerCase()} ${holder.recordId ?? ''} (${state}): ${holder.name}.`;
  }
  return `Held by ${state ? `${state} ` : ''}${type.toLowerCase()} ${holder.recordId ?? ''}.`;
}
