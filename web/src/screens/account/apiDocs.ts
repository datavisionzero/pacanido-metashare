import type { ApiKeyPermission } from '../../api';

// The API documentation that ships with each release. The web build copies docs/api/ to /api-docs/ (decision record
// 0024), so the links always match the running version. A server unit test checks that every path below exists.

export const API_DOCS_BASE = '/api-docs/';

const PACANIDO_COMMIT = 'daa6daba603aa6730abb2e0ded95e8aec8b38c1e';

export interface ApiDocLink {
  label: string;
  href: string;
  description: string;
}

export const INTEGRATION_GUIDE: ApiDocLink = {
  label: 'Integration guide',
  href: `${API_DOCS_BASE}integration-guide.md`,
  description: 'Both APIs in brief: keys, permissions per action, limits, examples, and versions.',
};

export const API_DOCS: readonly ApiDocLink[] = [
  INTEGRATION_GUIDE,
  {
    label: 'Metadata Source API',
    href: `${API_DOCS_BASE}metadata-source.md`,
    description: 'Read-only lookups, browsing, and search for pacanido libraries.',
  },
  {
    label: 'Metadata Source API contract (OpenAPI 3.1)',
    href: `${API_DOCS_BASE}vendor/pacanido-${PACANIDO_COMMIT}/contracts/metadata-source-v1.json`,
    description: 'The pinned pacanido contract, version 1.0.0-draft.8.',
  },
  {
    label: 'Contribution API',
    href: `${API_DOCS_BASE}contribution-v1.md`,
    description: 'Submitting and following catalog work from an external editor.',
  },
  {
    label: 'Contribution API contract (OpenAPI 3.1)',
    href: `${API_DOCS_BASE}contribution-v1.openapi.json`,
    description: 'Draft contract with permissions, errors, and examples per operation.',
  },
];

export interface Endpoint {
  operation: string;
  method: 'GET' | 'POST';
  path: string;
  permission: ApiKeyPermission;
}

/** Metadata Source API v1, relative to the API base URL. Every operation needs Read. */
export const SOURCE_ENDPOINTS: readonly Endpoint[] = [
  { operation: 'Discovery', method: 'GET', path: 'v1/capabilities', permission: 'read' },
  { operation: 'Lookup', method: 'POST', path: 'v1/lookup', permission: 'read' },
  { operation: 'Batch lookup', method: 'POST', path: 'v1/lookup/batch', permission: 'read' },
  { operation: 'Browse', method: 'POST', path: 'v1/catalog', permission: 'read' },
  { operation: 'Search', method: 'POST', path: 'v1/search', permission: 'read' },
  { operation: 'Artwork', method: 'GET', path: 'v1/artwork/{id}', permission: 'read' },
];

/** A discovery request that checks a key without sending library data. The key stays a placeholder. */
export function discoveryExample(apiBaseUrl: string): string {
  return `curl -H "Authorization: Bearer <your API key>" ${apiBaseUrl}v1/capabilities`;
}
