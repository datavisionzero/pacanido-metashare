import { apiRequest } from './client';
import { paths } from './paths';
import type {
  ApiKeyList,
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
} from './types';

export const api = {
  getBootstrap: (signal?: AbortSignal) => apiRequest<Bootstrap>('GET', paths.bootstrap, { signal }),

  completeSetup: (body: SetupRequest) =>
    apiRequest<Record<string, never>>('POST', paths.setup, { body, anonymous: true }),

  signIn: (body: SignInRequest) =>
    apiRequest<Session>('POST', paths.session, { body, anonymous: true }),

  signOut: () => apiRequest<undefined>('DELETE', paths.session),

  inspectInvitation: (token: string) =>
    apiRequest<InvitationInspection>('POST', paths.invitationInspect, {
      body: { token },
      anonymous: true,
    }),

  register: (body: RegistrationRequest) =>
    apiRequest<Session>('POST', paths.registration, { body, anonymous: true }),

  listInvitations: (signal?: AbortSignal) =>
    apiRequest<InvitationList>('GET', paths.adminInvitations, { signal }),

  createInvitation: (body: CreateInvitationRequest) =>
    apiRequest<CreatedInvitation>('POST', paths.adminInvitations, { body }),

  revokeInvitation: (id: string) => apiRequest<undefined>('POST', paths.adminInvitationRevoke(id)),

  listApiKeys: (signal?: AbortSignal) => apiRequest<ApiKeyList>('GET', paths.apiKeys, { signal }),

  createApiKey: (body: CreateApiKeyRequest) =>
    apiRequest<CreatedApiKey>('POST', paths.apiKeys, { body }),

  revokeApiKey: (id: string) => apiRequest<undefined>('DELETE', paths.apiKey(id)),
};
