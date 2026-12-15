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
  const next: ProposalItem = { ...item };
  if (current.size > 0) next.removedVersions = [...current];
  else delete next.removedVersions;
  return next;
}
