import { apiRequest } from './client';
import { paths, withQuery } from './paths';
import type {
  Account,
  Acknowledged,
  AdminDocument,
  AdminDocumentList,
  AdminDocumentSummary,
  AuditFilter,
  AuditPage,
  ChangeEmailRequest,
  CommunityDocument,
  DocumentDraft,
  DocumentList,
  EmailVerified,
  PublishDocumentRequest,
  PublishedDocument,
  Settings,
  SettingValue,
  TestEmailResult,
  VerificationSent,
} from './membershipTypes';

/** Endpoints of the membership features. Paths come from paths.ts. */
export const membershipApi = {
  // ---- Account ----
  getAccount: (signal?: AbortSignal) => apiRequest<Account>('GET', paths.account, { signal }),
  changeEmail: (body: ChangeEmailRequest) =>
    apiRequest<VerificationSent>('PUT', paths.accountEmail, { body }),
  resendVerification: () => apiRequest<VerificationSent>('POST', paths.accountEmailVerification),
  /** Works without a session, for a link opened on another device. */
  verifyEmail: (token: string) =>
    apiRequest<EmailVerified>('POST', paths.accountEmailVerify, {
      body: { token },
      anonymous: true,
    }),

  // ---- Community documents ----
  listDocuments: (signal?: AbortSignal) =>
    apiRequest<DocumentList>('GET', paths.documents, { signal }),
  getDocument: (kind: string, signal?: AbortSignal) =>
    apiRequest<CommunityDocument>('GET', paths.document(kind), { signal }),
  acknowledgeDocument: (kind: string, revision: number) =>
    apiRequest<Acknowledged>('POST', paths.documentAcknowledgment(kind), { body: { revision } }),

  listAdminDocuments: (signal?: AbortSignal) =>
    apiRequest<AdminDocumentList>('GET', paths.adminDocuments, { signal }),
  getAdminDocument: (kind: string, signal?: AbortSignal) =>
    apiRequest<AdminDocument>('GET', paths.adminDocument(kind), { signal }),
  getAdminDocumentRevision: (kind: string, revision: number, signal?: AbortSignal) =>
    apiRequest<CommunityDocument>('GET', paths.adminDocumentRevision(kind, revision), { signal }),
  saveDocumentDraft: (kind: string, body: string, version: number) =>
    apiRequest<DocumentDraft>('PUT', paths.adminDocumentDraft(kind), { body: { body, version } }),
  discardDocumentDraft: (kind: string) =>
    apiRequest<undefined>('DELETE', paths.adminDocumentDraft(kind)),
  publishDocument: (kind: string, body: PublishDocumentRequest) =>
    apiRequest<PublishedDocument>('POST', paths.adminDocumentPublish(kind), { body }),
  updateDocumentSettings: (kind: string, requiredForRegistration: boolean) =>
    apiRequest<AdminDocumentSummary>('PUT', paths.adminDocumentSettings(kind), {
      body: { requiredForRegistration },
    }),

  // ---- Share settings ----
  getSettings: (signal?: AbortSignal) =>
    apiRequest<Settings>('GET', paths.adminSettings, { signal }),
  updateSettings: (values: Record<string, SettingValue>) =>
    apiRequest<Settings>('PATCH', paths.adminSettings, { body: { values } }),
  sendTestEmail: (recipient?: string) =>
    apiRequest<TestEmailResult>('POST', paths.adminSettingsEmailTest, {
      body: recipient ? { recipient } : {},
    }),

  // ---- Audit log ----
  listAudit: (filter: AuditFilter, signal?: AbortSignal) =>
    apiRequest<AuditPage>('GET', withQuery(paths.adminAudit, { ...filter }), { signal }),
};
