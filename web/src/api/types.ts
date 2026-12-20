// Types for the first-party web API (/api/web). The server is the source of truth;
// keep these in sync with the backend contract. All names are camelCase.

import type { AccessState, AcknowledgedDocumentInput, Landing } from './membershipTypes';
import type { NextStep, SignInStep } from './securityTypes';

export type Role = 'reader' | 'contributor' | 'trusted_contributor' | 'moderator' | 'administrator';

export type InvitableRole = 'reader' | 'contributor' | 'trusted_contributor';

export type RegistrationMode = 'invitation' | 'open';

export type EmailPolicy = 'disabled' | 'optional' | 'required';

export interface ShareInfo {
  name: string | null;
  hasLogo: boolean;
  registration: RegistrationMode;
  emailPolicy: EmailPolicy;
  artworkEnabled: boolean;
  /**
   * Whether a password reset link can be emailed: delivery works and the email policy is not disabled. Absent from
   * older servers, which offer the email option whenever the policy allows addresses.
   */
  emailRecoveryAvailable?: boolean;
  /** Whether member profile pages are on. Absent from older servers, which have none. */
  communityProfiles?: boolean;
}

export interface Member {
  id: string;
  username: string;
  displayName?: string | null;
  role: Role;
}

export interface Session {
  member: Member;
  csrfToken: string;
}

export interface Bootstrap {
  share: ShareInfo;
  setup: 'pending' | 'complete';
  session: Session | null;
  /** What signed-out visitors may see. Absent from older servers. */
  landing?: Landing;
  /** What limits the signed-in member, or null when signed out. */
  access?: AccessState | null;
  /** The step the browser must complete next, or null. */
  nextStep?: NextStep | null;
  /** A sign-in waiting for the second factor. Set with nextStep two_factor_code while session is null. */
  signIn?: SignInStep | null;
}

export interface SetupRequest {
  setupCode: string;
  shareName: string;
  administrator: {
    username: string;
    password: string;
    email?: string;
    displayName?: string;
  };
  settings?: SetupSettings;
}

export type SetupLimitRole =
  'reader' | 'contributor' | 'trusted_contributor' | 'moderator' | 'administrator';

/** Optional setup settings. Omitted keys keep their defaults. */
export interface SetupSettings {
  registration?: RegistrationMode;
  defaultRole?: 'reader' | 'contributor';
  emailPolicy?: EmailPolicy;
  invitationValidityDays?: number;
  artworkEnabled?: boolean;
  minimumConfirmations?: number;
  directPublication?: boolean;
  automaticApprovalEnabled?: boolean;
  automaticApprovalHours?: number;
  automaticApprovalWithPotentialDuplicates?: boolean;
  correctionReminderHours?: number;
  correctionCloseHours?: number;
  /** Daily API requests per role. Roles left out keep the default of 10,000. */
  dailyApiLimits?: Partial<Record<SetupLimitRole, number>>;
  auditRetentionDays?: number;
  smtp?: {
    host: string;
    port?: number;
    security?: 'none' | 'start_tls' | 'tls';
    username?: string;
    password?: string;
    senderAddress: string;
  };
}

export interface SignInRequest {
  username: string;
  password: string;
}

export interface InvitationInspection {
  role: InvitableRole;
  expiresAt: string;
  emailRestricted: boolean;
}

export interface RegistrationRequest {
  invitationToken?: string;
  username: string;
  password: string;
  email?: string;
  displayName?: string;
  acknowledgedDocuments?: AcknowledgedDocumentInput[];
}

export type InvitationStatus = 'pending' | 'redeemed' | 'expired' | 'revoked';

export interface Invitation {
  id: string;
  role: InvitableRole;
  createdAt: string;
  expiresAt: string;
  status: InvitationStatus;
  redeemedBy?: string | null;
  emailRestricted?: boolean;
}

export interface InvitationList {
  total: number;
  items: Invitation[];
}

