// Types for the first-party web API (/api/web). The server is the source of truth;
// keep these in sync with the backend contract. All names are camelCase.

export type Role = 'reader' | 'contributor' | 'trusted_contributor' | 'moderator' | 'administrator';

export type InvitableRole = 'reader' | 'contributor' | 'trusted_contributor';

export type RegistrationMode = 'invitation' | 'open';

export type EmailPolicy = 'disabled' | 'optional' | 'required';

export interface ShareInfo {
  name: string | null;
  hasLogo: boolean;
  registration: RegistrationMode;
  emailPolicy: EmailPolicy;
  artworkEnabled: boolean;
}

export interface Member {
  id: string;
  username: string;
  displayName?: string | null;
  role: Role;
}

export interface Session {
  member: Member;
  csrfToken: string;
}

export interface Bootstrap {
  share: ShareInfo;
  setup: 'pending' | 'complete';
  session: Session | null;
}

export interface SetupRequest {
  setupCode: string;
  shareName: string;
  administrator: {
    username: string;
    password: string;
    email?: string;
  };
  settings?: Record<string, unknown>;
}

export interface SignInRequest {
  username: string;
  password: string;
}

export interface InvitationInspection {
  role: InvitableRole;
  expiresAt: string;
  emailRestricted: boolean;
}

export interface RegistrationRequest {
  invitationToken?: string;
  username: string;
  password: string;
  email?: string;
  displayName?: string;
}

export type InvitationStatus = 'pending' | 'redeemed' | 'expired' | 'revoked';

export interface Invitation {
  id: string;
  role: InvitableRole;
  createdAt: string;
  expiresAt: string;
  status: InvitationStatus;
  redeemedBy?: string | null;
}

export interface InvitationList {
  items: Invitation[];
}

export interface CreateInvitationRequest {
  role: InvitableRole;
  validDays?: number;
}

export interface CreatedInvitation {
  id: string;
  role: InvitableRole;
  expiresAt: string;
  /** Returned only once, in the creation response. */
  link: string;
}

export type ApiKeyPermission = 'read' | 'confirm' | 'contribute' | 'manage_submissions';

export type ApiKeyStatus = 'active' | 'expired' | 'revoked';

export interface ApiKey {
  id: string;
  name: string;
  permissions: ApiKeyPermission[];
  createdAt: string;
  expiresAt?: string | null;
  lastUsedAt?: string | null;
  status: ApiKeyStatus;
}

export interface ApiKeyList {
  apiBaseUrl: string;
  items: ApiKey[];
}

export interface CreateApiKeyRequest {
  name: string;
  permissions?: ApiKeyPermission[];
  expiresAt?: string;
}

export interface CreatedApiKey {
  key: ApiKey;
  /** Returned only once, in the creation response. */
  secret: string;
}

export interface FieldError {
  field: string;
  code: string;
  message: string;
}

export interface ErrorBody {
  code: string;
  message: string;
  fields?: FieldError[];
}
