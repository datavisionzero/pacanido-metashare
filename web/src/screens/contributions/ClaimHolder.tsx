import { Link } from 'react-router';
import type { ClaimHolder } from '../../api';
import { recordPath, typeLabel } from '../../lib/records';

// Who holds an external ID that a proposal claims (decision record 0015). A published record is named and linked; an
// archived record shows only its ID and type; another member's open submission shows only that it is pending.

const STATE_TEXT: Partial<Record<string, string>> = {
  published: 'published',
  archived: 'archived',
};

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

/** The holder beside a claim issue, with a link to a published record. */
export function ClaimHolderNote({ holder }: { holder: ClaimHolder }) {
  if (holder.kind === 'pending_proposal') {
    return <span className="claim-holder text-secondary">Claimed by a pending proposal.</span>;
  }
  const type = holder.type ? typeLabel(holder.type) : 'Record';
  const published = holder.state === 'published';
  return (
    <span className="claim-holder text-secondary">
      Held by {type.toLowerCase()} <code>{holder.recordId}</code>
      {holder.state && ` · ${STATE_TEXT[holder.state] ?? holder.state}`}
      {published && holder.name && holder.recordId && holder.type && (
        <>
          {' · '}
          <Link to={recordPath(holder.type, holder.recordId)}>{holder.name}</Link>
        </>
      )}
    </span>
  );
}