export interface CreateInvitationRequest {
  role: InvitableRole;
  validDays?: number;
  /** Restricts the invitation to this address. */
  email?: string;
  /** Sends the link to the address. Needs email delivery. */
  sendEmail?: boolean;
}

export interface CreatedInvitation {
  id: string;
  role: InvitableRole;
  expiresAt: string;
  /** Returned only once, in the creation response. */
  link: string;
  emailRestricted?: boolean;
  /** Present when sending was requested. */
  emailDelivery?: 'sent' | 'failed' | null;
}

export type ApiKeyPermission = 'read' | 'confirm' | 'contribute' | 'manage_submissions';

export type ApiKeyStatus = 'active' | 'expired' | 'revoked';

export interface ApiKey {
  id: string;
  name: string;
  permissions: ApiKeyPermission[];
  createdAt: string;
  expiresAt?: string | null;
  lastUsedAt?: string | null;
  status: ApiKeyStatus;
  /** The key's lookups over the last `days` days, today included (decision record 0034 #2). */
  recentUsage?: ApiKeyRecentUsage | null;
}

export interface ApiKeyRecentUsage {
  days: number;
  sourceRequests: number;
  hashChecks: number;
  matches: number;
  misses: number;
}

export interface ApiKeyList {
  total: number;
  apiBaseUrl: string;
  hashIndexAvailable: boolean;
  items: ApiKey[];
}

export interface CreateApiKeyRequest {
  name: string;
  permissions?: ApiKeyPermission[];
  expiresAt?: string;
}

/** Today's personal API allowance (vision: daily API request limit). A limit of 0 means the role has no API access. */
export interface ApiUsage {
  limit: number;
  used: number;
  remaining: number;
  /** The next midnight UTC, when the count starts again. */
  resetsAt: string;
}

export interface CreatedApiKey {
  key: ApiKey;
  /** Returned only once, in the creation response. */
  secret: string;
}

export interface FieldError {
  field: string;
  code: string;
  message: string;
}

export interface ErrorBody {
  code: string;
  message: string;
  fields?: FieldError[];
  /** Extra facts about some conflicts, for example `draftId` for `draft_exists`. */
  details?: Record<string, unknown>;
}

// ---- Catalog ----

export type CatalogCollection =
  'videos' | 'people' | 'studios' | 'categories' | 'genres' | 'tags' | 'sources';

export type RecordType = 'video' | 'person' | 'studio' | 'category' | 'genre' | 'tag' | 'source';

export interface RecordLink {
  id: string;
  name: string;
}

export interface VideoSummary {
  id: string;
  title: string;
  publishedOn?: string | null;
  studios: RecordLink[];
  versionCount: number;
  /** The cover's image ID while artwork is on. Servers without list artwork leave it out. */
  coverImageId?: string | null;
  /** The alternative title that matched a search instead of the primary title. */
  matchedName?: string | null;
  /** In the incomplete view: the fields the share requires that the video still lacks. */
  missing?: string[] | null;
}

/**
 * People, studios, and the classification types share this summary. A person carries its portrait and a studio its
 * logo while artwork is on.
 */
export interface NamedSummary extends RecordLink {
  portraitImageId?: string | null;
  logoImageId?: string | null;
  /** The alternative name that matched a search instead of the primary name. */
  matchedName?: string | null;
  /** In the incomplete view: the fields the share requires that the record still lacks. */
  missing?: string[] | null;
  /** Categories only: the published top-level parent of a child category, null for a top-level one. */
  parent?: RecordLink | null;
}

/**
 * Catalog sort orders. `name` sorts by title or name A–Z, `recent` by publication with the newest
 * first, `releaseDate` (videos only) by release date with the oldest first and undated videos last,
 * and `relevance` by search rank. Without a sort the server uses `relevance` while searching and
 * `name` otherwise.
 */
export type CatalogSort = 'name' | 'recent' | 'relevance' | 'releaseDate';

export interface CatalogQuery {
  q?: string;
  page: number;
  pageSize: number;
  sort?: CatalogSort;
  /** Filter parameters such as `studio`, `tagNot`, or `missing` (decision record 0025). */
  filters?: Readonly<Record<string, string>>;
}

