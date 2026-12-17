// Types for confirming and reporting OSHash matches, the review of reported matches and hash blocks, and the cleanup
// after misuse (decision record 0016). The OSHash values here are published or blocked hashes, never lookup input.

import type { FileVersion, MemberRef, Role } from './types';

/**
 * A confirmation. `shareTechnicalDetails` is the member's explicit consent to send the optional details; without it
 * no detail may be sent. Width and height travel together.
 */
export interface ConfirmMatchRequest {
  shareTechnicalDetails?: boolean;
  fileSize?: number;
  width?: number;
  height?: number;
  durationSeconds?: number;
}

/** A technical detail that a confirmation filled because it was still empty. */
export type FilledField = 'fileSize' | 'resolution' | 'durationSeconds';

export interface ConfirmMatchResult {
  outcome: 'confirmed' | 'already_confirmed';
  filledFields: FilledField[];
  version: FileVersion;
}

export interface ReportMatchRequest {
  explanation: string;
  suggestedVideoId?: string;
}

/** `created` for a new report, `updated` when the member's open report on the match changed. */
export interface ReportMatchResult {
  id: string;
  outcome: 'created' | 'updated';
}

export type MatchReportStatus =
  'open' | 'dismissed' | 'removed' | 'reassigned' | 'blocked' | 'obsolete';

/**
 * `claim` when the member tried to add the OSHash to another video and the claim was flagged for reviewers; a claim
 * has no explanation. A report by the same member replaces the claim.
 */
export type MatchReportKind = 'report' | 'claim';

/** The member's own report with its outcome and the reviewer's reason. Other reporters are never named. */
export interface OwnMatchReport {
  id: string;
  videoId: string;
  versionId: string;
  oshash: string;
  kind: MatchReportKind;
  /** Absent for a claim. */
  explanation?: string | null;
  /** The suggested video, or for a claim the video the member claimed the OSHash for. */
  suggestedVideoId?: string | null;
  status: MatchReportStatus;
  createdAt: string;
  updatedAt: string;
  decidedAt?: string | null;
  decisionReason?: string | null;
  /** The reported video's title while it is published. */
  videoTitle?: string | null;
  /** The reported version's label, when it has one. */
  versionLabel?: string | null;
  /** The video left the published catalog; no archive details are given. */
  noLongerPublished?: boolean;
}

export interface OwnMatchReportList {
  total: number;
  items: OwnMatchReport[];
}

/** A video named in a review screen, with its catalog state such as `published` or `archived`. */
export interface VideoRef {
  id: string;
  title: string;
  state: string;
}

/** A reported association in the review queue. Several reports on one match form one item. */
export interface ReportedMatchItem {
  associationId: number;
  oshash: string;
  video: VideoRef;
  versionId: string;
  label?: string | null;
  openReports: number;
  /** Members who tried to add this OSHash to another video. */
  openClaims: number;
  confirmations: number;
  automaticObservations?: number;
  firstReportedAt: string;
  lastReportedAt: string;
}

/** One page of reported matches; `total` counts every match with open reports or claims. */
export interface ReportedMatchList {
  items: ReportedMatchItem[];
  total?: number;
  page?: number;
  pageSize?: number;
}

export interface MatchReportView {
  id: string;
  reporter?: MemberRef | null;
  kind: MatchReportKind;
  /** Absent for a claim. */
  explanation?: string | null;
  /** The suggested video, or for a claim the video the member claimed the OSHash for. */
  suggestedVideo?: VideoRef | null;
  createdAt: string;
  updatedAt: string;
}

/**
 * The decision screen of one reported association. `archivesVideo` is true when the match is its video's last valid
 * version, so Remove, Reassign, and Block archive the video.
 */
export interface ReportedMatchDetail {
  associationId: number;
  oshash: string;
  /** `live`, or how the association ended. */
  state: string;
  video: VideoRef;
  versionId: string;
  label?: string | null;
  fileSize?: number | null;
  width?: number | null;
  height?: number | null;
  durationSeconds?: number | null;
  supplier?: MemberRef | null;
  supplierRole: Role;
  suppliedAt: string;
  confirmations: number;
  automaticObservations?: number;
  openReports: number;
  openClaims: number;
  archivesVideo: boolean;
  reports: MatchReportView[];
}

