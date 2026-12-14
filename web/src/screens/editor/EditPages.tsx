import { useState } from 'react';
import { Link, useLocation, useNavigate, useParams } from 'react-router';
import { FileQuestion, Lock } from 'lucide-react';
import {
  isApiError,
  useDiscardDraft,
  useDraft,
  useDrafts,
  useRecord,
  type DraftSummary,
  type ProposalItem,
} from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import {
  Button,
  ButtonLink,
  ConfirmDialog,
  EmptyState,
  LoadingState,
  Notice,
  ServiceFailureState,
} from '../../components';
import { formatDateTime } from '../../lib/format';
import { documentTitle, recordPath } from '../../lib/records';
import { draftPath } from '../../lib/records';
import { VideoEditor } from './VideoEditor';

interface FocusState {
  focusField?: string;
}

/** Edit a published video. Opens the member's existing draft for it instead of a second one. */
export function EditVideoPage() {
  const { id = '' } = useParams();
  const record = useRecord(id);
  const drafts = useDrafts();
  const navigate = useNavigate();
  const discard = useDiscardDraft();
  const [confirmDiscard, setConfirmDiscard] = useState<DraftSummary | null>(null);
  const [startOver, setStartOver] = useState(false);
  const title = record.data ? documentTitle(record.data.document) : 'Edit video';
  useDocumentTitle(`Edit ${title}`);

  if (record.isPending || drafts.isPending) return <LoadingState label="Loading the video" />;
  if (record.isError || drafts.isError) {
    const error = record.error ?? drafts.error;
    if (isApiError(error) && error.status === 404) {
      return (
        <EmptyState icon={<FileQuestion />} headingLevel={1} title="This video is not available">
          <p>It may not be published, or the link may be mistyped.</p>
        </EmptyState>
      );
    }
    return (
      <ServiceFailureState
        headingLevel={1}
        error={error}
        onRetry={() => {
          void record.refetch();
          void drafts.refetch();
        }}
      />
    );
  }

  const published = record.data;
  const existing = drafts.data.items.find((draft) =>
    draft.records.some((entry) => entry.ref === published.id),
  );

  const heading = (
    <div className="page-heading">
      <h1>Edit {title}</h1>
      <p>
        Only you can see the draft until you submit it.{' '}
        <Link to={recordPath('video', published.id)}>Back to the video</Link>
      </p>
    </div>
  );

  if (published.lock) {
    return (
      <div className="page page-narrow">
        {heading}
        <Notice tone="info" title="A submission is waiting for review">
          It changes this video, so a new edit can start once a reviewer decides it. You can still
          add file versions on the video page.
        </Notice>
        <div>
          <ButtonLink to={recordPath('video', published.id)} icon={<Lock />}>
            Back to the video
          </ButtonLink>
        </div>
      </div>
    );
  }

  if (existing && !startOver) {
    return (
      <div className="page page-narrow">
        {heading}
        <Notice
          tone="info"
          title="You already have a draft for this video"
          actions={
            <>
              <Button
                variant="primary"
                size="small"
                onClick={() => void navigate(draftPath(existing.id))}
              >
                Resume draft
              </Button>
              <Button
                variant="secondary"
                size="small"
                onClick={() => {
                  discard.reset();
                  setConfirmDiscard(existing);
                }}
              >
                Discard draft and start over
              </Button>
            </>
          }
        >
          Last saved {formatDateTime(existing.updatedAt)}.
        </Notice>
        <ConfirmDialog
          open={confirmDiscard !== null}
          title="Discard this draft?"
          confirmLabel="Discard draft"
          pending={discard.isPending}
          error={discard.isError ? 'The draft could not be discarded. Try again.' : null}
          onCancel={() => setConfirmDiscard(null)}
          onConfirm={() => {
            if (!confirmDiscard) return;
            discard.mutate(confirmDiscard.id, {
              onSuccess: () => {
                setConfirmDiscard(null);
                setStartOver(true);
              },
            });
          }}
        >
          <p>The whole draft is removed, including:</p>
          <ul className="dialog-list">
            {confirmDiscard?.records.map((entry) => (
              <li key={entry.ref}>{entry.title}</li>
            ))}
          </ul>
          <p>The editor then opens the published video.</p>
        </ConfirmDialog>
      </div>
    );
  }

  const item: ProposalItem = {
    ref: published.id,
    type: 'video',
    action: 'edit',
    baseRevision: published.revision,
    document: published.document,
  };
  return (
    <div className="page page-narrow">
      {heading}
      <VideoEditor draft={null} items={[]} item={item} />
    </div>
  );
}

/** A saved draft in the editor. The address stays the same across saves. */
export function DraftEditorPage() {
  const { draftId = '' } = useParams();
  const location = useLocation();
  const draft = useDraft(draftId);
  const focusField = (location.state as FocusState | null)?.focusField ?? null;
  useDocumentTitle('Draft');

  if (draft.isPending) return <LoadingState label="Loading the draft" />;
  if (draft.isError) {
    if (isApiError(draft.error) && draft.error.status === 404) {
      return (
        <EmptyState
          icon={<FileQuestion />}
          headingLevel={1}
          title="This draft is not available"
          actions={
            <ButtonLink to="/contributions" variant="secondary">
              Go to My contributions
            </ButtonLink>
          }
        >
          <p>It may have been submitted, discarded, or removed after 30 days without changes.</p>
        </EmptyState>
      );
    }
    return (
      <ServiceFailureState
        headingLevel={1}
        error={draft.error}
        onRetry={() => void draft.refetch()}
        retrying={draft.isFetching}
      />
    );
  }

  const item =
    draft.data.items.find((entry) => entry.type === 'video') ?? draft.data.items[0] ?? null;
  if (!item || item.type !== 'video') {
    return (
      <EmptyState icon={<FileQuestion />} headingLevel={1} title="This draft cannot be edited here">
        <p>The web editor supports videos so far. Use the application that created the draft.</p>
      </EmptyState>
    );
  }

  const isNew = item.action === 'create';
  return (
    <div className="page page-narrow">
      <div className="page-heading">
        <h1>{isNew ? 'Add a video' : `Edit ${documentTitle(item.document)}`}</h1>
        <p>
          Only you can see this draft until you submit it. It is kept until{' '}
          {formatDateTime(draft.data.expiresAt)} unless you change it.
        </p>
      </div>
      <VideoEditor
        key={draft.data.id}
        draft={{ id: draft.data.id, version: draft.data.version, updatedAt: draft.data.updatedAt }}
        items={draft.data.items}
        item={item}
        focusField={focusField}
      />
    </div>
  );
}
