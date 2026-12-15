import { withoutCorrection } from '../../lib/versionCorrections';
import type { ProposalItem } from '../../api';

/** The item with the published version marked for deletion or not. An empty list is left out. */
export function withRemovedVersion(
  item: ProposalItem,
  versionId: string,
  remove: boolean,
): ProposalItem {
  const current = new Set(item.removedVersions ?? []);
  if (remove) current.add(versionId);
  else current.delete(versionId);
  // A deleted version cannot also be corrected: deleting it drops its correction.
  const next: ProposalItem = remove ? withoutCorrection(item, versionId) : { ...item };
  if (current.size > 0) next.removedVersions = [...current];
  else delete next.removedVersions;
  return next;
}