/**
 * How far a change to a shared record reaches, for reviewers: every published video whose complete response includes
 * it, how many the catalog list shows members, and how many it leaves out because members cannot see them.
 */
export interface SharedRecordReach {
  id: string;
  type: RecordType;
  videos: number;
  listed: number;
  notListed: number;
  filters: Record<string, string>;
}

export interface CatalogPage<T> {
  items: T[];
  total: number;
  page: number;
  pageSize: number;
}

export type Confidence = 'exact' | 'probable';

export interface FileVersion {
  id: string;
  oshash: string;
  label?: string | null;
  fileSize?: number | null;
  width?: number | null;
  height?: number | null;
  durationSeconds?: number | null;
  confirmations: number;
  confidence: Confidence;
  addedAt: string;
  /** The signed-in member supplied this match, so they cannot confirm it. */
  suppliedByYou?: boolean;
  /** The signed-in member already confirmed this match. */
  confirmedByYou?: boolean;
  automaticObservations?: number;
  observedByYou?: boolean;
  disputedByYou?: boolean;
}

/** The editable fields of a video record document. Other fields are kept as they are. */
export interface VideoDocument {
  title: string;
  description?: string | null;
  publishedOn?: string | null;
  recordedOn?: string | null;
  [field: string]: unknown;
}

export type RecordDocument = Record<string, unknown>;

export type AttributionKind = 'direct' | 'manual' | 'automatic';

export interface MemberRef {
  username: string;
  /** The member's current profile picture while profile pictures are on; absent otherwise. */
  pictureImageId?: string | null;
  /** The member's role while community profiles are off, so credits show it; absent while profiles are on. */
  role?: Role | null;
}

export interface RecordView {
  id: string;
  type: RecordType;
  revision: number;
  document: RecordDocument;
  versions?: FileVersion[];
  /**
   * The open submission that locks the record. `yours` is true when the viewer wrote it, and only then `submissionId`
   * names it, so the author can revise it; nothing identifies another member's submission.
   */
  lock: null | { kind: 'open_submission'; yours?: boolean; submissionId?: string | null };
  attribution: {
    publishedAt: string;
    kind: AttributionKind;
    author?: MemberRef | null;
    /** The reviewer who approved the current revision, for revisions published after review. */
    reviewer?: MemberRef | null;
  };
  /** The requested ID when it was retired by a merge and resolved to this surviving record. */
  resolvedFrom?: string | null;
  /**
   * For members who can contribute: the fields whose content moderators have hidden. Names only, never the hidden
   * content. Absent when nothing is restricted.
   */
  restrictedFields?: string[];
  /** For a video: the share's minimum confirmations for an exact match (0 makes every match exact). */
  confirmationThreshold?: number | null;
}

export interface AddVersionRequest {
  oshash: string;
  label?: string;
  fileSize?: number;
  width?: number;
  height?: number;
  durationSeconds?: number;
}

export interface AddVersionResult {
  outcome: 'added' | 'exists';
  version: FileVersion;
}

// ---- Contributions ----

/**
 * `reactivate` returns an archived record, `archive` requests an archival, and `reassign` requests moving a reserved
 * OSHash to a published video (decision record 0019).
 */
export type ProposalAction = 'create' | 'edit' | 'reactivate' | 'archive' | 'reassign';

/** The label of a record in previews and the review queue. */
export type ProposalLabel = 'New' | 'Edit' | 'Reactivate' | 'Archive' | 'Reassign';

/** A file version proposed with a video. The OSHash travels only in request and response bodies. */
export interface ProposedVersionInput {
  oshash: string;
  label?: string;
  fileSize?: number;
  width?: number;
  height?: number;
  durationSeconds?: number;
}

/**
 * A correction of one published file version: the changed fields with their new values (null clears a value; width and
 * height travel together). `previous` holds the values the author started from; the server fills it.
 */
export interface VersionCorrectionInput {
  versionId: string;
  label?: string | null;
  fileSize?: number | null;
  width?: number | null;
  height?: number | null;
  durationSeconds?: number | null;
  previous?: Record<string, unknown>;
}

