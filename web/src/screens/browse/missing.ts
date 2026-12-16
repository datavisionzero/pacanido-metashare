import { fieldLabel } from '../../lib/records';

/** In the incomplete view: what the record still lacks before it meets the share's requirements. */
export function missingText(missing?: readonly string[] | null): string | null {
  if (!missing || missing.length === 0) return null;
  return `Missing: ${missing.map((field) => (field === 'versions' ? 'OSHash' : fieldLabel(field))).join(', ')}`;
}
