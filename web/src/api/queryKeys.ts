export const queryKeys = {
  bootstrap: ['bootstrap'] as const,
  invitations: ['admin', 'invitations'] as const,
  invitationInspection: (token: string) => ['invitation-inspection', token] as const,
  apiKeys: ['account', 'api-keys'] as const,
  apiUsage: ['account', 'api-usage'] as const,
  home: ['home'] as const,
  catalog: ['catalog'] as const,
  catalogList: (collection: string, query: object) => ['catalog', collection, query] as const,
  record: (id: string) => ['records', id] as const,
  records: ['records'] as const,
  recordReach: (id: string) => ['review', 'record-reach', id] as const,
  recordSearch: (type: string, q: string) => ['record-search', type, q] as const,
  // OSHash matches. Keys hold IDs and usernames only, never an OSHash.
  ownMatchReports: ['match-reports'] as const,
  reviewMatchReports: ['review', 'match-reports'] as const,
  reviewMatchReport: (associationId: number) => ['review', 'match-reports', associationId] as const,
  hashBlocks: ['review', 'hash-blocks'] as const,
  hashBlockList: (includeLifted: boolean) => ['review', 'hash-blocks', includeLifted] as const,
  hashHistory: ['review', 'hash-history'] as const,
  matchHistory: (associationId: number) => ['review', 'hash-history', associationId] as const,
  hashContributions: ['review', 'hash-contributions'] as const,
  hashContributionList: (username: string, since: string | null) =>
    ['review', 'hash-contributions', username, since] as const,
  contributionLimits: ['contributions', 'limits'] as const,
  drafts: ['contributions', 'drafts'] as const,
  draft: (id: string) => ['contributions', 'drafts', id] as const,
  preview: (id: string, version: number) => ['contributions', 'preview', id, version] as const,
  draftQuality: (id: string, version: number) =>
    ['contributions', 'quality', 'draft', id, version] as const,
  revisionQuality: (id: string, revision: number, content: string) =>
    ['contributions', 'quality', 'revision', id, revision, content] as const,
  submissions: ['contributions', 'submissions'] as const,
  submission: (id: string) => ['contributions', 'submissions', id] as const,
  reviewQueue: ['review', 'submissions'] as const,
  reviewQueueLists: ['review', 'submissions', 'list'] as const,
  reviewQueueList: (query: object) => ['review', 'submissions', 'list', query] as const,
  reviewSubmission: (id: string) => ['review', 'submissions', id] as const,
  reviewNext: (id: string, query: object) =>
    ['review', 'submissions', 'list', 'next', id, query] as const,
  reviewRevisionCompare: (id: string, from: number, to: number) =>
    ['review', 'submissions', id, 'revisions', from, to] as const,
  reviewPreferences: ['review', 'preferences'] as const,
  /** The thread of a submission, by viewpoint: the author's or a reviewer's. */
  comments: (id: string, asReviewer: boolean) =>
    ['comments', asReviewer ? 'review' : 'author', id] as const,
  notifications: ['notifications'] as const,
  notificationList: (unreadOnly: boolean) => ['notifications', 'list', unreadOnly] as const,
  unreadCount: ['notifications', 'unread-count'] as const,

  // Membership
  account: ['account', 'profile'] as const,
  documents: ['documents'] as const,
  document: (kind: string) => ['documents', kind] as const,
  adminDocuments: ['admin', 'documents'] as const,
  adminDocument: (kind: string) => ['admin', 'documents', kind] as const,
  adminDocumentRevision: (kind: string, revision: number) =>
    ['admin', 'documents', kind, 'revisions', revision] as const,
  adminSettings: ['admin', 'settings'] as const,
  audit: (filter: object) => ['admin', 'audit', filter] as const,
  auditAll: ['admin', 'audit'] as const,

  // Account security
  accountSecurity: ['account', 'security'] as const,
  accountDeletion: ['account', 'deletion'] as const,
  members: ['admin', 'members'] as const,
  memberList: (query: object) => ['admin', 'members', 'list', query] as const,
  member: (id: string) => ['admin', 'members', 'detail', id] as const,
};