export interface ProposalItem {
  /** The record ID for an edit, or a temporary reference such as "new-1" for a new record. */
  ref: string;
  type: RecordType;
  action: ProposalAction;
  baseRevision?: number;
  document: RecordDocument;
  /** New file versions of a video, published together with the proposal. */
  versions?: ProposedVersionInput[];
  /** IDs of published versions an edit of a video deletes. */
  removedVersions?: string[];
  /** Corrections of the label or technical details of published versions of an edited video. */
  versionCorrections?: VersionCorrectionInput[];
  /** Why a flagged new record is not a duplicate of a published one. */
  explanation?: string;
}

export interface DraftRecordSummary {
  ref: string;
  type: RecordType;
  action: ProposalAction;
  title: string;
}

export interface DraftSummary {
  id: string;
  version: number;
  updatedAt: string;
  expiresAt: string;
  records: DraftRecordSummary[];
}

export interface DraftList {
  total: number;
  items: DraftSummary[];
}

export type MergeConflictKind =
  | 'both_changed'
  | 'removed_and_changed'
  | 'order'
  | 'selection'
  | 'base_unavailable'
  /** The combined gallery exceeds 20 images: `draft` lists the combined images, `current` the published ones. */
  | 'limit';

/**
 * A conflict the author resolves. `field` is null for the whole record and `item` names the
 * collection item key or the ordered group. `draft` is the author's value, `current` the latest
 * published value (or the latest saved draft in a merge of two tabs). Absent means no value.
 */
export interface MergeConflict {
  ref: string;
  field?: string | null;
  item?: string | null;
  kind: MergeConflictKind;
  base?: unknown;
  draft?: unknown;
  current?: unknown;
  baseKnown?: boolean;
}

export type ResolutionChoice = 'current' | 'draft' | 'correction';

export interface MergeResolution {
  ref: string;
  field: string | null;
  item: string | null;
  choice: ResolutionChoice;
  value?: unknown;
}

/** An edited record whose published version moved on since the draft started. */
export interface CatalogChange {
  ref: string;
  baseRevision: number;
  currentRevision: number;
  merged: RecordDocument;
  conflicts: MergeConflict[];
  /** The item's version corrections merged with the published versions. */
  versionCorrections?: VersionCorrectionInput[] | null;
}

export interface Draft {
  id: string;
  version: number;
  items: ProposalItem[];
  updatedAt: string;
  expiresAt: string;
  /** Present when the draft is read on its own: catalog changes since the draft started. */
  catalogChanges?: CatalogChange[];
}

/** Local editor content combined with the latest saved draft. Save it with `version` once clean. */
export interface DraftMerge {
  version: number;
  items: ProposalItem[];
  conflicts: MergeConflict[];
}

export type ChangeKind = 'added' | 'changed' | 'removed' | 'moved';

/** One changed item of a collection field, identified by its merge key. */
export interface ItemChange {
  key: string;
  kind: ChangeKind;
  before?: unknown;
  after?: unknown;
}

export interface FieldChange {
  field: string;
  kind: ChangeKind;
  before?: unknown;
  after?: unknown;
  /** For collection fields: the changed items one by one. */
  items?: ItemChange[] | null;
}

export interface ProposedVersionView extends ProposedVersionInput {
  /**
   * `new`, `already_live` when the identical match is already published on this video, `remove` for a published
   * version the edit deletes, or `correct` for a published version whose label or technical details the edit corrects.
   * For `correct` the values are the proposed ones.
   */
  status: 'new' | 'already_live' | 'remove' | 'correct';
  /** The published version a `remove` or `correct` entry concerns. */
  versionId?: string | null;
  /** For `correct`: the published values. */
  published?: VersionDetailsView | null;
  /** For `correct`: `label`, `fileSize`, `resolution`, or `durationSeconds`. */
  changedFields?: string[] | null;
}

