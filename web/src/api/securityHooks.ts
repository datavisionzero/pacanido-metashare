import { BATCH_SIZE, usePagedList } from './usePagedList';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { startSession, useApplySession, useApplyStartedSession } from './hooks';
import { queryKeys } from './queryKeys';
import { securityApi } from './security';
import type { Bootstrap, Role } from './types';
import type {
  ChangePasswordRequest,
  CodeRecoveryRequest,
  MemberDetail,
  MemberQuery,
  SecondFactorRequest,
  SuspendMemberRequest,
} from './securityTypes';

// Mutations that carry a password, a code, or return a secret keep nothing in the mutation cache (gcTime 0). The
// screens hold one-time codes in component state only, until the member dismisses them.

/** Reloads the bootstrap, which carries the member's access state and the next step. */
export function useRefreshBootstrap() {
  const queryClient = useQueryClient();
  return () => queryClient.invalidateQueries({ queryKey: queryKeys.bootstrap });
}

// ---- Sign-in ----

export function useCompleteSecondFactor() {
  const apply = useApplyStartedSession();
  return useMutation({
    mutationFn: startSession((body: SecondFactorRequest) => securityApi.completeSecondFactor(body)),
    meta: { ignoreUnauthorized: true },
    gcTime: 0,
    onSuccess: apply,
  });
}

// ---- Account security ----

export function useAccountSecurity() {
  return useQuery({
    queryKey: queryKeys.accountSecurity,
    queryFn: ({ signal }) => securityApi.getSecurity(signal),
  });
}

function useInvalidateSecurity() {
  const queryClient = useQueryClient();
  return () => queryClient.invalidateQueries({ queryKey: queryKeys.accountSecurity });
}

export function useChangePassword() {
  return useMutation({
    mutationFn: (body: ChangePasswordRequest) => securityApi.changePassword(body),
    gcTime: 0,
  });
}

export function useChangeDisplayName() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (displayName: string | null) => securityApi.changeDisplayName(displayName),
    onSuccess: (member) => {
      // The header and the account menu read the member from the bootstrap.
      queryClient.setQueryData<Bootstrap>(queryKeys.bootstrap, (current) =>
        current?.session
          ? {
              ...current,
              session: {
                ...current.session,
                member: { ...current.session.member, displayName: member.displayName ?? null },
              },
            }
          : current,
      );
      void queryClient.invalidateQueries({ queryKey: queryKeys.account });
    },
  });
}

export function useGenerateRecoveryCodes() {
  const invalidate = useInvalidateSecurity();
  return useMutation({
    mutationFn: (currentPassword: string) => securityApi.generateRecoveryCodes(currentPassword),
    gcTime: 0,
    onSuccess: () => void invalidate(),
  });
}

export function useStartEnrollment() {
  return useMutation({
    mutationFn: (currentPassword: string) => securityApi.startEnrollment(currentPassword),
    meta: { ignoreUnauthorized: true },
    gcTime: 0,
  });
}

/**
 * Activates 2FA. The bootstrap is not reloaded here: a member whose enrollment was mandatory would leave the step,
 * and the backup codes with it, before saving them. The screen reloads it when the member continues.
 */
export function useVerifyEnrollment() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (code: string) => securityApi.verifyEnrollment(code),
    gcTime: 0,
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: queryKeys.accountSecurity }),
  });
}

export function useDisableTwoFactor() {
  const invalidate = useInvalidateSecurity();
  return useMutation({
    mutationFn: (currentPassword: string) => securityApi.disableTwoFactor(currentPassword),
    gcTime: 0,
    onSuccess: () => void invalidate(),
  });
}

export function useRegenerateBackupCodes() {
  const invalidate = useInvalidateSecurity();
  return useMutation({
    mutationFn: (currentPassword: string) => securityApi.regenerateBackupCodes(currentPassword),
    gcTime: 0,
    onSuccess: () => void invalidate(),
  });
}

// ---- Account deletion ----

export function useDeletionPreview(enabled = true) {
  return useQuery({
    queryKey: queryKeys.accountDeletion,
    queryFn: ({ signal }) => securityApi.getDeletion(signal),
    enabled,
  });
}

/**
 * Forgets the session in this browser after the server ended it, as a sign-out does: the app leaves the signed-in
 * shell and every cached member resource is dropped.
 */
