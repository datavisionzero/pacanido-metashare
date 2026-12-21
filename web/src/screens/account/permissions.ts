import type { ApiKeyPermission, Role } from '../../api';
import { hasRole } from '../../app/roles';

export interface PermissionInfo {
  id: ApiKeyPermission;
  label: string;
  description: string;
  /** The lowest role that can use this permission. The server checks it again on every request. */
  minRole: Role;
}

// The vision's API key permission table, in the member's words. The server decides what a role may select and
// intersects every key with the owner's current role on each request.
export const PERMISSIONS: readonly PermissionInfo[] = [
  {
    id: 'read',
    label: 'Read',
    description:
      'Download the profile and published hash index, look up files by OSHash, browse and search the catalog, and read published records and approved artwork.',
    minRole: 'reader',
  },
  {
    id: 'confirm',
    label: 'Confirm',
    description:
      'Confirm OSHash matches, send automatic file observations when enabled, add missing technical details with your consent, and report incorrect matches.',
    minRole: 'reader',
  },
  {
    id: 'contribute',
    label: 'Contribute',
    description:
      'Submit new records and proposed edits, add OSHashes and file versions, and request reassignment, archival, or reactivation.',
    minRole: 'contributor',
  },
  {
    id: 'manage_submissions',
    label: 'Manage submissions',
    description:
      'Manage your drafts, follow your submissions, read and reply to feedback, and withdraw submissions. Sending a revised proposal also needs Contribute.',
    minRole: 'contributor',
  },
];

/** What a key can never do, whatever the owner's role. */
export const KEY_BOUNDARY =
  'Keys never review other members’ submissions, resolve reports, merge records, or administer the share, even for Moderators and Administrators.';

export interface Recommendation {
  application: string;
  permissions: ApiKeyPermission[];
}

/** The vision's recommended permissions per kind of application. */
export const RECOMMENDATIONS: readonly Recommendation[] = [
  { application: 'pacanido library', permissions: ['read'] },
  { application: 'Source with automatic match observations', permissions: ['read', 'confirm'] },
  { application: 'Confirming or reporting matches', permissions: ['read', 'confirm'] },
  {
    application: 'Editor that submits and follows proposals',
    permissions: ['read', 'contribute', 'manage_submissions'],
  },
];

export function permissionsFor(role: Role): PermissionInfo[] {
  return PERMISSIONS.filter((permission) => hasRole(role, permission.minRole));
}

/** Whether a role may select every permission of a list. */
export function allowedFor(role: Role, permissions: readonly ApiKeyPermission[]): boolean {
  const allowed = permissionsFor(role).map((permission) => permission.id);
  return permissions.every((id) => allowed.includes(id));
}

export function permissionLabel(id: ApiKeyPermission): string {
  return PERMISSIONS.find((permission) => permission.id === id)?.label ?? id;
}

/** Labels in the table's order, for example "Read, Contribute, Manage submissions". */
export function permissionList(ids: readonly ApiKeyPermission[]): string {
  return PERMISSIONS.filter((permission) => ids.includes(permission.id))
    .map((permission) => permission.label)
    .join(', ');
}

/** A note for selections that cannot do what the member probably wants. */
export function selectionNote(ids: readonly ApiKeyPermission[]): string | null {
  if (ids.includes('manage_submissions') && !ids.includes('contribute')) {
    return 'Without Contribute this key can follow and withdraw submissions but cannot send revised proposals.';
  }
  if (ids.length > 0 && !ids.includes('read')) {
    return 'Without Read this key cannot look up files or browse the catalog, so it cannot connect a pacanido library.';
  }
  return null;
}
