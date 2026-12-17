import { apiRequest } from './client';
import { paths, withQuery } from './paths';
import type {
  SharedRecordReach,
  AddCommentRequest,
  AppNotification,
  CommentList,
  DecisionResult,
  MemberRef,
  NextInQueue,
  NotificationPage,
  QueuePreferences,
  QueueQuery,
  SubmissionComment,
  UnreadCount,
  AddVersionRequest,
  AddVersionResult,
  ApiKeyList,
  ApiUsage,
  ApproveResult,
  CatalogCollection,
  CatalogPage,
  CatalogQuery,
  ContributionLimits,
  Draft,
  DraftMerge,
  DraftList,
  HomeSummary,
  LinkCandidateList,
  MergeResolution,
  NamedSummary,
  Preview,
  ProposalItem,
  RecordType,
  RecordView,
  RejectResult,
  ReviewQueue,
  ReviewSubmission,
  SubmissionRevisionComparison,
  Submission,
  SubmissionDetail,
  SubmissionList,
  SubmissionStatus,
  SubmitResult,
  VideoSummary,
  Bootstrap,
  CreateApiKeyRequest,
  CreatedApiKey,
  CreatedInvitation,
  CreateInvitationRequest,
  InvitationInspection,
  InvitationList,
  RegistrationRequest,
  Session,
  SetupRequest,
  SignInRequest,
  IdentifyResult,
} from './types';
import type { SetupResult } from './membershipTypes';
import type { SignInStep } from './securityTypes';

