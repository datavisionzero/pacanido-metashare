import type {
  MemberRef,
  PreviewMessage,
  Preview,
  ProposedVersionInput,
  RecordDocument,
  RecordType,
  FieldChange,
} from './types';

// Catalog archival and reactivation, record history and restoration, and merges of published duplicates
// (decision records 0019 and 0020). Reserved OSHashes only arrive in response bodies of the archive detail.

// ---- Archive ----

/** `manual` after a direct archival or an approved request; `last_version_lost` after losing the last valid OSHash. */
export type ArchiveCause = 'manual' | 'last_version_lost';

export interface ArchiveListItem {
  recordId: string;
  type: RecordType;
  title: string;
  revision: number;
  cause: ArchiveCause;
  reason: string;
  archivedAt: string;
  /** Null when the system archived it. */
  archivedBy?: MemberRef | null;
  /** The deletion deadline; absent when the record is kept without limit. */
  retainUntil?: string | null;
  /** The deadline passed; no new reactivation can start. */
  expired: boolean;
  /** An open request defers deletion past the deadline. */
  deletionDeferred: boolean;
  /** A video archived after losing its last valid version needs a new valid OSHash to return. */
  requiresOshash: boolean;
  reactivationOpen: boolean;
  openReassignmentRequests: number;
}

export interface ArchiveList {
  total: number;
  items: ArchiveListItem[];
  nextCursor?: string | null;
}

export interface ArchiveQuery {
  type?: RecordType | null;
  cause?: ArchiveCause | null;
  q?: string | null;
  cursor?: string | null;
}

export interface ArchiveHistoryEntry {
  cause: ArchiveCause;
  reason: string;
  archivedAt: string;
  archivedBy?: MemberRef | null;
  submissionId?: string | null;
  endedAt?: string | null;
  endedBy?: MemberRef | null;
  /** `reactivated` or `deleted`. */
  endKind?: string | null;
  endReason?: string | null;
  endedSubmissionId?: string | null;
}

/** A file version of an archived video whose OSHash stays reserved. */
export interface ReservedVersion {
  associationId: number;
  versionId: string;
  oshash: string;
  label?: string | null;
  fileSize?: number | null;
  width?: number | null;
  height?: number | null;
  durationSeconds?: number | null;
  confirmations: number;
  openReports: number;
  reassignmentRequested: boolean;
}

export interface ArchiveDetail {
  archival: ArchiveListItem;
  document: RecordDocument;
  history: ArchiveHistoryEntry[];
  reservedVersions: ReservedVersion[];
}

/**
 * What archiving a published record would do now. Contributors get only whether published links block it and how many;
 * Moderators and Administrators also get the blocking records (at most 50), the open submissions archival closes, a
 * video's reserved OSHashes, and the retention deadline (`retentionDays` 0 keeps the record without limit).
 */
export interface ArchivalPreview {
  recordId: string;
  type: RecordType;
  title: string;
  blocked: boolean;
  blockingLinkCount: number;
  blockingRecords?: { recordId: string; type: RecordType; name: string }[] | null;
  closingSubmissionCount?: number | null;
  closingSubmissions?: ArchivalClosingSubmission[] | null;
  reservedHashes?: ArchivalReservedHash[] | null;
  retentionDays?: number | null;
  retainUntil?: string | null;
}

/** An open submission archival would close: an edit holding the lock, an archival request, or a reassignment request. */
export interface ArchivalClosingSubmission {
  submissionId: string;
  kind: 'edit' | 'archival_request' | 'reassignment_request';
  author?: MemberRef | null;
  submittedAt: string;
}

/** A valid OSHash of the video that stays reserved for its version after archival. */
export interface ArchivalReservedHash {
  versionId: string;
  oshash: string;
  label?: string | null;
  confirmations: number;
}

/**
 * One profile-dependent value of an archived record. `correction` is `set_or_remove` for an external ID slot the
 * profile maps (its `system` names the source) and `remove` for every other profile value.
 */
export interface ArchivedCorrectionField {
  field: string;
  kind: string;
  label?: string | null;
  system?: string | null;
  value?: unknown;
  enabled: boolean;
  correction: 'set_or_remove' | 'remove';
}

export interface ArchivedCorrectionView {
  recordId: string;
  type: RecordType;
  revision: number;
  archivedAt: string;
  cause: ArchiveCause;
  /** An open submission, such as a reactivation request, holds the record. */
  locked: boolean;
  fields: ArchivedCorrectionField[];
}

/** New external IDs, or null to remove a value, keyed by field. `revision` is the archived revision shown. */
export interface ArchivedCorrectionRequest {
  reason: string;
  revision: number;
  fields: Record<string, string | null>;
}

export interface ArchivedCorrectionResult {
  recordId: string;
  revision: number;
  changed: string[];
}

/** What a Contributor may see of an archived record found through a duplicate check. */
export interface ArchivedRecordView {
  recordId: string;
  type: RecordType;
  title: string;
  revision: number;
  document: RecordDocument;
  requiresOshash: boolean;
  reactivationOpen: boolean;
}

/** Whether an archival request is open, and its ID when it is the caller's own. */
export interface ArchivalRequestStatus {
  open: boolean;
  ownSubmissionId?: string | null;
}

export interface ArchiveRecordResult {
  recordId: string;
  cause: ArchiveCause;
  archivedAt: string;
  retainUntil?: string | null;
  closedSubmissionIds: string[];
}

