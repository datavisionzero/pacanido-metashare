import type { ApiKeyPermission, Role } from '../../api';
import { hasRole } from '../../app/roles';

export interface PermissionInfo {
  id: ApiKeyPermission;
  label: string;
  description: string;
  /** The lowest role that can use this permission. */
  minRole: Role;
}

// One-line explanations from the vision's API key permission table.
export const PERMISSIONS: readonly PermissionInfo[] = [
  {
    id: 'read',
    label: 'Read',
    description: 'Look up files, browse and search the catalog, and load approved artwork.',
    minRole: 'reader',
  },
  {
    id: 'confirm',
    label: 'Confirm',
    description: 'Confirm OSHash matches and report incorrect matches.',
    minRole: 'reader',
  },
  {
    id: 'contribute',
    label: 'Contribute',
    description: 'Submit new records and edits, and add OSHashes and file versions.',
    minRole: 'contributor',
  },
  {
    id: 'manage_submissions',
    label: 'Manage submissions',
    description: 'Manage your drafts, follow submissions, reply to feedback, and withdraw them.',
    minRole: 'contributor',
  },
];

export function permissionsFor(role: Role): PermissionInfo[] {
  return PERMISSIONS.filter((permission) => hasRole(role, permission.minRole));
}

export function permissionLabel(id: ApiKeyPermission): string {
  return PERMISSIONS.find((permission) => permission.id === id)?.label ?? id;
}
