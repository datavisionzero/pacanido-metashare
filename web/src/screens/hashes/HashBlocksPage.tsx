import { ScrollFooter, ListCount } from '../../components';
import { PageTitle } from '../../app/shell/PageTitle';
import { useState, type SubmitEvent } from 'react';
import { Ban, Unlock } from 'lucide-react';
import { isApiError, useHashBlocks, useLiftHashBlock, type HashBlock } from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import {
  Badge,
  Button,
  Checkbox,
  CopyValue,
  Dialog,
  EmptyState,
  LoadingState,
  Notice,
  ServiceFailureState,
  Table,
  TextArea,
  useToast,
  type Column,
  MemberName,
} from '../../components';
import { formatDateTime } from '../../lib/format';
import './Hashes.css';

/** Review → Blocked hashes: OSHashes blocked as known collisions, with Lift block. */
export function HashBlocksPage() {
  useDocumentTitle('Blocked hashes');
  const [includeLifted, setIncludeLifted] = useState(false);
  const blocks = useHashBlocks(includeLifted);
  const [lifting, setLifting] = useState<HashBlock | null>(null);
  const items = blocks.data?.items ?? [];

  const columns: Column<HashBlock>[] = [
    {
      key: 'hash',
      header: 'OSHash',
      rowHeader: true,
      render: (block) => <CopyValue value={block.oshash} label="OSHash" />,
    },
    {
      key: 'reason',
      header: 'Reason',
      render: (block) => <span className="cell-reason">{block.reason}</span>,
    },
    {
      key: 'blocked',
      header: 'Blocked',
      hideOnPhone: true,
      render: (block) => (
        <span className="queue-deadline">
          <MemberName member={block.blockedBy} fallback="A former member" />
          <span className="text-meta">{formatDateTime(block.blockedAt)}</span>
        </span>
      ),
    },
    {
      key: 'status',
      header: 'Status',
      render: (block) =>
        block.active ? (
          <Button
            size="small"
            variant="secondary"
            icon={<Unlock />}
            onClick={() => setLifting(block)}
            aria-label={`Lift block of ${block.oshash}`}
          >
            Lift block
          </Button>
        ) : (
          <span className="queue-deadline">
            <Badge>Lifted</Badge>
            <span className="text-meta">
              <MemberName member={block.liftedBy} fallback="A former member" /> ·{' '}
              {formatDateTime(block.liftedAt)}
            </span>
            {block.liftReason && <span className="text-meta">{block.liftReason}</span>}
          </span>
        ),
    },
  ];

  return (
    <div className="page">
      <PageTitle help="A blocked OSHash matches no video, and nobody can assign it while the block is active. Blocks come from decisions on hash reports.">
        Blocked hashes
      </PageTitle>
      <div className="list-toolbar">
        <Checkbox
          label="Show lifted blocks"
          checked={includeLifted}
          onChange={(event) => setIncludeLifted(event.target.checked)}
        />
        <div className="list-actions">
          {blocks.data && <ListCount total={blocks.data.total} singular="block" />}
        </div>
      </div>
      {blocks.isPending ? (
        <LoadingState label="Loading the blocked hashes" rows={3} />
      ) : blocks.isError && !blocks.data ? (
        <ServiceFailureState
          compact
          error={blocks.error}
          onRetry={() => void blocks.refetch()}
          retrying={blocks.isFetching}
        />
      ) : items.length === 0 ? (
        <EmptyState icon={<Ban />} title={includeLifted ? 'No blocks yet' : 'No active blocks'}>
          <p>When a reviewer decides Block hash on a report, the OSHash appears here.</p>
        </EmptyState>
      ) : (
        <div className="list-results">
          <Table
            caption="Blocked hashes"
            columns={columns}
            rows={items}
            rowKey={(block) => String(block.id)}
          />
          <ScrollFooter list={blocks} count={blocks.data.items.length} />
        </div>
      )}
      <LiftDialog block={lifting} onClose={() => setLifting(null)} />
    </div>
  );
}

function LiftDialog({ block, onClose }: { block: HashBlock | null; onClose: () => void }) {
  const lift = useLiftHashBlock();
  const toast = useToast();
  const [reason, setReason] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [problem, setProblem] = useState<string | null>(null);

  const close = () => {
    lift.reset();
    setReason('');
    setError(null);
    setProblem(null);
    onClose();
  };

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    if (!block) return;
    const text = reason.trim();
    if (!text) {
      setError('Explain why the block is lifted.');
      document.getElementById('lift-reason')?.focus();
      return;
    }
    setProblem(null);
    lift.mutate(
      { id: block.id, reason: text },
      {
        onSuccess: () => {
          toast.show({ message: 'The block was lifted. The OSHash can be assigned again.' });
          close();
        },
        onError: (failure) => {
          const field = isApiError(failure)
            ? failure.fields.find((entry) => entry.field === 'reason')
            : undefined;
          if (field) setError(field.message);
          else setProblem(isApiError(failure) ? failure.message : 'The block could not be lifted.');
        },
      },
    );
  };

  return (
    <Dialog
      open={block !== null}
      onClose={close}
      dismissible={!lift.isPending}
      size="small"
      title="Lift this block?"
      description={
        <p>
          The OSHash can be assigned again. Nothing is restored: removed matches stay removed and
          archived videos stay archived.
        </p>
      }
    >
      <form className="stack" noValidate onSubmit={submit}>
        {block && (
          <p className="dialog-text">
            OSHash <code className="hash">{block.oshash}</code>
          </p>
        )}
        <TextArea
          id="lift-reason"
          label="Reason"
          rows={3}
          value={reason}
          onChange={(event) => {
            setReason(event.target.value);
            setError(null);
          }}
          error={error ?? undefined}
          data-autofocus
        />
        {problem && <Notice tone="danger">{problem}</Notice>}
        <div className="dialog-footer">
          <Button variant="secondary" onClick={close} disabled={lift.isPending}>
            Cancel
          </Button>
          <Button type="submit" variant="danger" loading={lift.isPending}>
            Lift block
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