export interface ReactivateRecordRequest {
  reason: string;
  baseRevision?: number;
  document?: RecordDocument;
  versions?: ProposedVersionInput[];
}

export interface ReactivateRecordResult {
  recordId: string;
  revision: number;
}

export interface RemoveVersionRequest {
  reason: string;
  /** What the screen showed: whether removing this version archives the video. */
  expectArchival: boolean;
}

export interface RemoveVersionResult {
  videoId: string;
  versionId: string;
  archivedVideoIds: string[];
}

export interface TransferReservedHashRequest {
  reason: string;
  targetVideoId: string;
  label?: string;
}

export interface TransferReservedHashResult {
  targetVideoId: string;
  versionId: string;
}

export interface ReassignmentRequestInput {
  oshash: string;
  targetVideoId: string;
  label?: string;
  reason: string;
}

// ---- History ----

export interface HistoryEntry {
  revision: number;
  publishedAt: string;
  author?: MemberRef | null;
  reviewer?: MemberRef | null;
  /** `direct`, `manual`, `automatic`, or `merge`; absent once the detail expired. */
  kind?: string | null;
  /** False once only who and when remain. */
  detailed: boolean;
  current: boolean;
  /** What the revision did to a video's file versions; Moderators and Administrators only, while detailed. */
  versionChanges?: RevisionVersionChanges | null;
}

/** One corrected field of a file version, before and after (absent when empty). */
export interface VersionFieldChange {
  from?: unknown;
  to?: unknown;
}

export interface RevisionVersionChanges {
  added?: string[] | null;
  removed?: string[] | null;
  corrected?: { versionId: string; changes: Record<string, VersionFieldChange> }[] | null;
}

export interface HistoryMerge {
  id: string;
  retiredId: string;
  mergedAt: string;
  mergedBy?: MemberRef | null;
  /** For Moderators and Administrators only. */
  reason?: string | null;
}

export interface HistoryView {
  total: number;
  mergeTotal: number;
  recordId: string;
  type: RecordType;
  state: string;
  currentRevision: number;
  entries: HistoryEntry[];
  merges: HistoryMerge[];
  mergedInto?: string | null;
}

export interface RevisionView {
  recordId: string;
  type: RecordType;
  entry: HistoryEntry;
  document: RecordDocument;
}

export interface RevisionComparison {
  recordId: string;
  type: RecordType;
  from: number;
  to: number;
  changes: FieldChange[];
}

export interface RestorationSubstitution {
  field: string;
  from: string;
  to: string;
}

export interface RestorationObstacle {
  code: string;
  message: string;
  field?: string | null;
  recordId?: string | null;
}

export interface RestorationPreview {
  recordId: string;
  revision: number;
  currentRevision: number;
  substitutions: RestorationSubstitution[];
  obstacles: RestorationObstacle[];
  /** The regular proposal preview with its review route; absent while an obstacle blocks the restoration. */
  proposal?: Preview | null;
  previewToken?: string | null;
}

// ---- Merges ----

export type MergeSide = 'survivor' | 'retired';

export interface MergeChoices {
  /** A side per single-valued field. */
  fields?: Record<string, MergeSide>;
  keepOtherNameAsAlternative?: boolean;
  /** Item keys to keep of a combined list over its limit. */
  keep?: Record<string, string[]>;
}

export interface MergeRequest {
  survivorId: string;
  retiredId: string;
  choices?: MergeChoices;
  reason?: string;
  previewToken?: string;
}

export interface MergeSideView {
  id: string;
  revision: number;
  label: string;
  versions: number;
  locked: boolean;
}

export type MergeFieldStatus =
  'same' | 'survivor_only' | 'retired_only' | 'conflict' | 'combined' | 'name';

export interface MergeField {
  field: string;
  status: MergeFieldStatus;
  survivor?: unknown;
  retired?: unknown;
  result?: unknown;
  choice?: MergeSide | null;
  choiceRequired: boolean;
  added?: string[] | null;
  dropped?: string[] | null;
  maxItems?: number | null;
  keepRequired: boolean;
}

export interface MergeIssue {
  code: string;
  message: string;
  field: string;
}

export interface MergePreview {
  type: RecordType;
  survivor: MergeSideView;
  retired: MergeSideView;
  fields: MergeField[];
  result: RecordDocument;
  unresolved: MergeIssue[];
  errors: PreviewMessage[];
  warnings: PreviewMessage[];
  versions?: { survivor: number; retired: number; total: number; limit: number } | null;
  incoming: { count: number; recordIds: string[] };
  closingSubmissions: number;
  /** Present when nothing blocks the merge and every choice is made. */
  previewToken?: string | null;
}

export interface MergeResult {
  mergeId: string;
  survivorId: string;
  retiredId: string;
  survivorRevision: number;
  repointedRecordIds: string[];
  movedVersions: number;
  closedSubmissionIds: string[];
}

export interface MergeView {
  id: string;
  type: RecordType;
  survivorId: string;
  retiredId: string;
  currentId: string;
  mergedBy?: MemberRef | null;
  mergedAt: string;
  reason: string;
  survivorRevision: number;
  /** Removed 30 days after the merge. */
  details?: Record<string, unknown> | null;
}

export interface MergeList {
  total: number;
  items: MergeView[];
}