export function useEndLocalSession() {
  const queryClient = useQueryClient();
  const applySession = useApplySession();
  return () => {
    applySession(null);
    queryClient.removeQueries({
      predicate: (query) => query.queryKey[0] !== queryKeys.bootstrap[0],
    });
  };
}

/**
 * Requests deletion. The server ends every session at once; the screen navigates to the sign-in page with a notice
 * and then calls useEndLocalSession.
 */
export function useRequestDeletion() {
  return useMutation({
    mutationFn: (currentPassword: string) => securityApi.requestDeletion(currentPassword),
    gcTime: 0,
  });
}

export function useCancelDeletion() {
  const refreshBootstrap = useRefreshBootstrap();
  return useMutation({
    mutationFn: () => securityApi.cancelDeletion(),
    // A suspended account loses the session once the deletion no longer shields it; the bootstrap shows sign-in.
    onSettled: () => void refreshBootstrap(),
  });
}

// ---- Password recovery ----

export function useRequestEmailReset() {
  return useMutation({
    mutationFn: (username: string) => securityApi.requestEmailReset(username),
    meta: { ignoreUnauthorized: true },
    gcTime: 0,
  });
}

export function useResetWithEmailToken() {
  return useMutation({
    mutationFn: ({ token, newPassword }: { token: string; newPassword: string }) =>
      securityApi.resetWithEmailToken(token, newPassword),
    meta: { ignoreUnauthorized: true },
    gcTime: 0,
  });
}

export function useResetWithCode() {
  return useMutation({
    mutationFn: (body: CodeRecoveryRequest) => securityApi.resetWithCode(body),
    meta: { ignoreUnauthorized: true },
    gcTime: 0,
  });
}

// ---- Administration: members ----

export function useMembers(query: MemberQuery) {
  return usePagedList(queryKeys.memberList(query), (page, signal) =>
    securityApi.listMembers({ ...query, page, pageSize: BATCH_SIZE }, signal),
  );
}

export function useMember(id: string) {
  return useQuery({
    queryKey: queryKeys.member(id),
    queryFn: ({ signal }) => securityApi.getMember(id, signal),
  });
}

/** Stores the member returned by a change and refreshes the lists and the audit log. */
function useApplyMember() {
  const queryClient = useQueryClient();
  return (member: MemberDetail) => {
    queryClient.setQueryData(queryKeys.member(member.id), member);
    void queryClient.invalidateQueries({ queryKey: [...queryKeys.members, 'list'] });
    void queryClient.invalidateQueries({ queryKey: queryKeys.auditAll });
  };
}

/** After a refused change, show the latest state of the member, which may have changed meanwhile. */
function useRefreshMember() {
  const queryClient = useQueryClient();
  return (id: string) => {
    void queryClient.invalidateQueries({ queryKey: queryKeys.member(id) });
    void queryClient.invalidateQueries({ queryKey: queryKeys.auditAll });
  };
}

export function useChangeRole() {
  const apply = useApplyMember();
  const refresh = useRefreshMember();
  const refreshBootstrap = useRefreshBootstrap();
  return useMutation({
    mutationFn: ({ id, role }: { id: string; role: Role }) => securityApi.changeRole(id, role),
    onSuccess: (member) => {
      apply(member);
      // The Administrator may have changed their own role.
      void refreshBootstrap();
    },
    onError: (_error, { id }) => refresh(id),
  });
}

export function useSuspendMember() {
  const apply = useApplyMember();
  const refresh = useRefreshMember();
  return useMutation({
    mutationFn: ({ id, request }: { id: string; request: SuspendMemberRequest }) =>
      securityApi.suspend(id, request),
    onSuccess: apply,
    onError: (_error, { id }) => refresh(id),
  });
}

export function useLiftSuspension() {
  const apply = useApplyMember();
  const refresh = useRefreshMember();
  return useMutation({
    mutationFn: (id: string) => securityApi.liftSuspension(id),
    onSuccess: apply,
    onError: (_error, id) => refresh(id),
  });
}

export function useIssueRecoveryCode() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => securityApi.issueRecoveryCode(id),
    // The code is shown once; keep it out of the mutation cache.
    gcTime: 0,
    onSettled: () => void queryClient.invalidateQueries({ queryKey: queryKeys.auditAll }),
  });
}

export function useResetMemberTwoFactor() {
  const apply = useApplyMember();
  const refresh = useRefreshMember();
  return useMutation({
    mutationFn: (id: string) => securityApi.resetTwoFactor(id),
    onSuccess: apply,
    onError: (_error, id) => refresh(id),
  });
}
