import { usePagedList } from './usePagedList';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { setCsrfToken } from './client';
import { api } from './endpoints';
import { isSignInStep } from './security';
import { queryKeys } from './queryKeys';
import type {
  Bootstrap,
  CreateApiKeyRequest,
  CreateInvitationRequest,
  RegistrationRequest,
  Session,
  SetupRequest,
  SignInRequest,
} from './types';
import type { SignInStep } from './securityTypes';

// ---- Bootstrap and session ----

export function useBootstrap() {
  return useQuery({
    queryKey: queryKeys.bootstrap,
    queryFn: async ({ signal }) => {
      const bootstrap = await api.getBootstrap(signal);
      setCsrfToken(bootstrap.session?.csrfToken ?? null);
      return bootstrap;
    },
    staleTime: Infinity,
  });
}

/** Stores a new session in memory and in the bootstrap cache so the shell renders at once. */
export function useApplySession() {
  const queryClient = useQueryClient();
  return (session: Session | null) => {
    setCsrfToken(session?.csrfToken ?? null);
    queryClient.setQueryData<Bootstrap>(queryKeys.bootstrap, (current) => {
      if (!current) return current;
      // Without a session no step remains, including a sign-in that waited for the second factor.
      return session
        ? { ...current, session }
        : { ...current, session, nextStep: null, signIn: null };
    });
  };
}

/**
 * A new session, or a sign-in that waits for the second factor, with the bootstrap read right after it. The bootstrap
 * is null when that read failed.
 */
export interface StartedSession {
  session: Session | null;
  step: SignInStep | null;
  bootstrap: Bootstrap | null;
}

/**
 * Starts a session and reads the bootstrap before the app switches to the signed-in shell, so a member who must
 * enter a second factor, verify an address, or acknowledge a document lands on that step at once. The session and
 * the fresh bootstrap are stored together in onSuccess, in the same batch as the caller's own callbacks.
 */
export function startSession<T>(start: (body: T) => Promise<Session | SignInStep>) {
  return async (body: T): Promise<StartedSession> => {
    const result = await start(body);
    const step = isSignInStep(result) ? result : null;
    const session = step ? null : (result as Session);
    setCsrfToken(session?.csrfToken ?? null);
    const bootstrap = await api.getBootstrap().catch(() => null);
    return { session, step, bootstrap };
  };
}

export function useApplyStartedSession() {
  const queryClient = useQueryClient();
  return ({ session, step, bootstrap }: StartedSession) => {
    setCsrfToken(session?.csrfToken ?? null);
    queryClient.setQueryData<Bootstrap>(queryKeys.bootstrap, (current) => {
      const base = bootstrap ?? current;
      if (!base) return base;
      if (session) return { ...base, session: bootstrap?.session ?? session };
      // The password was right and the second factor is still missing: there is no session yet.
      return {
        ...base,
        session: null,
        nextStep: 'two_factor_code',
        signIn: bootstrap?.signIn ?? step,
      };
    });
  };
}

export function useSignIn() {
  const apply = useApplyStartedSession();
  return useMutation({
    mutationFn: startSession((body: SignInRequest) => api.signIn(body)),
    meta: { ignoreUnauthorized: true },
    onSuccess: apply,
  });
}

export function useSignOut() {
  const queryClient = useQueryClient();
  const applySession = useApplySession();
  return useMutation({
    mutationFn: () => api.signOut(),
    meta: { ignoreUnauthorized: true },
    onSettled: () => {
      // End the session first so the app leaves the signed-in shell, then drop every cached member
      // resource. The bootstrap query stays in place: replacing it would detach mounted observers.
      applySession(null);
      queryClient.removeQueries({
        predicate: (query) => query.queryKey[0] !== queryKeys.bootstrap[0],
      });
    },
  });
}

export function useSetup() {
  return useMutation({
    mutationFn: (body: SetupRequest) => api.completeSetup(body),
    meta: { ignoreUnauthorized: true },
    gcTime: 0,
  });
}

export function useInvitationInspection(token: string | null) {
  return useQuery({
    queryKey: queryKeys.invitationInspection(token ?? ''),
    queryFn: () => api.inspectInvitation(token ?? ''),
    enabled: token !== null && token !== '',
    staleTime: Infinity,
    gcTime: 0,
    retry: false,
  });
}

export function useRegister() {
  const apply = useApplyStartedSession();
  return useMutation({
    mutationFn: startSession((body: RegistrationRequest) => api.register(body)),
    meta: { ignoreUnauthorized: true },
    gcTime: 0,
    onSuccess: apply,
  });
}

// ---- Administration: invitations ----

export function useInvitations() {
  return usePagedList(queryKeys.invitations, (page, signal) => api.listInvitations(signal, page));
}

export function useCreateInvitation() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (body: CreateInvitationRequest) => api.createInvitation(body),
    // The link is shown once; do not keep it in the mutation cache longer than the screen needs.
    gcTime: 0,
    onSuccess: () => queryClient.invalidateQueries({ queryKey: queryKeys.invitations }),
  });
}

export function useRevokeInvitation() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => api.revokeInvitation(id),
    onSettled: () => queryClient.invalidateQueries({ queryKey: queryKeys.invitations }),
  });
}

// ---- Account: API keys ----

export function useApiKeys() {
  return usePagedList(queryKeys.apiKeys, (page, signal) => api.listApiKeys(signal, page));
}

/**
 * Today's API usage. Reading it costs no API request. It refreshes every minute while the page is open, because API
 * clients spend the allowance in the background.
 */
export function useApiUsage() {
  return useQuery({
    queryKey: queryKeys.apiUsage,
    queryFn: ({ signal }) => api.getApiUsage(signal),
    refetchInterval: 60_000,
  });
}

export function useCreateApiKey() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (body: CreateApiKeyRequest) => api.createApiKey(body),
    // The secret is shown once; do not keep it in the mutation cache.
    gcTime: 0,
    onSuccess: () => queryClient.invalidateQueries({ queryKey: queryKeys.apiKeys }),
  });
}

export function useRevokeApiKey() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => api.revokeApiKey(id),
    onSettled: () => queryClient.invalidateQueries({ queryKey: queryKeys.apiKeys }),
  });
}