export const api = {
  getBootstrap: (signal?: AbortSignal) => apiRequest<Bootstrap>('GET', paths.bootstrap, { signal }),

  completeSetup: (body: SetupRequest) =>
    apiRequest<SetupResult>('POST', paths.setup, { body, anonymous: true }),

  /** Starts a session, or answers 202 with the second-factor step when the account uses 2FA. */
  signIn: (body: SignInRequest) =>
    apiRequest<Session | SignInStep>('POST', paths.session, { body, anonymous: true }),

  signOut: () => apiRequest<undefined>('DELETE', paths.session),

  inspectInvitation: (token: string) =>
    apiRequest<InvitationInspection>('POST', paths.invitationInspect, {
      body: { token },
      anonymous: true,
    }),

  register: (body: RegistrationRequest) =>
    apiRequest<Session>('POST', paths.registration, { body, anonymous: true }),

  listInvitations: (signal?: AbortSignal, page?: number) =>
    apiRequest<InvitationList>('GET', withQuery(paths.adminInvitations, { page }), { signal }),

  createInvitation: (body: CreateInvitationRequest) =>
    apiRequest<CreatedInvitation>('POST', paths.adminInvitations, { body }),

  revokeInvitation: (id: string) => apiRequest<undefined>('POST', paths.adminInvitationRevoke(id)),

  listApiKeys: (signal?: AbortSignal, page?: number) =>
    apiRequest<ApiKeyList>('GET', withQuery(paths.apiKeys, { page }), { signal }),

  createApiKey: (body: CreateApiKeyRequest) =>
    apiRequest<CreatedApiKey>('POST', paths.apiKeys, { body }),

  revokeApiKey: (id: string) => apiRequest<undefined>('DELETE', paths.apiKey(id)),
  getApiUsage: (signal?: AbortSignal) => apiRequest<ApiUsage>('GET', paths.apiUsage, { signal }),

  getHome: (signal?: AbortSignal) => apiRequest<HomeSummary>('GET', paths.home, { signal }),

  listVideos: (query: CatalogQuery, signal?: AbortSignal) =>
    apiRequest<CatalogPage<VideoSummary>>('GET', catalogPath('videos', query), { signal }),
  listNamed: (
    collection: Exclude<CatalogCollection, 'videos'>,
    query: CatalogQuery,
    signal?: AbortSignal,
  ) => apiRequest<CatalogPage<NamedSummary>>('GET', catalogPath(collection, query), { signal }),
  getRecord: (id: string, signal?: AbortSignal) =>
    apiRequest<RecordView>('GET', paths.record(id), { signal }),
  getRecordReach: (id: string, signal?: AbortSignal) =>
    apiRequest<SharedRecordReach>('GET', paths.recordReach(id), { signal }),
  addVersion: (recordId: string, body: AddVersionRequest) =>
    apiRequest<AddVersionResult>('POST', paths.recordVersions(recordId), { body }),
  identify: (oshash: string, signal?: AbortSignal) =>
    apiRequest<IdentifyResult>('POST', paths.identify, { body: { oshash }, signal }),

  listDrafts: (signal?: AbortSignal, page?: number, recordId?: string) =>
    apiRequest<DraftList>('GET', withQuery(paths.drafts, { page, recordId }), { signal }),
  searchRecords: (type: RecordType, q: string, limit = 10, signal?: AbortSignal) =>
    apiRequest<LinkCandidateList>('GET', withQuery(paths.recordSearch, { type, q, limit }), {
      signal,
    }),

  getContributionLimits: (signal?: AbortSignal) =>
    apiRequest<ContributionLimits>('GET', paths.contributionLimits, { signal }),
  /** With `replaceDraftId` the member's existing draft is discarded in the same step, after confirmation. */
  createDraft: (items: ProposalItem[], replaceDraftId?: string) =>
    apiRequest<Draft>('POST', paths.drafts, {
      body: replaceDraftId ? { items, replaceDraftId } : { items },
    }),
  getDraft: (id: string, signal?: AbortSignal) =>
    apiRequest<Draft>('GET', paths.draft(id), { signal }),
  saveDraft: (id: string, version: number, items: ProposalItem[]) =>
    apiRequest<Draft>('PUT', paths.draft(id), { body: { version, items } }),
  discardDraft: (id: string) => apiRequest<undefined>('DELETE', paths.draft(id)),
  /** Combines local items with the latest saved draft against the items the editor started from. Saves nothing. */
  mergeDraft: (
    id: string,
    baseItems: ProposalItem[],
    items: ProposalItem[],
    resolutions: MergeResolution[] = [],
  ) =>
    apiRequest<DraftMerge>('POST', paths.draftMerge(id), {
      body: { baseItems, items, resolutions },
    }),
  /** Applies the latest published records to the draft with the author's resolutions. */
  resolveDraft: (id: string, version: number, resolutions: MergeResolution[]) =>
    apiRequest<Draft>('POST', paths.draftResolve(id), { body: { version, resolutions } }),
  previewDraft: (id: string, version: number, signal?: AbortSignal) =>
    apiRequest<Preview>('POST', paths.draftPreview(id), { body: { version }, signal }),
  submitDraft: (id: string, version: number, previewToken: string) =>
    apiRequest<SubmitResult>('POST', paths.draftSubmit(id), { body: { version, previewToken } }),

  listSubmissions: (
    status?: SubmissionStatus,
    signal?: AbortSignal,
    page?: number,
    section?: string,
  ) =>
    apiRequest<SubmissionList>('GET', withQuery(paths.submissions, { status, page, section }), {
      signal,
    }),
  getSubmission: (id: string, signal?: AbortSignal) =>
    apiRequest<SubmissionDetail>('GET', paths.submission(id), { signal }),
  previewRevision: (id: string, revision: number, items: ProposalItem[], signal?: AbortSignal) =>
    apiRequest<Preview>('POST', paths.submissionPreview(id), {
      body: { revision, items },
      signal,
    }),
  reviseSubmission: (id: string, revision: number, items: ProposalItem[], previewToken: string) =>
    apiRequest<SubmitResult>('POST', paths.submissionRevise(id), {
      body: { revision, items, previewToken },
    }),
  withdrawSubmission: (id: string) => apiRequest<Submission>('POST', paths.submissionWithdraw(id)),

  copySubmissionToDraft: (id: string) => apiRequest<Draft>('POST', paths.submissionCopy(id)),
  /** The submission's thread, from the author's viewpoint or a reviewer's. */
  listComments: (id: string, asReviewer: boolean, signal?: AbortSignal) =>
    apiRequest<CommentList>(
      'GET',
      asReviewer ? paths.reviewComments(id) : paths.submissionComments(id),
      { signal },
    ),
  addComment: (id: string, asReviewer: boolean, body: AddCommentRequest) =>
    apiRequest<SubmissionComment>(
      'POST',
      asReviewer ? paths.reviewComments(id) : paths.submissionComments(id),
      { body },
    ),

  /** Without filters the server applies the reviewer's saved preferences. */
  getReviewQueue: (query: QueueQuery = {}, signal?: AbortSignal) =>
    apiRequest<ReviewQueue>('GET', queuePath(query), { signal }),
  /** The submission Next in queue opens after `id` under the same filters, across every page of the queue. */
  getNextInQueue: (id: string, query: QueueQuery = {}, signal?: AbortSignal) =>
    apiRequest<NextInQueue>(
      'GET',
      queuePath({ ...query, page: undefined, pageSize: undefined }, paths.reviewNext(id)),
      { signal },
    ),
  getQueuePreferences: (signal?: AbortSignal) =>
    apiRequest<QueuePreferences>('GET', paths.reviewPreferences, { signal }),
  saveQueuePreferences: (preferences: QueuePreferences) =>
    apiRequest<QueuePreferences>('PUT', paths.reviewPreferences, { body: preferences }),
  requestChanges: (id: string, revision: number, reason: string) =>
    apiRequest<DecisionResult>('POST', paths.reviewRequestChanges(id), {
      body: { revision, reason },
    }),
  requireManualReview: (id: string, revision: number) =>
    apiRequest<DecisionResult>('POST', paths.reviewRequireManual(id), { body: { revision } }),
  closeSubmission: (id: string, revision: number, reason: string) =>
    apiRequest<DecisionResult>('POST', paths.reviewClose(id), { body: { revision, reason } }),
  /** Tells other reviewers that this member is looking at the revision. Returns everyone reviewing it now. */
  reviewHeartbeat: (id: string, revision: number) =>
    apiRequest<MemberRef[]>('POST', paths.reviewPresence(id), { body: { revision } }),
  leaveReview: (id: string) => apiRequest<undefined>('DELETE', paths.reviewPresence(id)),

  listNotifications: (
    query: { cursor?: string | null; limit?: number; unread?: boolean } = {},
    signal?: AbortSignal,
  ) =>
    apiRequest<NotificationPage>(
      'GET',
      withQuery(paths.notifications, {
        cursor: query.cursor ?? undefined,
        limit: query.limit,
        unread: query.unread ? 'true' : undefined,
      }),
      { signal },
    ),
  getUnreadCount: (signal?: AbortSignal) =>
    apiRequest<UnreadCount>('GET', paths.notificationsUnreadCount, { signal }),
  markNotificationRead: (id: AppNotification['id']) =>
    apiRequest<UnreadCount>('POST', paths.notificationRead(id)),
  markAllNotificationsRead: () => apiRequest<UnreadCount>('POST', paths.notificationsReadAll),
  getReviewSubmission: (id: string, signal?: AbortSignal) =>
    apiRequest<ReviewSubmission>('GET', paths.reviewSubmission(id), { signal }),
  /** What changed between two revisions; `from` must be earlier than `to`. */
  getSubmissionRevisionComparison: (id: string, from: number, to: number, signal?: AbortSignal) =>
    apiRequest<SubmissionRevisionComparison>(
      'GET',
      withQuery(paths.reviewRevisionCompare(id), { from, to }),
      { signal },
    ),
  approveSubmission: (id: string, revision: number, comment?: string) =>
    apiRequest<ApproveResult>('POST', paths.reviewApprove(id), {
      body: { revision, ...(comment ? { comment } : {}) },
    }),
  rejectSubmission: (id: string, revision: number, reason: string) =>
    apiRequest<RejectResult>('POST', paths.reviewReject(id), { body: { revision, reason } }),
};

/** The queue path with the filters as query parameters. Absent and null values are left out. */
export function queuePath(query: QueueQuery, base: string = paths.reviewSubmissions): string {
  const flag = (value: boolean | null | undefined) =>
    value === true ? 'true' : value === false ? 'false' : undefined;
  return withQuery(base, {
    sort: query.sort,
    contributor: query.contributor?.trim(),
    recordType: query.recordType,
    submittedFrom: query.submittedFrom,
    submittedTo: query.submittedTo,
    potentialDuplicates: flag(query.potentialDuplicates),
    resubmission: flag(query.resubmission),
    manualReview: flag(query.manualReview),
    phase: query.phase,
    returnedToMe: flag(query.returnedToMe),
    cursor: query.cursor,
    page: query.page,
    pageSize: query.pageSize,
  });
}

function catalogPath(collection: CatalogCollection, query: CatalogQuery): string {
  return withQuery(paths.catalog(collection), {
    ...query.filters,
    q: query.q?.trim(),
    page: query.page,
    pageSize: query.pageSize,
    sort: query.sort,
  });
}
