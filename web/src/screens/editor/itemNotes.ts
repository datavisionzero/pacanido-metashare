import type { FileVersion, ProposalItem } from '../../api';
import { GALLERY_FIELD } from '../../lib/artwork';
import { creditsValue, fieldsOf, listValue, type Credit } from '../../lib/recordSchema';

/**
 * Where the editor shows a targeted comment on one item. Item keys follow the comparison: an image ID of the gallery, a
 * linked record ID, a credit as `role:personId`, the OSHash of a file version, the ID of a deleted published version,
 * and a version correction as `versionId` or `versionId.field`.
 */

/** The fields whose comments the file versions part of the editor shows. */
export const VERSION_FIELDS = ['versions', 'removedVersions', 'versionCorrections'] as const;

export function creditKey(credit: Credit): string {
  return `${credit.role}:${credit.personId}`;
}

/** Whether an item comment is about this published version: its OSHash, its deletion, or a correction of it. */
export function isAboutPublishedVersion(
  version: FileVersion,
  item: string,
  field: string,
): boolean {
  if (field === 'versions') return item === version.oshash;
  if (field === 'removedVersions') return item === version.id;
  return (
    field === 'versionCorrections' && (item === version.id || item.startsWith(`${version.id}.`))
  );
}

/** Whether a field control shows this item with its comments: a linked record, a credit, or a gallery image. */
export function shownByControl(item: ProposalItem, field: string, key: string): boolean {
  if (field === GALLERY_FIELD && item.type === 'video')
    return listValue(item.document, field).includes(key);
  const kind = fieldsOf(item.type).find((spec) => spec.name === field)?.kind;
  if (kind === 'credits')
    return creditsValue(item.document).some((credit) => creditKey(credit) === key);
  return kind === 'referenceList' && listValue(item.document, field).includes(key);
}

/** Whether the file versions part shows this item with its comments: a proposed or a published version. */
export function shownByVersions(
  item: ProposalItem,
  published: readonly FileVersion[],
  field: string,
  key: string,
): boolean {
  if (field === 'versions' && (item.versions ?? []).some((version) => version.oshash === key))
    return true;
  return (
    item.action === 'edit' &&
    published.some((version) => isAboutPublishedVersion(version, key, field))
  );
}
