import { PageTitle } from '../../app/shell/PageTitle';
import { useEffect, useState } from 'react';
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
  Badge,
  Button,
  ButtonLink,
  ConfirmDialog,
  EmptyState,
  LoadingState,
  Notice,
  ServiceFailureState,
} from '../../components';
import { formatDateTime } from '../../lib/format';
import { itemTitle } from '../../lib/proposal';
import { documentTitle, draftPath, recordPath, revisePath, typeLabel } from '../../lib/records';
import { DraftEditor } from './DraftEditor';
import { clearHandoff, peekHandoff } from './editorHandoff';
import { actionLabel, actionTone } from '../../lib/actions';

interface FocusState {
  focusRef?: string;
  focusField?: string;
  /** The preview's message about the focused field. */
  focusMessage?: string;
  /** The element id of a conflict to show, when the preview links to it. */
  focusConflict?: string;
}

/**
 * Edit a published record of any type. When the member already has a draft that edits this
 * record, alone or together with other records, the page offers to resume it or to discard the
 * whole draft and start over before anything is saved.
 */
export function EditRecordPage() {
  const { id = '' } = useParams();
  const record = useRecord(id);
  const drafts = useDrafts(id);
  const navigate = useNavigate();
  const discard = useDiscardDraft();
  const [confirmDiscard, setConfirmDiscard] = useState<DraftSummary | null>(null);
  const [startOver, setStartOver] = useState(false);
  const title = record.data ? documentTitle(record.data.document) : 'Edit';
  useDocumentTitle(`Edit ${title}`);

  if (record.isPending || drafts.isPending) return <LoadingState label="Loading the record" />;
  if (record.isError || drafts.isError) {
    const error = record.error ?? drafts.error;
    if (isApiError(error) && error.status === 404) {
      return (
        <EmptyState icon={<FileQuestion />} headingLevel={1} title="This record is not available">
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
  const singular = typeLabel(published.type).toLowerCase();
  const existing = drafts.data.items.find((draft) =>
    draft.records.some((entry) => entry.ref === published.id),
  );

  const heading = (
    <div className="page-heading">
      <PageTitle help="Only you can see your draft until you submit it.">{`Edit ${title}`}</PageTitle>
      <p>
        <Link to={recordPath(published.type, published.id)}>Back to the {singular}</Link>
      </p>
    </div>
  );

  if (published.lock) {
    return (
      <div className="page page-narrow">
        {heading}
        {published.lock.yours && published.lock.submissionId ? (
          <Notice tone="info" title="Your submission is waiting for review">
            It already changes this {singular}. Revise that submission to change more; a new edit
            cannot start while it is open. You can still link to it from other records
            {published.type === 'video' ? ' and add file versions on the video page' : ''}.
          </Notice>
        ) : (
          <Notice tone="info" title="A submission is waiting for review">
            It changes this {singular}, so a new edit can start once a reviewer decides it. You can
            still link to it from other records
            {published.type === 'video' ? ' and add file versions on the video page' : ''}.
          </Notice>
        )}
        <div className="row">
          {published.lock.yours && published.lock.submissionId && (
            <ButtonLink to={revisePath(published.lock.submissionId)} variant="primary">
              Revise your submission
            </ButtonLink>
          )}
          <ButtonLink to={recordPath(published.type, published.id)} icon={<Lock />}>
            Back to the {singular}
          </ButtonLink>
        </div>
      </div>
    );
  }

  if (existing && !startOver) {
    const others = existing.records.filter((entry) => entry.ref !== published.id);
    return (
      <div className="page page-narrow">
        {heading}
        <Notice
          tone="info"
          title={`You already have a draft for this ${singular}`}
          actions={
            <>
              <Button
                variant="primary"
                size="small"
                onClick={() =>
                  void navigate(draftPath(existing.id), { state: { focusRef: published.id } })
                }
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
          {others.length > 0 &&
            ` The draft also changes ${others.map((entry) => entry.title || 'an untitled record').join(', ')}.`}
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
          <p>The whole draft is removed, with every record in it:</p>
          <ul className="dialog-list">
            {confirmDiscard?.records.map((entry) => (
              <li key={entry.ref}>
                <Badge tone={actionTone(entry.action)}>{actionLabel(entry.action)}</Badge>{' '}
                {entry.title || 'Untitled'} ({typeLabel(entry.type)})
              </li>
            ))}
          </ul>
          <p>The editor then opens the published {singular}.</p>
        </ConfirmDialog>
      </div>
    );
  }

  const item: ProposalItem = {
    ref: published.id,
    type: published.type,
    action: 'edit',
    baseRevision: published.revision,
    document: published.document,
  };
  return (
    <div className="page">
      {heading}
      <DraftEditor draft={null} items={[item]} mainRef={published.id} />
    </div>
  );
}

/** A saved draft in the editor. The address stays the same across saves. */
export function DraftEditorPage() {
  const { draftId = '' } = useParams();
  const location = useLocation();
  const draft = useDraft(draftId);
  const [handoff] = useState(() => peekHandoff(draftId));
  useEffect(() => {
    clearHandoff(draftId);
  }, [draftId]);
  const state = location.state as FocusState | null;
  useDocumentTitle('Draft');
  const ready = draft.isSuccess;
  const focusConflict = state?.focusConflict;
  useEffect(() => {
    if (!ready || !focusConflict) return;
    const target =
      document.getElementById(focusConflict) ?? document.getElementById('catalog-changes');
    target?.focus();
    if (typeof target?.scrollIntoView === 'function') target.scrollIntoView({ block: 'center' });
  }, [ready, focusConflict]);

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

  const data = draft.data;
  const items = handoff?.items ?? data.items;
  const main = items[0];
  if (!main) {
    return (
      <EmptyState icon={<FileQuestion />} headingLevel={1} title="This draft is empty">
        <p>Discard it under My contributions.</p>
      </EmptyState>
    );
  }
  const singular = typeLabel(main.type).toLowerCase();
  const isNew = main.action === 'create';
  return (
    <div className="page">
      <div className="page-heading">
        <PageTitle>{isNew ? `Add a ${singular}` : `Edit ${itemTitle(main) || singular}`}</PageTitle>
        <p>
          This private draft is kept until {formatDateTime(data.expiresAt)} unless you change it.
        </p>
      </div>
      <DraftEditor
        key={data.id}
        draft={{
          id: data.id,
          version: data.version,
          updatedAt: data.updatedAt,
          expiresAt: data.expiresAt,
          items: data.items,
        }}
        items={items}
        mainRef={main.ref}
        catalogChanges={handoff ? [] : (data.catalogChanges ?? [])}
        focus={
          state
            ? {
                ref: state.focusRef ?? null,
                field: state.focusField ?? null,
                message: state.focusMessage ?? null,
              }
            : null
        }
      />
    </div>
  );
}