export type ReportDecisionKind = 'dismiss' | 'remove' | 'reassign' | 'block';

/** `expectArchival` states the consequence the reviewer saw. Every decision except dismiss carries it. */
export interface DecideReportsRequest {
  decision: ReportDecisionKind;
  reason: string;
  expectArchival?: boolean;
  targetVideoId?: string;
  label?: string;
}

export interface DecideReportsResult {
  decision: ReportDecisionKind;
  resolvedReports: number;
  archivedVideoIds?: string[] | null;
  newVersionId?: string | null;
}

export interface HashBlock {
  id: number;
  oshash: string;
  reason: string;
  blockedAt: string;
  blockedBy?: MemberRef | null;
  active: boolean;
  liftedAt?: string | null;
  liftedBy?: MemberRef | null;
  liftReason?: string | null;
}

export interface HashBlockList {
  total: number;
  items: HashBlock[];
}

// ---- History of hash decisions ----

export type HashDecisionKind =
  'dismissed' | 'removed' | 'reassigned' | 'blocked' | 'block_lifted' | 'released';

/** One decision about an OSHash match: who took it, when, and why. */
export interface HashDecisionEntry {
  kind: HashDecisionKind;
  at: string;
  /** Absent for a former member and for archive retention. */
  by?: MemberRef | null;
  /** Absent where nobody wrote one, such as a version removed through an approved edit. */
  reason?: string | null;
  oshash: string;
  associationId?: number | null;
  video?: VideoRef | null;
  versionId?: string | null;
  /** The video that received the OSHash in a reassignment. */
  targetVideo?: VideoRef | null;
  /** Reports and claims the decision closed. */
  resolvedReports: number;
}

export interface HashDecisionList {
  items: HashDecisionEntry[];
  /** Every decision that matches the filters; the server pages the list. */
  total: number;
  page: number;
  pageSize: number;
}

/** A page of the hash history: its position and an optional kind of decision. */
export interface HashHistoryPageQuery {
  page?: number;
  pageSize?: number;
  kind?: HashDecisionKind | '';
}

// ---- Cleanup after misuse ----

export interface CleanupMember {
  id: string;
  username: string;
  role: Role;
  suspended: boolean;
}

/**
 * A live match the member supplied. `confirmedByOthers` marks matches other members confirmed; `lastValidVersion`
 * marks a match whose removal alone archives its published video.
 */
export interface SuppliedMatch {
  associationId: number;
  oshash: string;
  video: VideoRef;
  versionId: string;
  label?: string | null;
  suppliedAt: string;
  confirmations: number;
  confirmedByOthers: boolean;
  lastValidVersion: boolean;
}

export interface GivenConfirmation {
  confirmationId: number;
  associationId: number;
  oshash: string;
  video: VideoRef;
  versionId: string;
  label?: string | null;
  confirmedAt: string;
  automatic?: boolean;
}

export interface MemberHashContributions {
  matchTotal: number;
  confirmationTotal: number;
  member: CleanupMember;
  since?: string | null;
  matches: SuppliedMatch[];
  confirmations: GivenConfirmation[];
}

export interface CleanupSelection {
  associationIds: number[];
  confirmationIds: number[];
}

/** The selected entries with their marks and the published videos that would lose their last valid version. */
export interface CleanupPreview {
  matches: SuppliedMatch[];
  confirmations: GivenConfirmation[];
  archivedVideos: VideoRef[];
}

/** `expectedArchivedVideoIds` are the videos the preview showed. A different consequence at commit fails. */
export interface CleanupRemoveRequest extends CleanupSelection {
  reason: string;
  expectedArchivedVideoIds: string[];
}

export interface CleanupResult {
  removedMatches: number;
  removedConfirmations: number;
  archivedVideoIds: string[];
}
