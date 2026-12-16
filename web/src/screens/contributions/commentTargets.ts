import type { ProposalItem } from '../../api';
import { imageFieldsOf } from '../../lib/artwork';
import { creditsValue, fieldsOf, listValue } from '../../lib/recordSchema';
import { describeItem, type NameLookup } from './values';

export interface TargetOption {
  value: string;
  label: string;
}

/**
 * The fields a comment can be about: the changed fields first, then every other field the record has a value for, its
 * images, and its new file versions. The server accepts exactly the fields of the record type and the proposal's own
 * members, so the list never offers anything else.
 */
export function commentFields(
  item: ProposalItem | undefined,
  changed: readonly string[],
): string[] {
  const fields = [...changed];
  const add = (field: string) => {
    if (!fields.includes(field)) fields.push(field);
  };
  if (!item) return fields;
  for (const spec of fieldsOf(item.type)) {
    if (hasValue(item.document[spec.name])) add(spec.name);
  }
  for (const spec of imageFieldsOf(item.type)) {
    if (hasValue(item.document[spec.name])) add(spec.name);
  }
  if (item.versions && item.versions.length > 0) add('versions');
  return fields;
}

/**
 * The items of a collection field a comment can name: a linked record, a credit, an image of the gallery, or a new
 * file version. The keys are the ones the comparison uses for the same items, so a comment shows beside its item.
 */
export function commentItems(
  item: ProposalItem | undefined,
  field: string,
  nameOf: NameLookup,
): TargetOption[] {
  if (!item || !field) return [];
  if (field === 'versions') {
    return (item.versions ?? []).map((version) => ({
      value: version.oshash,
      label: describeItem(field, version.oshash, nameOf),
    }));
  }
  if (field === 'credits') {
    return creditsValue(item.document).map((credit) => {
      const key = `${credit.role}:${credit.personId}`;
      return { value: key, label: describeItem(field, key, nameOf) };
    });
  }
  const spec = fieldsOf(item.type).find((entry) => entry.name === field);
  const image = imageFieldsOf(item.type).find((entry) => entry.name === field);
  if (spec?.kind === 'referenceList' || image?.kind === 'imageList') {
    return listValue(item.document, field).map((key) => ({
      value: key,
      label: describeItem(field, key, nameOf),
    }));
  }
  return [];
}

function hasValue(value: unknown): boolean {
  if (value === null || value === undefined || value === '') return false;
  return !Array.isArray(value) || value.length > 0;
}