export interface VersionDetailsView {
  label?: string | null;
  fileSize?: number | null;
  width?: number | null;
  height?: number | null;
  durationSeconds?: number | null;
}

/** What a proposal does beyond its field changes: the edit removes the video's last valid version. */
export type ProposalConsequence = 'archive_last_version_lost';

export interface ComparedRecord {
  ref: string;
  type: RecordType;
  action: ProposalAction;
  label: ProposalLabel;
  title: string;
  changes: FieldChange[];
  versions?: ProposedVersionView[] | null;
  /** A final consequence of publication, such as archiving a video that loses its last valid version. */
  consequence?: ProposalConsequence | null;
}

export interface PreviewMessage {
  code: string;
  message: string;
  ref?: string | null;
  field?: string | null;
  /** Who holds an external ID a claim issue refuses. */
  holder?: ClaimHolder | null;
  /** The archived record an `archived_reference` links to. */
  target?: ArchivedReferenceTarget | null;
  /**
   * A published video outside the proposal whose document a representation issue (`schema_mismatch`,
   * `document_too_large`) refuses, reached through a linked record the proposal changes.
   */
  recordId?: string | null;
  /** For `hash_conflict`: the claim flagged for reviewers and the match that holds the OSHash (decision record 0032). */
  claim?: HashClaim | null;
}

/** A conflicting OSHash claim. The holding video and version are absent when that video is hidden from members. */
export interface HashClaim {
  reportId: string;
  videoId?: string | null;
  versionId?: string | null;
  nextStep?: 'report_match' | null;
}

/**
 * The holder of a taken external ID. A record gives its ID, type, and state, and its name only while it is published;
 * another member's open submission gives only `kind: pending_proposal`.
 */
export interface ClaimHolder {
  kind: 'record' | 'pending_proposal' | 'unavailable_record';
  recordId?: string | null;
  type?: RecordType | null;
  state?: string | null;
  name?: string | null;
}

/**
 * The archived record behind an `archived_reference`, and whether a reactivation can be requested for it now. When it
 * cannot, `reactivationUnavailable` says why: `reactivation_open` or `archive_expired`.
 */
export interface ArchivedReferenceTarget {
  recordId: string;
  type: RecordType;
  name: string;
  reactivationAvailable: boolean;
  reactivationUnavailable?: string | null;
  requiresOshash?: boolean | null;
}

export type PreviewOutcome = 'submit_for_review' | 'publish_now';

/**
 * A potential duplicate. A published match names the record. Another member's pending submission
 * shows only the kind and the next step; `submissionId` reaches reviewers only.
 */
export interface DuplicateMatch {
  /** `archived_record` is an archived record of the same type; its next step is `request_reactivation`. */
  kind: 'published_record' | 'pending_submission' | 'archived_record';
  strength: 'exact' | 'normalized' | 'similar';
  recordId?: string | null;
  name?: string | null;
  matchedName?: string | null;
  nextStep?: 'retry_after_review' | 'request_reactivation' | null;
  submissionId?: string | null;
  /** For an archived video: whether reactivation needs a new valid OSHash. */
  requiresOshash?: boolean | null;
}

export interface DuplicateFlag {
  ref: string;
  type: RecordType;
  proposedName: string;
  explanationRequired: boolean;
  explanation?: string | null;
  matches: DuplicateMatch[];
}

/** A published record a proposal links to, so the comparison can show names instead of IDs. */
export interface LinkedRecord {
  type: RecordType;
  name: string;
}

export interface Preview {
  /** Absent while the preview has errors. */
  previewToken?: string | null;
  outcome: PreviewOutcome;
  records: ComparedRecord[];
  warnings: PreviewMessage[];
  errors: PreviewMessage[];
  /** Optional ways to make the records more complete, such as a first OSHash or a cover. Never blocking. */
  improvements?: PreviewMessage[] | null;
  conflicts?: MergeConflict[] | null;
  duplicates?: DuplicateFlag[] | null;
  linkedRecords?: Record<string, LinkedRecord> | null;
  /** What confirming will do under the current review policy. Absent from older servers. */
  review?: ReviewRoute | null;
}

