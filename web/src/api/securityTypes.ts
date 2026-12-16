// Types of the account security endpoints: the two-step sign-in, password recovery, recovery codes, two-factor
// authentication, account deletion, and member management for Administrators. The server omits null values, so
// optional fields may be absent or null. Codes and secrets in these types are shown once and never stored.

import type { Role } from './types';

// ---- Sign-in steps ----

/**
 * The step the browser must complete next, from the bootstrap. `two_factor_code` means a sign-in waits for the second
 * factor and there is no session yet; the others limit a signed-in session to that step.
 */
export type NextStep =
  | 'two_factor_code'
  | 'two_factor_enrollment'
  | 'email_verification'
  | 'acknowledgment'
  | 'deletion_pending';

/** The answer to a correct password when the account uses 2FA (202 from POST /session). */
export interface SignInStep {
  step: 'two_factor_code';
  expiresAt: string;
}

/** A TOTP code or a backup code. Send exactly one. */
export interface SecondFactorRequest {
  code?: string;
  backupCode?: string;
}

// ---- Account security ----

export type TwoFactorPolicy =
  'optional' | 'privileged_accounts' | 'trusted_accounts' | 'all_accounts';

export interface TwoFactorStatus {
  enabled: boolean;
  enabledAt?: string | null;
  /** The share's policy or an Administrator's reset requires 2FA for this account. */
  required: boolean;
  /** The member may turn 2FA off themselves. */
  mayDisable: boolean;
  enrollmentPending: boolean;
  backupCodesRemaining: number;
  policy: TwoFactorPolicy;
}

export interface AccountSecurity {
  twoFactor: TwoFactorStatus;
  recoveryCodesRemaining: number;
}

/** A started enrollment: shown once so the member can add the account to an authenticator app. */
export interface TwoFactorEnrollment {
  secret: string;
  otpauthUri: string;
  digits: number;
  periodSeconds: number;
}

export interface BackupCodes {
  backupCodes: string[];
}

export interface RecoveryCodes {
  recoveryCodes: string[];
}

export interface ChangePasswordRequest {
  currentPassword: string;
  newPassword: string;
}

/** The member as PUT /account/display-name returns it. */
export interface AccountMember {
  id: string;
  username: string;
  displayName?: string | null;
  role: Role;
}

// ---- Account deletion ----

export interface DeletionPreview {
  /** active or deletion_pending. */
  status: string;
  graceDays: number;
  /** When deletion becomes final if confirmed now, or the scheduled time while pending. */
  finalAt: string;
  /** A grace period of zero: confirmation deletes the account at once. */
  immediate: boolean;
  removed: string[];
  remains: string[];
  publishedRevisions: number;
  /** Why deletion cannot be requested now, such as last_administrator. */
  blocked?: string | null;
}

export interface DeletionResult {
  status: 'deletion_pending' | 'deleted';
  finalAt?: string | null;
}

// ---- Password recovery (anonymous) ----

export interface EmailRecoveryAccepted {
  accepted: boolean;
}

export interface CodeRecoveryRequest {
  username: string;
  code: string;
  newPassword: string;
}

export interface PasswordResetDone {
  reset: boolean;
}

// ---- Administration: members ----

export type MemberStatus = 'active' | 'suspended' | 'deletion_pending';

export interface Suspension {
  since: string;
  /** Absent while the suspension lasts until an Administrator lifts it. */
  until?: string | null;
}

export interface MemberListItem {
  id: string;
  username: string;
  /** The current profile picture; absent while pictures are off, without a picture, or while it is hidden. */
  pictureImageId?: string | null;
  displayName?: string | null;
  role: Role;
  status: MemberStatus;
  createdAt: string;
  lastSignInAt?: string | null;
  twoFactorEnabled: boolean;
  suspension?: Suspension | null;
  deletionFinalAt?: string | null;
}

export interface MemberList {
  items: MemberListItem[];
  total: number;
  page: number;
  pageSize: number;
}

export interface MemberQuery {
  query?: string;
  role?: Role | '';
  status?: MemberStatus | '';
  page?: number;
  pageSize?: number;
}

export interface MemberDetail {
  id: string;
  username: string;
  /** The current profile picture; absent while pictures are off, without a picture, or while it is hidden. */
  pictureImageId?: string | null;
  displayName?: string | null;
  role: Role;
  status: MemberStatus;
  email?: string | null;
  emailVerified: boolean;
  createdAt: string;
  lastSignInAt?: string | null;
  passwordChangedAt: string;
  twoFactorEnabled: boolean;
  twoFactorRequired: boolean;
  activeApiKeys: number;
  suspension?: Suspension | null;
  deletionFinalAt?: string | null;
  /**
   * The self-service recovery the member still has: a verified address while the share sends recovery email, or
   * unused personal recovery codes. While one exists, Administrators cannot issue a recovery code.
   */
  selfServiceRecovery?: 'email' | 'recovery_codes' | null;
}

export type OpenSubmissionsPolicy = 'close' | 'keep';

export interface SuspendMemberRequest {
  /** ISO time; null suspends until lifted. */
  until: string | null;
  openSubmissions: OpenSubmissionsPolicy;
  revokeApiKeys: boolean;
}

/** A temporary recovery code, shown once to the Administrator. */
export interface IssuedRecoveryCode {
  code: string;
  expiresAt: string;
}
