import { useState } from 'react';
import { KeyRound, Plus } from 'lucide-react';
import { isApiError, useApiKeys, useRevokeApiKey, type ApiKey, type ApiKeyStatus } from '../../api';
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
  useToast,
  type BadgeTone,
  type Column,
} from '../../components';
import { formatDate, formatDateTime } from '../../lib/format';
import { CreateApiKeyDialog } from './CreateApiKeyDialog';
import { permissionLabel } from './permissions';
import './ApiAccessPage.css';

const STATUS: Record<ApiKeyStatus, { label: string; tone: BadgeTone }> = {
  active: { label: 'Active', tone: 'success' },
  expired: { label: 'Expired', tone: 'warning' },
  revoked: { label: 'Revoked', tone: 'neutral' },
};

/** Personal API keys and instructions for connecting pacanido. */
export function ApiAccessPage() {
  useDocumentTitle('API access');
  const member = useSignedInMember();
  const keys = useApiKeys();
  const revoke = useRevokeApiKey();
  const toast = useToast();
  const [creating, setCreating] = useState(false);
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

  return (
    <div className="page page-narrow">
      <div className="page-heading">
        <h1>API access</h1>
        <p>Connect pacanido and other applications with a personal API key.</p>
      </div>

      <section className="section" aria-labelledby="connect-heading">
        <h2 id="connect-heading">Connect pacanido</h2>
        {keys.data && (
          <CopyField
            label="API base URL"
            value={keys.data.apiBaseUrl}
            hint="Applications append their paths to this address."
          />
        )}
        <ol className="steps">
          <li>
            In pacanido, open <strong>Metadata sources → Add source → Connect an API source</strong>
            .
          </li>
          <li>Paste the API base URL.</li>
          <li>
            Create a key below and paste its secret. A library connection needs only{' '}
            <strong>Read</strong>.
          </li>
        </ol>
        <p className="text-secondary api-access-tip">
          Create a separate key for each application. You can then revoke one without interrupting
          the others.
        </p>
      </section>

      <section className="section" aria-labelledby="keys-heading">
        <div className="section-heading">
          <h2 id="keys-heading">Personal API keys</h2>
          <Button variant="primary" icon={<Plus />} onClick={() => setCreating(true)}>
            Create key
          </Button>
        </div>
        {keys.isPending ? (
          <LoadingState label="Loading API keys" rows={3} />
        ) : keys.isError ? (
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
          <Table
            caption="Personal API keys"
            columns={columns}
            rows={keys.data.items}
            rowKey={(key) => key.id}
          />
        )}
      </section>

      <CreateApiKeyDialog open={creating} role={member.role} onClose={() => setCreating(false)} />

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