/** `publish_directly`, `timed_approval` after `automaticApprovalHours`, or `manual_decision`, with the reason. */
export interface ReviewRoute {
  route: 'publish_directly' | 'timed_approval' | 'manual_decision';
  reason: string;
  automaticApprovalHours?: number | null;
  noEligibleReviewer?: boolean;
}

/** Direct publication creates no submission; it returns the published record ID per reference. */
export type SubmitResult =
  | { outcome: 'submitted'; submissionId: string; recordIds?: null; revision?: number }
  | { outcome: 'revised'; submissionId: string; recordIds?: null; revision: number }
  | { outcome: 'published'; recordIds: Record<string, string>; submissionId?: null };

export type SubmissionStatus = 'pending' | 'approved' | 'rejected' | 'withdrawn' | 'closed';

export interface SubmissionRecord extends DraftRecordSummary {
  recordId?: string | null;
}

export interface SubmissionDecision {
  /** How the submission was decided: `manual` by a reviewer, later also `automatic`. */
  kind: string;
  reviewer?: MemberRef | null;
  /** The rejection reason. */
  reason?: string | null;
  /** The reviewer's optional comment on an approval. */
  comment?: string | null;
}

/** Where an open submission stands: waiting for a reviewer, or returned to its author for corrections. */
export type SubmissionPhase = 'awaiting_review' | 'awaiting_corrections';

export interface Submission {
  id: string;
  status: SubmissionStatus;
  revision: number;
  submittedAt: string;
  decidedAt?: string | null;
  records: SubmissionRecord[];
  decision?: SubmissionDecision | null;
  hasPotentialDuplicates?: boolean;
  /** Why a submission ended without a decision, for example `correction_deadline` or `withdrawn`. */
  closedReason?: string | null;
  phase?: SubmissionPhase;
  /** Why a pending submission needs a manual decision, or `automatic_approval`. A stable code. */
  reviewReason?: string | null;
  /** The stored deadline of an automatic approval. */
  automaticApprovalAt?: string | null;
  correctionRemindAt?: string | null;
  correctionCloseAt?: string | null;
  /** When an unsuccessful submission is deleted. Absent while it is open or after approval. */
  retainedUntil?: string | null;
  /** The reviewer's reason while the author's corrections are awaited. Only in the author's list. */
  changesRequestedReason?: string | null;
}

/** The latest request for changes: the reviewer's reason and how often changes were requested. */
export interface ChangesRequested {
  reason: string;
  reviewer?: MemberRef | null;
  at: string;
  count: number;
}

/** A problem found when the catalog changed under an open submission. */
export interface ReviewIssue {
  code: string;
  message: string;
  ref?: string | null;
  field?: string | null;
  recordIds?: string[] | null;
  /** The archived record an `archived_reference` links to. */
  target?: ArchivedReferenceTarget | null;
}

export interface ReviewIssues {
  issues: ReviewIssue[];
  /** What the author may do next, such as `revise` and `withdraw`. */
  nextSteps: string[];
}

export interface SubmissionList {
  total: number;
  pending: number;
  changes: number;
  items: Submission[];
}

export interface RevisionSummary {
  revision: number;
  createdAt: string;
}

export interface SubmissionDetail extends Submission {
  comparison: ComparedRecord[];
  /** The proposal items of the current revision. */
  items?: ProposalItem[];
  duplicates?: DuplicateFlag[];
  revisions?: RevisionSummary[];
  changesRequested?: ChangesRequested | null;
  issues?: ReviewIssues | null;
  /** Names of linked records, so the comparison reads links as names instead of IDs. */
  linkedRecords?: Record<string, LinkedRecord> | null;
}

export type LimitKind =
  'open_submissions' | 'drafts' | 'records_per_submission' | 'unpublished_images';

export interface LimitUsage {
  limit: LimitKind;
  maximum: number;
  usage: number;
}

/** The member's limits on unpublished work and the current usage. */
export interface ContributionLimits {
  openSubmissions: LimitUsage;
  drafts: LimitUsage;
  recordsPerSubmission: LimitUsage;
  unpublishedImages: LimitUsage;
}

