import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { membershipApi } from './membership';
import { queryKeys } from './queryKeys';
import type {
  AuditFilter,
  ChangeEmailRequest,
  PublishDocumentRequest,
  SettingValue,
} from './membershipTypes';

/** Reloads the bootstrap, which carries the share settings and the member's access state. */
function useRefreshBootstrap() {
  const queryClient = useQueryClient();
  return () => queryClient.invalidateQueries({ queryKey: queryKeys.bootstrap });
}

// ---- Account ----

export function useAccount() {
  return useQuery({
    queryKey: queryKeys.account,
    queryFn: ({ signal }) => membershipApi.getAccount(signal),
  });
}

export function useChangeEmail() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (body: ChangeEmailRequest) => membershipApi.changeEmail(body),
    // The password must not linger in the mutation cache.
    gcTime: 0,
    onSuccess: () => queryClient.invalidateQueries({ queryKey: queryKeys.account }),
  });
}

export function useResendVerification() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => membershipApi.resendVerification(),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: queryKeys.account }),
  });
}

export function useVerifyEmail() {
  const queryClient = useQueryClient();
  const refreshBootstrap = useRefreshBootstrap();
  return useMutation({
    mutationFn: (token: string) => membershipApi.verifyEmail(token),
    meta: { ignoreUnauthorized: true },
    gcTime: 0,
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.account });
      void refreshBootstrap();
    },
  });
}

// ---- Community documents ----

export function useDocuments(enabled = true) {
  return useQuery({
    queryKey: queryKeys.documents,
    queryFn: ({ signal }) => membershipApi.listDocuments(signal),
    enabled,
  });
}

export function useDocument(kind: string | null) {
  return useQuery({
    queryKey: queryKeys.document(kind ?? ''),
    queryFn: ({ signal }) => membershipApi.getDocument(kind ?? '', signal),
    enabled: Boolean(kind),
  });
}

export function useAcknowledgeDocument() {
  const queryClient = useQueryClient();
  const refreshBootstrap = useRefreshBootstrap();
  return useMutation({
    mutationFn: ({ kind, revision }: { kind: string; revision: number }) =>
      membershipApi.acknowledgeDocument(kind, revision),
    onSettled: () => {
      // Access may return at once, without a new sign-in.
      void refreshBootstrap();
      void queryClient.invalidateQueries({ queryKey: queryKeys.documents });
    },
  });
}

export function useAdminDocuments() {
  return useQuery({
    queryKey: queryKeys.adminDocuments,
    queryFn: ({ signal }) => membershipApi.listAdminDocuments(signal),
  });
}

export function useAdminDocument(kind: string) {
  return useQuery({
    queryKey: queryKeys.adminDocument(kind),
    queryFn: ({ signal }) => membershipApi.getAdminDocument(kind, signal),
    // The editor keeps its own text; never replace it behind the Administrator's back.
    refetchOnWindowFocus: false,
    staleTime: Infinity,
  });
}

export function useAdminDocumentRevision(kind: string, revision: number | null) {
  return useQuery({
    queryKey: queryKeys.adminDocumentRevision(kind, revision ?? 0),
    queryFn: ({ signal }) => membershipApi.getAdminDocumentRevision(kind, revision ?? 0, signal),
    enabled: revision !== null,
    staleTime: Infinity,
  });
}

function useInvalidateDocuments() {
  const queryClient = useQueryClient();
  const refreshBootstrap = useRefreshBootstrap();
  return (kind: string) => {
    void queryClient.invalidateQueries({ queryKey: queryKeys.adminDocuments });
    void queryClient.invalidateQueries({ queryKey: queryKeys.adminDocument(kind) });
    void queryClient.invalidateQueries({ queryKey: queryKeys.documents });
    // The landing page lists published and required documents.
    void refreshBootstrap();
  };
}

export function useSaveDocumentDraft() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ kind, body, version }: { kind: string; body: string; version: number }) =>
      membershipApi.saveDocumentDraft(kind, body, version),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: queryKeys.adminDocuments }),
  });
}

export function useDiscardDocumentDraft() {
  const invalidate = useInvalidateDocuments();
  return useMutation({
    mutationFn: (kind: string) => membershipApi.discardDocumentDraft(kind),
    onSuccess: (_result, kind) => invalidate(kind),
  });
}

export function usePublishDocument() {
  const invalidate = useInvalidateDocuments();
  return useMutation({
    mutationFn: ({ kind, request }: { kind: string; request: PublishDocumentRequest }) =>
      membershipApi.publishDocument(kind, request),
    onSuccess: (_result, { kind }) => invalidate(kind),
  });
}

export function useUpdateDocumentSettings() {
  const invalidate = useInvalidateDocuments();
  return useMutation({
    mutationFn: ({ kind, required }: { kind: string; required: boolean }) =>
      membershipApi.updateDocumentSettings(kind, required),
    onSuccess: (_result, { kind }) => invalidate(kind),
  });
}

// ---- Share settings ----

export function useSettings() {
  return useQuery({
    queryKey: queryKeys.adminSettings,
    queryFn: ({ signal }) => membershipApi.getSettings(signal),
  });
}

export function useUpdateSettings() {
  const queryClient = useQueryClient();
  const refreshBootstrap = useRefreshBootstrap();
  return useMutation({
    mutationFn: (values: Record<string, SettingValue>) => membershipApi.updateSettings(values),
    // A secret may be among the values.
    gcTime: 0,
    onSuccess: (settings) => {
      queryClient.setQueryData(queryKeys.adminSettings, settings);
      // The share name, registration mode, email policy, and landing page come from the bootstrap.
      void refreshBootstrap();
      void queryClient.invalidateQueries({ queryKey: queryKeys.auditAll });
    },
  });
}

export function useSendTestEmail() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (recipient?: string) => membershipApi.sendTestEmail(recipient),
    onSettled: () => {
      // A successful test marks the configuration as tested.
      void queryClient.invalidateQueries({ queryKey: queryKeys.adminSettings });
      void queryClient.invalidateQueries({ queryKey: queryKeys.auditAll });
    },
  });
}

// ---- Audit log ----

export function useAuditLog(filter: Omit<AuditFilter, 'cursor'>) {
  return useInfiniteQuery({
    queryKey: queryKeys.audit(filter),
    initialPageParam: undefined as string | undefined,
    queryFn: ({ pageParam, signal }) =>
      membershipApi.listAudit({ ...filter, cursor: pageParam }, signal),
    getNextPageParam: (page) => page.nextCursor ?? undefined,
    // Returning to a filter starts a fresh log. Never replay the whole cursor chain.
    gcTime: 0,
    refetchOnReconnect: false,
  });
}
