import { roleLabel } from '../app/roles';
import type { CreditedMember } from './MemberName';

/**
 * A credit as plain text, for titles, sentences, and labels: "carla (Contributor)" while the role is credited, else
 * "carla". Without a member it returns `fallback`.
 */
export function creditedName(member: CreditedMember): string;
export function creditedName(member: CreditedMember | null | undefined, fallback: string): string;
export function creditedName(member: CreditedMember | null | undefined, fallback = ''): string {
  if (!member) return fallback;
  return member.role ? `${member.username} (${roleLabel(member.role)})` : member.username;
}
