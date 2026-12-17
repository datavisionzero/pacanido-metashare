// Types of the membership endpoints: landing page, access state, account email, community documents, share
// settings, and the audit log. The server omits null values, so optional fields may be absent or null.

import type { Role } from './types';

// ---- Community documents ----

export type DocumentKind =
  | 'community_description'
  | 'community_rules'
  | 'contribution_guidelines'
  | 'privacy_policy'
  | 'legal_notice';

/** What a revision asks of members who joined before it, ordered by strictness. */
export type AcknowledgmentRestriction = 'none' | 'read_only' | 'full';

export interface DocumentSummary {
  kind: DocumentKind;
  title: string;
  revision: number;
  publishedAt: string;
  requiredForRegistration: boolean;
  acknowledgedRevision?: number | null;
  /** The restriction of an acknowledgment this member still owes, if any. */
  pendingRestriction?: Exclude<AcknowledgmentRestriction, 'none'> | null;
}

export interface DocumentList {
  items: DocumentSummary[];
}

export interface CommunityDocument {
  kind: DocumentKind;
  title: string;
  revision: number;
  publishedAt: string;
  requiredForRegistration: boolean;
  /** Markdown. Render it without executing raw HTML. */
  body: string;
}

export interface Acknowledged {
  kind: DocumentKind;
  revision: number;
  acknowledgedAt: string;
  /** The strictest restriction that remains after this acknowledgment. */
  restriction: AcknowledgmentRestriction;
}

export interface DocumentDraft {
  body: string;
  version: number;
  updatedAt: string;
}

export interface DocumentRevisionSummary {
  revision: number;
  publishedAt: string;
  acknowledgment: AcknowledgmentRestriction;
}

export interface AdminDocumentSummary {
  kind: DocumentKind;
  title: string;
  requiredForRegistration: boolean;
  publishedRevision?: number | null;
  hasDraft: boolean;
  draftVersion: number;
}

export interface AdminDocumentList {
  items: AdminDocumentSummary[];
}

export interface AdminDocument {
  kind: DocumentKind;
  title: string;
  requiredForRegistration: boolean;
  draftVersion: number;
  draft?: DocumentDraft | null;
  published?: CommunityDocument | null;
  /** Newest first. */
  revisions: DocumentRevisionSummary[];
}

export interface PublishDocumentRequest {
  body?: string;
  draftVersion?: number;
  acknowledgment: AcknowledgmentRestriction;
}

export interface PublishedDocument {
  kind: DocumentKind;
  revision: number;
  acknowledgment: AcknowledgmentRestriction;
  /** Members asked to acknowledge this revision. */
  membersAsked: number;
}

export interface AcknowledgedDocumentInput {
  kind: DocumentKind;
  revision: number;
}

// ---- Bootstrap: landing page and access state ----

export interface LandingDocument {
  kind: DocumentKind;
  title: string;
  revision: number;
}

/** Only the totals an Administrator selected are present. */
export interface LandingCounts {
  videos?: number | null;
  people?: number | null;
  studios?: number | null;
  members?: number | null;
}

export interface Landing {
  /** Markdown of the Community Description, when the share shows it. */
  description?: string | null;
  documents: LandingDocument[];
  counts?: LandingCounts | null;
  /** Documents registration requires. Always readable before joining. */
  registrationDocuments: LandingDocument[];
}

export interface PendingAcknowledgment {
  kind: DocumentKind;
  title: string;
  revision: number;
  restriction: Exclude<AcknowledgmentRestriction, 'none'>;
}

export type LimitedReason =
  | 'email_verification_required'
  | 'acknowledgment_required'
  | 'two_factor_enrollment_required'
  | 'deletion_pending';

export interface AccessState {
  restriction: AcknowledgmentRestriction;
  emailVerificationRequired: boolean;
  pendingAcknowledgments: PendingAcknowledgment[];
  /** The step a limited session must complete before the rest of the app opens. */
  /** A LimitedReason; future steps may add other codes. */
  limitedTo?: string | null;
  /** The share's policy requires the member to set up two-factor authentication first. */
  twoFactorEnrollmentRequired?: boolean;
  /** When a pending deletion becomes final. */
  deletionFinalAt?: string | null;
}

// ---- Account ----

export interface Account {
  id: string;
  username: string;
  displayName?: string | null;
  role: Role;
  email?: string | null;
  emailVerified: boolean;
  /** A new address waiting for verification. The current address keeps working meanwhile. */
  pendingEmail?: string | null;
  emailPolicy: 'disabled' | 'optional' | 'required';
  emailDeliveryAvailable: boolean;
}

export interface ChangeEmailRequest {
  email: string | null;
  currentPassword: string;
}

export interface VerificationSent {
  sent: boolean;
  pendingEmail?: string | null;
}

export interface EmailVerified {
  email: string;
}

// ---- Share settings ----

export type SettingValue = string | number | boolean | string[] | null;

export interface Setting {
  key: string;
  description: string;
  value?: SettingValue;
  default?: SettingValue;
  /** Secrets are write-only: the server never returns their value, only whether one is stored. */
  secret: boolean;
  isSet?: boolean | null;
}

export interface SettingsGroup {
  id: string;
  title: string;
  settings: Setting[];
}

/** A recommendation that never blocks a change. */
export interface SettingWarning {
  code: string;
  message: string;
  keys: string[];
}

export interface Settings {
  groups: SettingsGroup[];
  warnings: SettingWarning[];
  email: { deliveryConfigured: boolean; deliveryTested: boolean };
  /** The keys the last change wrote, in a PATCH response. */
  changed?: string[] | null;
}

export interface TestEmailResult {
  delivered: boolean;
  recipient: string;
}

export interface SetupResult {
  warnings?: SettingWarning[];
}

// ---- Audit log ----

export interface AuditChange {
  key: string;
  before?: unknown;
  after?: unknown;
  /** A secret changed; its values are never recorded. */
  redacted?: boolean;
}

export interface AuditEntry {
  id: number;
  occurredAt: string;
  /** security or administration. */
  category: string;
  action: string;
  /** success or failure. */
  outcome: string;
  /** web, api, cli, or system. */
  source: string;
  /** The acting member, credited with picture and role like everywhere else; a deleted account reads Deleted User. */
  actor?: {
    username: string;
    deleted: boolean;
    pictureImageId?: string | null;
    role?: Role | null;
  } | null;
  subject?: { type: string; id?: string | null; label?: string | null } | null;
  changes?: AuditChange[] | null;
  details?: Record<string, unknown> | null;
  /** Recorded only on security events. */
  clientAddress?: string | null;
}

export interface AuditPage {
  total: number;
  items: AuditEntry[];
  nextCursor?: string | null;
  retentionDays: number;
}

export interface AuditFilter {
  category?: string;
  action?: string;
  outcome?: string;
  actor?: string;
  /** Entries about this account, by username. */
  account?: string;
  subjectType?: string;
  subjectId?: string;
  from?: string;
  to?: string;
  cursor?: string;
  limit?: number;
}
