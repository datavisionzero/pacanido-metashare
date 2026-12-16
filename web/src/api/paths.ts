// Every endpoint path the web app calls. Change a route here and nowhere else.

const web = '/api/web';

export const paths = {
  bootstrap: `${web}/bootstrap`,
  setup: `${web}/setup`,
  session: `${web}/session`,
  registration: `${web}/registration`,
  invitationInspect: `${web}/invitations/inspect`,
  adminInvitations: `${web}/admin/invitations`,
  adminInvitationRevoke: (id: string) =>
    `${web}/admin/invitations/${encodeURIComponent(id)}/revoke`,
  apiKeys: `${web}/account/api-keys`,
  apiUsage: `${web}/account/api-usage`,
  apiKey: (id: string) => `${web}/account/api-keys/${encodeURIComponent(id)}`,
  logo: `${web}/share/logo`,
  home: `${web}/home`,
  // Statistics: community totals for every member, the dashboard for Administrators.
  communityStatistics: `${web}/statistics/community`,
  adminDashboard: `${web}/admin/dashboard`,
  catalog: (collection: string) => `${web}/catalog/${encodeURIComponent(collection)}`,
  record: (id: string) => `${web}/records/${encodeURIComponent(id)}`,
  recordSearch: `${web}/records/search`,
  /** The full reach of a shared record, for reviewers. */
  recordReach: (id: string) => `${web}/review/records/${encodeURIComponent(id)}/reach`,
  /** Identify a video: the OSHash goes in the body, never into this path. */
  identify: `${web}/identify`,
  recordVersions: (id: string) => `${web}/records/${encodeURIComponent(id)}/versions`,
  // OSHash matches: confirmations, reports, their review, hash blocks, and the cleanup after misuse. Only IDs and
  // usernames go into these paths; an OSHash never does.
  versionConfirm: (videoId: string, versionId: string) =>
    `${web}/records/${encodeURIComponent(videoId)}/versions/${encodeURIComponent(versionId)}/confirm`,
  versionReports: (videoId: string, versionId: string) =>
    `${web}/records/${encodeURIComponent(videoId)}/versions/${encodeURIComponent(versionId)}/reports`,
  ownMatchReports: `${web}/match-reports`,
  ownMatchReport: (id: string) => `${web}/match-reports/${encodeURIComponent(id)}`,
  reviewMatchReports: `${web}/review/match-reports`,
  reviewMatchReport: (associationId: number) => `${web}/review/match-reports/${associationId}`,
  reviewMatchReportDecide: (associationId: number) =>
    `${web}/review/match-reports/${associationId}/decide`,
  reviewMatchReportHistory: (associationId: number) =>
    `${web}/review/match-reports/${associationId}/history`,
  reviewHashHistory: `${web}/review/hash-history`,
  reviewHashHistorySearch: `${web}/review/hash-history/search`,
  reviewHashBlocks: `${web}/review/hash-blocks`,
  reviewHashBlockLift: (id: number) => `${web}/review/hash-blocks/${id}/lift`,
  reviewHashContributions: (username: string) =>
    `${web}/review/members/${encodeURIComponent(username)}/hash-contributions`,
  reviewHashContributionsPreview: (username: string) =>
    `${web}/review/members/${encodeURIComponent(username)}/hash-contributions/preview`,
  reviewHashContributionsRemove: (username: string) =>
    `${web}/review/members/${encodeURIComponent(username)}/hash-contributions/remove`,
  contributionLimits: `${web}/contributions/limits`,
  drafts: `${web}/contributions/drafts`,
  draft: (id: string) => `${web}/contributions/drafts/${encodeURIComponent(id)}`,
  draftPreview: (id: string) => `${web}/contributions/drafts/${encodeURIComponent(id)}/preview`,
  draftSubmit: (id: string) => `${web}/contributions/drafts/${encodeURIComponent(id)}/submit`,
  draftMerge: (id: string) => `${web}/contributions/drafts/${encodeURIComponent(id)}/merge`,
  draftResolve: (id: string) => `${web}/contributions/drafts/${encodeURIComponent(id)}/resolve`,
  submissions: `${web}/contributions/submissions`,
  submission: (id: string) => `${web}/contributions/submissions/${encodeURIComponent(id)}`,
  submissionPreview: (id: string) =>
    `${web}/contributions/submissions/${encodeURIComponent(id)}/preview`,
  submissionRevise: (id: string) =>
    `${web}/contributions/submissions/${encodeURIComponent(id)}/revise`,
  submissionWithdraw: (id: string) =>
    `${web}/contributions/submissions/${encodeURIComponent(id)}/withdraw`,
  submissionCopy: (id: string) => `${web}/contributions/submissions/${encodeURIComponent(id)}/copy`,
  submissionComments: (id: string) =>
    `${web}/contributions/submissions/${encodeURIComponent(id)}/comments`,
  reviewPreferences: `${web}/review/preferences`,
  reviewSubmissions: `${web}/review/submissions`,
  reviewSubmission: (id: string) => `${web}/review/submissions/${encodeURIComponent(id)}`,
  reviewNext: (id: string) => `${web}/review/submissions/${encodeURIComponent(id)}/next`,
  reviewApprove: (id: string) => `${web}/review/submissions/${encodeURIComponent(id)}/approve`,
  reviewReject: (id: string) => `${web}/review/submissions/${encodeURIComponent(id)}/reject`,
  reviewRequestChanges: (id: string) =>
    `${web}/review/submissions/${encodeURIComponent(id)}/request-changes`,
  reviewRequireManual: (id: string) =>
    `${web}/review/submissions/${encodeURIComponent(id)}/require-manual-review`,
  reviewClose: (id: string) => `${web}/review/submissions/${encodeURIComponent(id)}/close`,
  reviewComments: (id: string) => `${web}/review/submissions/${encodeURIComponent(id)}/comments`,
  reviewRevisionCompare: (id: string) =>
    `${web}/review/submissions/${encodeURIComponent(id)}/revisions/compare`,
  reviewPresence: (id: string) => `${web}/review/submissions/${encodeURIComponent(id)}/presence`,

  // Notifications
  notifications: `${web}/notifications`,
  notificationsUnreadCount: `${web}/notifications/unread-count`,
  notificationRead: (id: string) => `${web}/notifications/${encodeURIComponent(id)}/read`,
  notificationsReadAll: `${web}/notifications/read-all`,

  // Membership: account email, community documents, share settings, and the audit log.
  account: `${web}/account`,
  accountEmail: `${web}/account/email`,
  accountEmailVerification: `${web}/account/email/verification`,
  accountEmailVerify: `${web}/account/email/verify`,
  documents: `${web}/documents`,
  document: (kind: string) => `${web}/documents/${encodeURIComponent(kind)}`,
  documentAcknowledgment: (kind: string) =>
    `${web}/documents/${encodeURIComponent(kind)}/acknowledgment`,
  adminDocuments: `${web}/admin/documents`,
  adminDocument: (kind: string) => `${web}/admin/documents/${encodeURIComponent(kind)}`,
  adminDocumentRevision: (kind: string, revision: number) =>
    `${web}/admin/documents/${encodeURIComponent(kind)}/revisions/${revision}`,
  adminDocumentDraft: (kind: string) => `${web}/admin/documents/${encodeURIComponent(kind)}/draft`,
  adminDocumentPublish: (kind: string) =>
    `${web}/admin/documents/${encodeURIComponent(kind)}/publish`,
  adminDocumentSettings: (kind: string) =>
    `${web}/admin/documents/${encodeURIComponent(kind)}/settings`,
  adminSettings: `${web}/admin/settings`,
  adminSettingsEmailTest: `${web}/admin/settings/email/test`,
  adminAudit: `${web}/admin/audit`,

  // Account security: the second sign-in step, password recovery, 2FA, deletion, and member management.
  sessionSecondFactor: `${web}/session/second-factor`,
  accountSecurity: `${web}/account/security`,
  accountPassword: `${web}/account/password`,
  accountDisplayName: `${web}/account/display-name`,
  accountRecoveryCodes: `${web}/account/recovery-codes`,
  twoFactorEnrollment: `${web}/account/two-factor/enrollment`,
  twoFactorEnrollmentVerify: `${web}/account/two-factor/enrollment/verify`,
  twoFactorDisable: `${web}/account/two-factor/disable`,
  twoFactorBackupCodes: `${web}/account/two-factor/backup-codes`,
  accountDeletion: `${web}/account/deletion`,
  accountDeletionCancel: `${web}/account/deletion/cancel`,
  recoveryEmail: `${web}/password-recovery/email`,
  recoveryEmailReset: `${web}/password-recovery/email/reset`,
  recoveryCode: `${web}/password-recovery/code`,
  adminMembers: `${web}/admin/members`,
  adminMember: (id: string) => `${web}/admin/members/${encodeURIComponent(id)}`,
  adminMemberRole: (id: string) => `${web}/admin/members/${encodeURIComponent(id)}/role`,
  adminMemberSuspension: (id: string) =>
    `${web}/admin/members/${encodeURIComponent(id)}/suspension`,
  adminMemberRecoveryCode: (id: string) =>
    `${web}/admin/members/${encodeURIComponent(id)}/recovery-code`,
  adminMemberTwoFactorReset: (id: string) =>
    `${web}/admin/members/${encodeURIComponent(id)}/two-factor/reset`,
} as const;

/** Appends the defined, non-empty parameters as a query string. */
export function withQuery(
  path: string,
  params: Record<string, string | number | undefined | null>,
): string {
  const search = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value === undefined || value === null || value === '') continue;
    search.set(key, String(value));
  }
  const query = search.toString();
  return query ? `${path}?${query}` : path;
}

/** The bundled share mark, used until an Administrator uploads a logo. */
export const DEFAULT_LOGO_URL = '/share.svg';

// The logo keeps its address when an Administrator replaces it; a revision in the query makes pages load it again.
let shareLogoRevision = 0;

/** Marks the share logo as changed, so the next render asks for the new image. */
export function bumpShareLogoRevision(): void {
  shareLogoRevision += 1;
}

/** The single place that decides which image identifies the share. */
export function shareLogoUrl(share: { hasLogo: boolean } | undefined): string {
  if (!share?.hasLogo) return DEFAULT_LOGO_URL;
  return shareLogoRevision > 0 ? `${paths.logo}?v=${shareLogoRevision.toString()}` : paths.logo;
}
