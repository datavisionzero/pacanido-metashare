import type { InvitableRole, Role } from '../api';

// Role order mirrors the vision: each role includes the permissions of the roles before it.
// The server enforces every permission. The client only uses this to hide destinations.
const ORDER: readonly Role[] = [
  'reader',
  'contributor',
  'trusted_contributor',
  'moderator',
  'administrator',
];

export const ROLE_LABELS: Record<Role, string> = {
  reader: 'Reader',
  contributor: 'Contributor',
  trusted_contributor: 'Trusted Contributor',
  moderator: 'Moderator',
  administrator: 'Administrator',
};

export const INVITABLE_ROLES: readonly InvitableRole[] = [
  'reader',
  'contributor',
  'trusted_contributor',
];

export function hasRole(role: Role | undefined, minimum: Role): boolean {
  if (!role) return false;
  return ORDER.indexOf(role) >= ORDER.indexOf(minimum);
}

export function roleLabel(role: Role): string {
  return ROLE_LABELS[role];
}
