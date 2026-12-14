import type { ReactNode } from 'react';
import type { Role } from '../api';
import { PermissionState } from '../components';
import { hasRole } from './roles';
import { useSignedInMember } from './useSession';

/**
 * Shows a permission restriction instead of the page when the role cannot open it.
 * This is a courtesy: the server still rejects every request the role is not allowed to make.
 */
export function RequireRole({ role, children }: { role: Role; children: ReactNode }) {
  const member = useSignedInMember();
  if (!hasRole(member.role, role)) return <PermissionState />;
  return children;
}
