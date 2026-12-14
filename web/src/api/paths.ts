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
} as const;

/** The bundled share mark, used until an Administrator uploads a logo. */
export const DEFAULT_LOGO_URL = '/share.svg';

/** The single place that decides which image identifies the share. */
export function shareLogoUrl(share: { hasLogo: boolean } | undefined): string {
  return share?.hasLogo ? paths.logo : DEFAULT_LOGO_URL;
}
