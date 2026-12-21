import { PageTitle } from '../../app/shell/PageTitle';
import { useState } from 'react';
import { Link } from 'react-router';
import { ExternalLink, KeyRound, Plus } from 'lucide-react';
import {
  isApiError,
  useApiKeys,
  useRevokeApiKey,
  type ApiKey,
  type ApiKeyRecentUsage,
  type ApiKeyStatus,
} from '../../api';
import { useDocumentTitle, useSignedInMember } from '../../app/useSession';
import {
  Badge,
  Button,
  ConfirmDialog,
  CopyField,
  EmptyState,
  LoadingState,
  ServiceFailureState,
  Table,
  ScrollFooter,
  ListCount,
  useToast,
  type BadgeTone,
  type Column,
} from '../../components';
import { formatDate, formatDateTime } from '../../lib/format';
import { formatRate } from '../admin/dashboard/dashboardFormat';
import {
  API_DOCS,
  INDEX_ENDPOINTS,
  INDEX_EXAMPLE,
  INDEX_USAGE,
  SOURCE_ENDPOINTS,
  discoveryExample,
} from './apiDocs';
import { ApiUsagePanel } from './ApiUsagePanel';
import { ConnectionProfile } from './ConnectionProfile';
import { EditorConnectionSteps } from './EditorConnectionSteps';
import { CreateApiKeyDialog } from './CreateApiKeyDialog';
import {
  KEY_BOUNDARY,
  RECOMMENDATIONS,
  allowedFor,
  permissionLabel,
  permissionList,
} from './permissions';
import './ApiAccessPage.css';

/** The walkthrough in Help. */
const CONNECT_GUIDE_PATH = '/help/connect-pacanido';

const STATUS: Record<ApiKeyStatus, { label: string; tone: BadgeTone }> = {
  active: { label: 'Active', tone: 'success' },
  expired: { label: 'Expired', tone: 'warning' },
  revoked: { label: 'Revoked', tone: 'neutral' },
};

/**
 * How well a key's lookups matched over the last 30 days, shown only to the key's owner (decision
 * records 0027 #2 and 0034 #2). The hit rate counts matches against matches plus misses, like the
 * administration dashboard.
 */
function KeyUsage({ usage }: { usage?: ApiKeyRecentUsage | null }) {
  if (!usage || usage.sourceRequests === 0) return <span className="text-meta">No requests</span>;
  const answered = usage.matches + usage.misses;
  return (
    <span className="api-key-lookups">
      <span>
        {usage.sourceRequests.toLocaleString('en')}{' '}
        {usage.sourceRequests === 1 ? 'request' : 'requests'}
      </span>
      {usage.hashChecks === 0 ? (
        <span className="text-meta">No lookups</span>
      ) : (
        <>
          <span className="text-meta">
            {usage.hashChecks.toLocaleString('en')} {usage.hashChecks === 1 ? 'check' : 'checks'}
            {answered > 0 && <> · {formatRate(usage.matches / answered)} found</>}
          </span>
          <span className="text-meta">
            {usage.matches.toLocaleString('en')} {usage.matches === 1 ? 'match' : 'matches'},{' '}
            {usage.misses.toLocaleString('en')} {usage.misses === 1 ? 'miss' : 'misses'}
          </span>
        </>
      )}
    </span>
  );
}

