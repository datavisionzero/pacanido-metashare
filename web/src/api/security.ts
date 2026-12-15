import { apiRequest } from './client';
import { paths, withQuery } from './paths';
import type { Role, Session } from './types';
import type {
  AccountMember,
  AccountSecurity,
  BackupCodes,
  ChangePasswordRequest,
  CodeRecoveryRequest,
  DeletionPreview,
  DeletionResult,
  EmailRecoveryAccepted,
  IssuedRecoveryCode,
  MemberDetail,
  MemberList,
  MemberQuery,
  PasswordResetDone,
  RecoveryCodes,
  SecondFactorRequest,
  SignInStep,
  SuspendMemberRequest,
  TwoFactorEnrollment,
} from './securityTypes';

/** Whether POST /session asked for the second factor instead of starting the session. */
export function isSignInStep(value: Session | SignInStep): value is SignInStep {
  return 'step' in value;
}

/** Endpoints of account security and member management. Paths come from paths.ts. */
export const securityApi = {
  // ---- Sign-in ----
  /** The second sign-in step. The pending sign-in has no forgery token yet. */
  completeSecondFactor: (body: SecondFactorRequest) =>
    apiRequest<Session>('POST', paths.sessionSecondFactor, { body, anonymous: true }),

  // ---- Account security ----
  getSecurity: (signal?: AbortSignal) =>
    apiRequest<AccountSecurity>('GET', paths.accountSecurity, { signal }),
  changePassword: (body: ChangePasswordRequest) =>
    apiRequest<undefined>('PUT', paths.accountPassword, { body }),
  changeDisplayName: (displayName: string | null) =>
    apiRequest<AccountMember>('PUT', paths.accountDisplayName, { body: { displayName } }),
  generateRecoveryCodes: (currentPassword: string) =>
    apiRequest<RecoveryCodes>('POST', paths.accountRecoveryCodes, { body: { currentPassword } }),
  startEnrollment: (currentPassword: string) =>
    apiRequest<TwoFactorEnrollment>('POST', paths.twoFactorEnrollment, {
      body: { currentPassword },
    }),
  verifyEnrollment: (code: string) =>
    apiRequest<BackupCodes>('POST', paths.twoFactorEnrollmentVerify, { body: { code } }),
  disableTwoFactor: (currentPassword: string) =>
    apiRequest<undefined>('POST', paths.twoFactorDisable, { body: { currentPassword } }),
  regenerateBackupCodes: (currentPassword: string) =>
    apiRequest<BackupCodes>('POST', paths.twoFactorBackupCodes, { body: { currentPassword } }),

  // ---- Account deletion ----
  getDeletion: (signal?: AbortSignal) =>
    apiRequest<DeletionPreview>('GET', paths.accountDeletion, { signal }),
  requestDeletion: (currentPassword: string) =>
    apiRequest<DeletionResult>('POST', paths.accountDeletion, {
      body: { currentPassword, confirm: true },
    }),
  cancelDeletion: () => apiRequest<undefined>('POST', paths.accountDeletionCancel),

  // ---- Password recovery: no session, the same answer whether or not an account exists ----
  requestEmailReset: (username: string) =>
    apiRequest<EmailRecoveryAccepted>('POST', paths.recoveryEmail, {
      body: { username },
      anonymous: true,
    }),
  resetWithEmailToken: (token: string, newPassword: string) =>
    apiRequest<PasswordResetDone>('POST', paths.recoveryEmailReset, {
      body: { token, newPassword },
      anonymous: true,
    }),
  resetWithCode: (body: CodeRecoveryRequest) =>
    apiRequest<PasswordResetDone>('POST', paths.recoveryCode, { body, anonymous: true }),

  // ---- Administration: members ----
  listMembers: (query: MemberQuery, signal?: AbortSignal) =>
    apiRequest<MemberList>(
      'GET',
      withQuery(paths.adminMembers, {
        query: query.query?.trim(),
        role: query.role,
        status: query.status,
        page: query.page,
        pageSize: query.pageSize,
      }),
      { signal },
    ),
  getMember: (id: string, signal?: AbortSignal) =>
    apiRequest<MemberDetail>('GET', paths.adminMember(id), { signal }),
  changeRole: (id: string, role: Role) =>
    apiRequest<MemberDetail>('PUT', paths.adminMemberRole(id), { body: { role } }),
  suspend: (id: string, body: SuspendMemberRequest) =>
    apiRequest<MemberDetail>('POST', paths.adminMemberSuspension(id), { body }),
  liftSuspension: (id: string) =>
    apiRequest<MemberDetail>('DELETE', paths.adminMemberSuspension(id)),
  issueRecoveryCode: (id: string) =>
    apiRequest<IssuedRecoveryCode>('POST', paths.adminMemberRecoveryCode(id), {
      body: { identityVerified: true },
    }),
  resetTwoFactor: (id: string) =>
    apiRequest<MemberDetail>('POST', paths.adminMemberTwoFactorReset(id), {
      body: { identityVerified: true },
    }),
};
