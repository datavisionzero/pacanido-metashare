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
  apiKey: (id: string) => `${web}/account/api-keys/${encodeURIComponent(id)}`,
  logo: `${web}/logo`,
  home: `${web}/home`,
  catalog: (collection: string) => `${web}/catalog/${encodeURIComponent(collection)}`,
  record: (id: string) => `${web}/records/${encodeURIComponent(id)}`,
  recordSearch: `${web}/records/search`,
  recordVersions: (id: string) => `${web}/records/${encodeURIComponent(id)}/versions`,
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
  reviewSubmissions: `${web}/review/submissions`,
  reviewSubmission: (id: string) => `${web}/review/submissions/${encodeURIComponent(id)}`,
  reviewApprove: (id: string) => `${web}/review/submissions/${encodeURIComponent(id)}/approve`,
  reviewReject: (id: string) => `${web}/review/submissions/${encodeURIComponent(id)}/reject`,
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

/** The single place that decides which image identifies the share. */
export function shareLogoUrl(share: { hasLogo: boolean } | undefined): string {
  return share?.hasLogo ? paths.logo : DEFAULT_LOGO_URL;
}
