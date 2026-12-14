export const queryKeys = {
  bootstrap: ['bootstrap'] as const,
  invitations: ['admin', 'invitations'] as const,
  invitationInspection: (token: string) => ['invitation-inspection', token] as const,
  apiKeys: ['account', 'api-keys'] as const,
};
