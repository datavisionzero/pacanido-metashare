import type { ApiKeyPermission } from '../../api';

// The API documentation that ships with each release. The web build copies docs/api/ to /api-docs/ (decision record
// 0024), so the links always match the running version. A server unit test checks that every path below exists.

export const API_DOCS_BASE = '/api-docs/';

const PACANIDO_COMMIT = '8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2';

export interface ApiDocLink {
  label: string;
  href: string;
  description: string;
}

export const INTEGRATION_GUIDE: ApiDocLink = {
  label: 'Integration guide',
  href: `${API_DOCS_BASE}integration-guide.md`,
  description:
    'Install Server and Editor, connect both and follow a video from publication to playback.',
};

export const INDEX_EXAMPLE: ApiDocLink = {
  label: 'Hash index example',
  href: `${API_DOCS_BASE}examples/source/05-hash-index.json`,
  description: 'Follow a snapshot, fetch a match and apply changes using a checkpoint.',
};

export const API_DOCS: readonly ApiDocLink[] = [
  INTEGRATION_GUIDE,
  {
    label: 'Metadata Source API',
    href: `${API_DOCS_BASE}metadata-source.md`,
    description: 'Connect a library, match files locally and read published metadata.',
  },
  {
    label: 'Metadata Source API contract (OpenAPI 3.1)',
    href: `${API_DOCS_BASE}vendor/pacanido-${PACANIDO_COMMIT}/contracts/metadata-source-v1.json`,
    description: 'The pinned pacanido contract, version 1.0.0-draft.9.',
  },
  {
    label: 'Contribution API',
    href: `${API_DOCS_BASE}contribution-v1.md`,
    description: 'Read profiles and records, add versions and follow proposals through review.',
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

export const INDEX_ENDPOINTS: readonly Endpoint[] = [
  { operation: 'Hash index', method: 'POST', path: 'v1/sync', permission: 'read' },
  { operation: 'Fetch video', method: 'POST', path: 'v1/video', permission: 'read' },
];

export const INDEX_USAGE =
  'Each index page and video fetch counts as one request. Libraries match files locally, so these requests add no hash checks and have no hit rate.';

/** A discovery request that checks a key without sending library data. The key stays a placeholder. */
export function discoveryExample(apiBaseUrl: string): string {
  return `curl -H "Authorization: Bearer <your API key>" ${apiBaseUrl}v1/capabilities`;
}
