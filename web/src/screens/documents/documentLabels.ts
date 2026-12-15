import type { AcknowledgmentRestriction, DocumentKind } from '../../api';

/** The five community documents in the order the server lists them. */
export const DOCUMENT_KINDS: readonly DocumentKind[] = [
  'community_description',
  'community_rules',
  'contribution_guidelines',
  'privacy_policy',
  'legal_notice',
];

export const DOCUMENT_TITLES: Record<DocumentKind, string> = {
  community_description: 'Community Description',
  community_rules: 'Community Rules',
  contribution_guidelines: 'Contribution Guidelines',
  privacy_policy: 'Privacy Policy',
  legal_notice: 'Legal Notice',
};

export function isDocumentKind(value: string | undefined): value is DocumentKind {
  return DOCUMENT_KINDS.includes(value as DocumentKind);
}

/** The address of a community document. It works signed in and, for public documents, signed out. */
export function documentPath(kind: DocumentKind): string {
  return `/help/documents/${kind}`;
}

export const RESTRICTION_LABELS: Record<AcknowledgmentRestriction, string> = {
  none: 'No acknowledgment',
  read_only: 'Read-only access until acknowledged',
  full: 'Full restriction until acknowledged',
};

/** What a pending acknowledgment means for the member, in their own terms. */
export const PENDING_EFFECT: Record<Exclude<AcknowledgmentRestriction, 'none'>, string> = {
  read_only: 'You can browse, but changes are paused until you acknowledge it.',
  full: 'Acknowledge it to use the catalog again.',
};
