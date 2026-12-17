import type { MemberRef, RecordDocument, RecordType } from './types';

// Community content reports and restrictions (decision record 0021). Subjects are records, single fields, image uses,
// and member profiles. A report alone changes nothing; a reviewer dismisses it or hides the content.

export type ContentSubjectKind = 'record' | 'field' | 'image' | 'profile';

export interface ContentReportRequest {
  kind: ContentSubjectKind;
  recordId?: string;
  field?: string;
  imageId?: string;
  username?: string;
  explanation: string;
}

export interface ContentReportResult {
  id: string;
  /** `created` for a new report, `updated` when the member's open report on this subject changed. */
  outcome: 'created' | 'updated';
  subjectKey: string;
}

export type ContentReportStatus = 'open' | 'dismissed' | 'hidden' | 'closed';

/** One of the member's own reports. Other reporters are never named. */
export interface OwnContentReport {
  id: string;
  kind: ContentSubjectKind;
  subjectKey: string;
  recordId?: string;
  /** The reported record's type and title, sent only while members can see the record and its name. */
  recordType?: RecordType;
  recordTitle?: string;
  field?: string;
  imageId?: string;
  username?: string;
  explanation: string;
  status: ContentReportStatus;
  createdAt: string;
  updatedAt: string;
  resolvedAt?: string | null;
  decisionReason?: string;
}

export interface OwnContentReportList {
  total: number;
  items: OwnContentReport[];
}

/** A reported subject with open reports in the review queue or administration. */
export interface ReportedSubject {
  subjectKey: string;
  kind: ContentSubjectKind;
  recordId?: string;
  recordType?: RecordType;
  /** The record's label, unfiltered: only reviewers receive it. */
  title?: string;
  field?: string;
  imageId?: string;
  username?: string;
  openReports: number;
  firstReportedAt: string;
  lastReportedAt: string;
}

/** One page of reported subjects; `total` counts every subject with open reports. */
export interface ReportedSubjectList {
  items: ReportedSubject[];
  total?: number;
  page?: number;
  pageSize?: number;
}

/** A page of a moderation queue, one-based. */
export interface QueuePage {
  cursor?: string;
  q?: string;
  page?: number;
  pageSize?: number;
}

export interface ReviewContentReport {
  id: string;
  reporter: MemberRef;
  explanation: string;
  recordRevision?: number | null;
  status: ContentReportStatus;
  createdAt: string;
  updatedAt: string;
}

export interface RestrictionPart {
  scope: 'record' | 'field' | 'image' | 'profile';
  recordId?: string;
  field?: string;
  imageId?: string;
  active: boolean;
}

export type ContentDecisionOutcome = 'dismissed' | 'hidden';

export interface ContentDecision {
  id: string;
  kind: ContentSubjectKind;
  subjectKey: string;
  recordId?: string;
  field?: string;
  imageId?: string;
  username?: string;
  outcome: ContentDecisionOutcome;
  reason: string;
  decidedBy: MemberRef;
  decidedAt: string;
  restrictions: RestrictionPart[];
  reports: number;
  /** A hidden decision that is not reversed. */
  active: boolean;
  reversedAt?: string;
  reversedBy?: MemberRef;
  reversalReason?: string;
}

export interface ContentDecisionList {
  total: number;
  items: ContentDecision[];
}

export interface ReportedValue {
  revision: number;
  value: unknown;
}

/** The unfiltered material for moderation. Which members are set depends on the subject kind. */
export interface RestrictedMaterial {
  recordState?: string;
  currentRevision?: number;
  document?: RecordDocument;
  fieldValue?: unknown;
  reportedValues?: ReportedValue[];
  withheld?: boolean;
  hiddenFields?: string[];
  imagePurpose?: string;
  imageHidden?: boolean;
  displayName?: string;
  /** The member's short profile bio, for profile subjects. */
  bio?: string;
  pictureId?: string;
  profileRestricted?: boolean;
}

export interface ReportedSubjectDetail {
  subjectKey: string;
  kind: ContentSubjectKind;
  recordId?: string;
  field?: string;
  imageId?: string;
  username?: string;
  material: RestrictedMaterial;
  reports: ReviewContentReport[];
  decisions: ContentDecision[];
  /** Every report of the subject; `reports` shows at most 500, open ones first. */
  totalReports?: number;
}

export type ContentDecisionKind = 'dismiss' | 'hide';

export interface ContentDecisionRequest {
  decision: ContentDecisionKind;
  reason: string;
  /** For a record report: hide only these fields instead of withholding the whole record. */
  fields?: string[];
}

/** A record as an authorized reviewer inspects it, unfiltered, with every hidden part named. */
export interface RestrictedRecord {
  id: string;
  type: RecordType;
  state: string;
  revision: number;
  document: RecordDocument;
  withheld: boolean;
  hiddenFields: string[];
  hiddenImageIds: string[];
  decisions: ContentDecision[];
}