/** A published record offered while linking, with identifying context. */
export interface LinkCandidate {
  id: string;
  type: RecordType;
  name: string;
  /** The alternative name that matched when the primary name did not. */
  matchedName?: string | null;
  /** For example "In Drama" for a child category or "Owned by …" for a studio. */
  context?: string | null;
  /** The record's list image while artwork is on: a video's cover, a person's portrait, or a studio's logo. */
  coverImageId?: string | null;
  portraitImageId?: string | null;
  logoImageId?: string | null;
}

export interface LinkCandidateList {
  items: LinkCandidate[];
}

// ---- Review ----

export interface ReviewQueueItem {
  id: string;
  author: MemberRef;
  submittedAt: string;
  revision: number;
  records: SubmissionRecord[];
  hasPotentialDuplicates?: boolean;
  phase?: SubmissionPhase;
  /** Whether it waits for a manual decision. */
  manualReview?: boolean;
  reviewReason?: string | null;
  automaticApprovalAt?: string | null;
  isResubmission?: boolean;
  preferredReviewer?: MemberRef | null;
  /** Who is reviewing the current revision right now. */
  reviewers?: MemberRef[] | null;
  correctionCloseAt?: string | null;
  updatedAt?: string;
  /** False for the reviewer's own submission. */
  canDecide?: boolean;
}

export type QueueSort = 'default' | 'submitted_asc' | 'submitted_desc';
export type QueuePhase = 'awaiting_review' | 'awaiting_corrections' | 'all';

/** A reviewer's saved sort order and filters. Absent values mean no filter. */
export interface QueuePreferences {
  sort?: QueueSort | null;
  contributor?: string | null;
  recordType?: RecordType | null;
  submittedFrom?: string | null;
  submittedTo?: string | null;
  potentialDuplicates?: boolean | null;
  resubmission?: boolean | null;
  manualReview?: boolean | null;
  phase?: QueuePhase | null;
  /** Only resubmissions whose preferred reviewer is the viewer. */
  returnedToMe?: boolean | null;
}

/** A queue request: the filters plus the page, which is never saved. */
export interface QueueQuery extends QueuePreferences {
  cursor?: string;
  page?: number;
  pageSize?: number;
}

export interface QueueWarning {
  code: string;
  message: string;
  count: number;
}

/** The submission Next in queue opens, or null when no other submission the reviewer can decide matches. */
export interface NextInQueue {
  id?: string | null;
}

export interface ReviewQueue {
  items: ReviewQueueItem[];
  total: number;
  /** The filters the server applied: the request's, or the reviewer's saved preferences. */
  applied?: QueuePreferences | null;
  warnings?: QueueWarning[] | null;
  page?: number;
  pageSize?: number;
}

/** What a targeted comment refers to: an affected record and optionally a field or item. */
export interface CommentTarget {
  ref: string;
  field?: string | null;
  item?: string | null;
}

export interface SubmissionComment {
  id: string;
  /** The revision the comment was written on. */
  revision: number;
  /** `comment`, `changes_requested`, or `closure`. */
  kind: string;
  author: MemberRef;
  byContributor: boolean;
  parentId?: string | null;
  target?: CommentTarget | null;
  body: string;
  createdAt: string;
}

export interface CommentList {
  items: SubmissionComment[];
}

export interface AddCommentRequest {
  body: string;
  parentId?: string;
  target?: CommentTarget;
}

/** The result of a review decision. */
export interface DecisionResult {
  status: SubmissionStatus;
  recordIds?: Record<string, string> | null;
  phase?: SubmissionPhase | null;
  reviewReason?: string | null;
}