/** Personal API keys and instructions for connecting pacanido. */
export function ApiAccessPage() {
  useDocumentTitle('API access');
  const member = useSignedInMember();
  const keys = useApiKeys();
  const revoke = useRevokeApiKey();
  const toast = useToast();
  const [creating, setCreating] = useState(false);
  const [replacing, setReplacing] = useState<ApiKey | null>(null);
  const [revoking, setRevoking] = useState<ApiKey | null>(null);

  const columns: Column<ApiKey>[] = [
    { key: 'name', header: 'Name', rowHeader: true, render: (key) => key.name },
    {
      key: 'permissions',
      header: 'Permissions',
      hideOnPhone: true,
      render: (key) => key.permissions.map(permissionLabel).join(', '),
    },
    {
      key: 'created',
      header: 'Created',
      hideOnPhone: true,
      render: (key) => formatDate(key.createdAt),
    },
    {
      key: 'used',
      header: 'Last used',
      hideOnPhone: true,
      render: (key) => (key.lastUsedAt ? formatDateTime(key.lastUsedAt) : 'Never'),
    },
    {
      key: 'usage',
      header: 'Source API, last 30 days',
      hideOnPhone: true,
      render: (key) => <KeyUsage usage={key.recentUsage} />,
    },
    {
      key: 'expires',
      header: 'Expires',
      render: (key) => (key.expiresAt ? formatDate(key.expiresAt) : 'Never'),
    },
    {
      key: 'status',
      header: 'Status',
      render: (key) => <Badge tone={STATUS[key.status].tone}>{STATUS[key.status].label}</Badge>,
    },
    {
      key: 'actions',
      header: <span className="visually-hidden">Actions</span>,
      align: 'end',
      render: (key) =>
        key.status === 'active' && (
          <span className="api-key-actions">
            <Button
              variant="quiet"
              size="small"
              onClick={() => setReplacing(key)}
              aria-label={`Replace ${key.name}`}
            >
              Replace
            </Button>
            <Button
              variant="quiet"
              size="small"
              onClick={() => {
                revoke.reset();
                setRevoking(key);
              }}
              aria-label={`Revoke ${key.name}`}
            >
              Revoke
            </Button>
          </span>
        ),
    },
  ];

  const confirmRevoke = () => {
    if (!revoking) return;
    const name = revoking.name;
    revoke.mutate(revoking.id, {
      onSuccess: () => {
        setRevoking(null);
        toast.show({ message: `${name} was revoked.` });
      },
    });
  };

  const apiBaseUrl = keys.data?.apiBaseUrl;
  const index = keys.data?.hashIndexAvailable;
  const endpoints = index ? [...SOURCE_ENDPOINTS, ...INDEX_ENDPOINTS] : SOURCE_ENDPOINTS;

  const docs = index ? [...API_DOCS, INDEX_EXAMPLE] : API_DOCS;

  return (
    <div className="page page-narrow api-access-page">
      <PageTitle help="Connect pacanido and other applications with a personal API key.">
        API access
      </PageTitle>

      <section className="section" aria-labelledby="keys-heading">
        <div className="section-heading">
          <h2 id="keys-heading">Personal API keys</h2>
          <Button
            variant="primary"
            icon={<Plus />}
            aria-haspopup="dialog"
            onClick={() => {
              setReplacing(null);
              setCreating(true);
            }}
          >
            Create key
          </Button>
        </div>
        {keys.data && <ListCount total={keys.data.total} singular="key" />}
        {keys.isPending ? (
          <LoadingState label="Loading API keys" rows={3} />
        ) : keys.isError && !keys.data ? (
          <ServiceFailureState
            compact
            error={keys.error}
            onRetry={() => void keys.refetch()}
            retrying={keys.isFetching}
          />
        ) : keys.data.items.length === 0 ? (
          <EmptyState icon={<KeyRound />} title="No API keys yet" compact headingLevel={3}>
            <p>Create a key for each application that connects to this share.</p>
          </EmptyState>
        ) : (
          <div className="list-results">
            <Table
              caption="Personal API keys"
              columns={columns}
              rows={keys.data.items}
              rowKey={(key) => key.id}
            />
            <ScrollFooter list={keys} count={keys.data.items.length} />
          </div>
        )}
        {index && <p className="text-meta">{INDEX_USAGE}</p>}
        <p className="text-meta">
          Create a separate key for each application, so you can revoke one without interrupting the
          others. To rotate a key, use <strong>Replace</strong>, switch the application to the new
          secret, and revoke the old key once the new one shows a <strong>Last used</strong> time.
          If your role changes, a key loses permissions the new role lacks and never gains new ones.{' '}
          {KEY_BOUNDARY}
        </p>
      </section>

      <ApiUsagePanel />

      <section className="section" aria-labelledby="connect-heading">
        <div className="section-heading">
          <h2 id="connect-heading">Connect pacanido</h2>
          <Link to={CONNECT_GUIDE_PATH}>Step-by-step guide</Link>
        </div>
        {apiBaseUrl && (
          <CopyField
            label="API base URL"
            value={apiBaseUrl}
            hint="Use this address in both applications. Create a separate key for each."
          />
        )}
        <ConnectionProfile />
        {apiBaseUrl && (
          <div className="api-connections">
            <section className="stack" aria-labelledby="connect-server-heading">
              <h3 id="connect-server-heading">pacanido Server</h3>
              <ol className="steps">
                <li>
                  Create a key with <strong>Read</strong>. Add <strong>Confirm</strong> only for
                  optional match observations.
                </li>
                <li>
                  Open <strong>Metadata sources → Add source → Connect an API source</strong>. Paste
                  the base URL into <strong>API endpoint</strong> and the secret into{' '}
                  <strong>API key</strong>.
                </li>
                {index ? (
                  <li>
                    Use a server that supports Contribution API draft 4. Leave libraries unselected
                    and choose <strong>Connect source</strong>. Open{' '}
                    <strong>Libraries → your library → Settings → Metashare</strong>. Choose{' '}
                    <strong>Preview binding</strong> and check the profile and{' '}
                    <strong>Local hash index</strong>. Confirming replaces the library’s
                    descriptions with published metadata.
                  </li>
                ) : (
                  <li>
                    <strong>Remote lookup</strong> sends OSHashes, including unmatched ones. If you
                    agree, select the library and choose <strong>Connect source</strong>. Recheck
                    unmatched files after publication.
                  </li>
                )}
              </ol>
            </section>
            <section className="stack" aria-labelledby="connect-editor-heading">
              <h3 id="connect-editor-heading">pacanido Editor</h3>
              <EditorConnectionSteps />
            </section>
          </div>
        )}
        {index && (
          <p className="text-secondary">
            The server checks for new matches locally every 15 minutes by default. Unmatched hashes
            stay on the server. A proposal awaiting review can match only after publication.
          </p>
        )}
      </section>

      <section className="section" aria-labelledby="recommended-heading">
        <h2 id="recommended-heading">Permissions each application needs</h2>
        <table className="table api-access-table">
          <caption className="visually-hidden">Recommended key permissions</caption>
          <thead>
            <tr>
              <th scope="col">Application</th>
              <th scope="col">Permissions</th>
            </tr>
          </thead>
          <tbody>
            {RECOMMENDATIONS.map((recommendation) => (
              <tr key={recommendation.application}>
                <th scope="row">{recommendation.application}</th>
                <td>
                  {permissionList(recommendation.permissions)}
                  {!allowedFor(member.role, recommendation.permissions) && (
                    <span className="text-meta"> · needs the Contributor role</span>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </section>

      <section className="section" aria-labelledby="docs-heading">
        <h2 id="docs-heading">Endpoints and documentation</h2>
        <details className="api-endpoints">
          <summary>Metadata Source API endpoints</summary>
          <table className="table api-access-table">
            <caption className="visually-hidden">Metadata Source API endpoints</caption>
            <thead>
              <tr>
                <th scope="col">Operation</th>
                <th scope="col">Request</th>
                <th scope="col">Permission</th>
              </tr>
            </thead>
            <tbody>
              {endpoints.map((endpoint) => (
                <tr key={endpoint.path}>
                  <th scope="row">{endpoint.operation}</th>
                  <td>
                    <code>
                      {endpoint.method} {endpoint.path}
                    </code>
                  </td>
                  <td>{permissionLabel(endpoint.permission)}</td>
                </tr>
              ))}
            </tbody>
          </table>
          <p className="text-meta">
            The Contribution API uses <code>contributions/v1/</code> under the same base URL. Each
            operation lists the permission it needs in its contract. Check a key without sending
            library data:
          </p>
          {apiBaseUrl && <pre className="api-example">{discoveryExample(apiBaseUrl)}</pre>}
        </details>
        <ul className="api-docs">
          {docs.map((doc) => (
            <li key={doc.href}>
              <a href={doc.href} target="_blank" rel="noreferrer">
                {doc.label}
                <ExternalLink aria-hidden="true" />
              </a>
              <span className="text-meta">{doc.description}</span>
            </li>
          ))}
        </ul>
      </section>

      {(creating || replacing) && (
        <CreateApiKeyDialog
          // A new instance per key to replace, so the form starts from that key.
          key={replacing?.id ?? 'new'}
          role={member.role}
          replacing={replacing}
          onClose={() => {
            setCreating(false);
            setReplacing(null);
          }}
        />
      )}
      <ConfirmDialog
        open={revoking !== null}
        title={`Revoke ${revoking?.name ?? 'this key'}?`}
        confirmLabel="Revoke key"
        pending={revoke.isPending}
        error={
          revoke.isError
            ? isApiError(revoke.error)
              ? revoke.error.message
              : 'The key could not be revoked.'
            : null
        }
        onConfirm={confirmRevoke}
        onCancel={() => setRevoking(null)}
      >
        <p>
          Applications that use <strong>{revoking?.name}</strong> stop working immediately. Your
          other keys keep working. This cannot be undone.
        </p>
      </ConfirmDialog>
    </div>
  );
}
