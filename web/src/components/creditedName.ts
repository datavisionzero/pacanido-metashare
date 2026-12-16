import { roleLabel } from '../app/roles';
import type { CreditedMember } from './MemberName';

/** A credit as plain text, for titles and sentences: "carla (Contributor)" while the role is credited, else "carla". */
export function creditedName(member: CreditedMember): string {
  return member.role ? `${member.username} (${roleLabel(member.role)})` : member.username;
}