export interface ReviewSubmission {
  id: string;
  author: MemberRef;
  status: SubmissionStatus;
  revision: number;
  submittedAt: string;
  records: SubmissionRecord[];
  comparison: ComparedRecord[];
  canDecide: boolean;
  cannotDecideReason?: 'own_submission' | null;
  decision?: SubmissionDecision | null;
  items?: ProposalItem[];
  duplicates?: DuplicateFlag[];
  hasPotentialDuplicates?: boolean;
  linkedRecords?: Record<string, LinkedRecord> | null;
  phase?: SubmissionPhase;
  manualReview?: boolean;
  reviewReason?: string | null;
  /** The sticky reason that keeps every later revision in manual review. */
  manualReviewRequirement?: string | null;
  automaticApprovalAt?: string | null;
  changesRequested?: ChangesRequested | null;
  correctionRemindAt?: string | null;
  correctionCloseAt?: string | null;
  preferredReviewer?: MemberRef | null;
  issues?: ReviewIssues | null;
  reviewers?: MemberRef[] | null;
  revisions?: RevisionSummary[] | null;
  closedReason?: string | null;
  /** No Moderator or Administrator other than the author could decide it right now. */
  noEligibleReviewer?: boolean;
  /** For an open submission: requirement warnings and other non-blocking messages of the current revision. */
  warnings?: PreviewMessage[] | null;
  /** For an open submission: optional ways to make its records more complete. */
  improvements?: PreviewMessage[] | null;
}

/** `added` or `removed` between the two revisions, `changed`, or `unchanged`. */
export type RevisionRecordStatus = 'added' | 'removed' | 'changed' | 'unchanged';

/** One record of either revision and what changed in it from the earlier revision to the later one. */
export interface RevisionRecordChange {
  ref: string;
  type: RecordType;
  action: ProposalAction;
  label: ProposalLabel;
  title: string;
  status: RevisionRecordStatus;
  changes: FieldChange[];
  /** The earlier revision's action when the later one proposes something else for the record. */
  previousAction?: ProposalAction | null;
}

/** What the author changed between two revisions of a submission. */
export interface SubmissionRevisionComparison {
  submissionId: string;
  from: number;
  to: number;
  fromCreatedAt: string;
  toCreatedAt: string;
  records: RevisionRecordChange[];
  linkedRecords?: Record<string, LinkedRecord> | null;
}

// ---- Notifications ----

export interface AppNotification {
  id: string;
  /** A stable notification type such as `submission_changes_requested`. */
  kind: string;
  subjectType?: string | null;
  subjectId?: string | null;
  /** The path in the web app the notification opens, or null. */
  link?: string | null;
  /** IDs, kinds, times, and counts. Never proposal content. */
  data?: Record<string, unknown> | null;
  createdAt: string;
  readAt?: string | null;
  /**
   * The title of the first affected record, read when the list was loaded and absent while the
   * member may not see it (decision records 0028 #7 and 0034 #6).
   */
  recordTitle?: string | null;
  /** How many other records the notice covers besides the named one. */
  otherRecords?: number | null;
}

export interface NotificationPage {
  total: number;
  items: AppNotification[];
  unread: number;
  nextCursor?: string | null;
}

export interface UnreadCount {
  unread: number;
}

export interface ApproveResult {
  status: 'approved';
  recordIds?: Record<string, string>;
}

export interface RejectResult {
  status: 'rejected';
}

// ---- Identify a video ----

/** The answer to an identification: the published video and version, or no match. */
export type IdentifyResult =
  { outcome: 'match'; videoId: string; versionId: string } | { outcome: 'no_match' };

// ---- Home ----

export interface HomeTotals {
  videos: number;
  versions: number;
  people: number;
  studios: number;
  categories: number;
  genres: number;
  tags: number;
  sources: number;
  members: number;
}

/** A published record whose content changed after its first publication. */
export interface RecentlyUpdatedRecord {
  id: string;
  type: RecordType;
  name: string;
  updatedAt: string;
}

export interface HomeSummary {
  totals: HomeTotals;
  recentlyAdded: VideoSummary[];
  recentlyUpdated: RecentlyUpdatedRecord[];
  tasks: {
    /** Present only for Moderators and Administrators. */
    pendingReview?: number | null;
    ownPending: number;
    ownDrafts: number;
  };
}
