/** The id of the control that edits a field of a record, for labels, focus, and error links. */
export function fieldId(ref: string, field: string): string {
  return `f-${ref}-${field}`.replace(/[^A-Za-z0-9_-]/g, '-');
}

export function sectionId(ref: string, group: string): string {
  return `s-${ref}-${group}`.replace(/[^A-Za-z0-9_-]/g, '-');
}

/** The id of one input of a correction of a published file version. */
export function correctionFieldId(ref: string, versionId: string, field: string): string {
  return fieldId(ref, `correction-${versionId}-${field}`);
}
