import { PageTitle } from '../../../app/shell/PageTitle';
import { useEffect, useState } from 'react';
import { Link, useBlocker, useParams } from 'react-router';
import { ArrowLeft, Eye } from 'lucide-react';
import {
  isApiError,
  useAdminDocument,
  useAdminDocumentRevision,
  useDiscardDocumentDraft,
  usePublishDocument,
  useSaveDocumentDraft,
  useUpdateDocumentSettings,
  type AcknowledgmentRestriction,
  type AdminDocument,
} from '../../../api';
import { useDocumentTitle } from '../../../app/useSession';
import {
  Badge,
  Button,
  Checkbox,
  ConfirmDialog,
  Dialog,
  LoadingState,
  Markdown,
  Notice,
  RadioGroup,
  ServiceFailureState,
  TextArea,
  useToast,
} from '../../../components';
import { formatCount, formatDateTime } from '../../../lib/format';
import { characterCount } from '../../../lib/forms';
import { NotFoundPage } from '../../NotFoundPage';
import {
  DOCUMENT_TITLES,
  RESTRICTION_LABELS,
  isDocumentKind,
} from '../../documents/documentLabels';
import './DocumentsAdmin.css';

const MAX_LENGTH = 100_000;

/** Administration → one community document: Markdown editor with preview, draft, publication, and history. */
export function DocumentEditorPage() {
  const { kind } = useParams();
  useDocumentTitle(isDocumentKind(kind) ? DOCUMENT_TITLES[kind] : 'Community document');
  if (!isDocumentKind(kind)) return <NotFoundPage />;
  return <DocumentEditorLoader kind={kind} />;
}

function DocumentEditorLoader({ kind }: { kind: string }) {
  const document = useAdminDocument(kind);
  if (document.isPending) {
    return (
      <div className="page">
        <LoadingState label="Loading the document" rows={6} />
      </div>
    );
  }
  if (document.isError) {
    return (
      <div className="page">
        <ServiceFailureState
          headingLevel={1}
          error={document.error}
          onRetry={() => void document.refetch()}
          retrying={document.isFetching}
        />
      </div>
    );
  }
  // A new key restarts the editor with the loaded text after a reload.
  return (
    <DocumentEditor
      key={`${document.data.kind}-${document.data.draftVersion}`}
      document={document.data}
      onReload={() => void document.refetch()}
    />
  );
}

function initialText(document: AdminDocument): string {
  return document.draft?.body ?? document.published?.body ?? '';
}

function DocumentEditor({ document, onReload }: { document: AdminDocument; onReload: () => void }) {
  const toast = useToast();
  const saveDraft = useSaveDocumentDraft();
  const discard = useDiscardDocumentDraft();
  const [text, setText] = useState(() => initialText(document));
  // The last text the server has: the draft, or the published text when there is no draft.
  const [savedText, setSavedText] = useState(() => initialText(document));
  const [version, setVersion] = useState(document.draftVersion);
  const [hasDraft, setHasDraft] = useState(Boolean(document.draft));
  const [draftSavedAt, setDraftSavedAt] = useState(document.draft?.updatedAt ?? null);
  const [error, setError] = useState<string | null>(null);
  const [conflict, setConflict] = useState(false);
  const [publishing, setPublishing] = useState(false);
  const [confirmDiscard, setConfirmDiscard] = useState(false);
  const [viewing, setViewing] = useState<number | null>(null);
  const [preview, setPreview] = useState(false);

  const dirty = text !== savedText;
  const length = characterCount(text.trim());
  const blocker = useBlocker(
    ({ currentLocation, nextLocation }) =>
      dirty && currentLocation.pathname !== nextLocation.pathname,
  );

  useEffect(() => {
    if (!dirty) return;
    const warn = (event: BeforeUnloadEvent) => event.preventDefault();
    window.addEventListener('beforeunload', warn);
    return () => window.removeEventListener('beforeunload', warn);
  }, [dirty]);

  const textError =
    length > MAX_LENGTH ? `Use at most ${MAX_LENGTH.toLocaleString('en')} characters.` : undefined;

  const handleError = (failure: unknown) => {
    if (isApiError(failure) && failure.code === 'draft_changed') {
      setConflict(true);
      setError(null);
      return;
    }
    if (isApiError(failure)) {
      setError(failure.fields.find((field) => field.field === 'body')?.message ?? failure.message);
      return;
    }
    setError('The change could not be saved. Try again.');
  };

  const save = () => {
    if (!text.trim()) {
      setError('Enter the document text.');
      return;
    }
    if (textError) return;
    setError(null);
    saveDraft.mutate(
      { kind: document.kind, body: text, version },
      {
        onSuccess: (draft) => {
          setVersion(draft.version);
          setSavedText(text);
          setHasDraft(true);
          setDraftSavedAt(draft.updatedAt);
          toast.show({ message: 'Draft saved.' });
        },
        onError: handleError,
      },
    );
  };

  return (
    <div className="page doc-editor-page">
      <Link to="/admin/documents" className="quiet-link doc-back">
        <ArrowLeft aria-hidden="true" /> Community documents
      </Link>
      <div className="page-heading">
        <PageTitle>{document.title}</PageTitle>
        <div className="row">
          {document.published ? (
            <Badge tone="success">Published · revision {document.published.revision}</Badge>
          ) : (
            <Badge>Not published</Badge>
          )}
          {hasDraft && <Badge tone="warning">Unpublished draft</Badge>}
        </div>
      </div>

      {conflict && (
        <Notice
          tone="warning"
          title="Someone else changed this draft"
          actions={
            <Button variant="secondary" size="small" onClick={onReload}>
              Load the latest text
            </Button>
          }
        >
          Loading the latest text replaces what you typed here. Copy your changes first if you need
          them.
        </Notice>
      )}

      <div className="doc-editor">
        <div className={preview ? 'doc-editor-pane doc-editor-hidden-narrow' : 'doc-editor-pane'}>
          <TextArea
            id="document-body"
            label="Text (Markdown)"
            hint={
              <>
                {length.toLocaleString('en')} of {MAX_LENGTH.toLocaleString('en')} characters.
                {draftSavedAt && hasDraft && ` Draft saved ${formatDateTime(draftSavedAt)}.`}
                {dirty && ' Unsaved changes.'}
              </>
            }
            value={text}
            onChange={(event) => {
              setText(event.target.value);
              setError(null);
            }}
            error={textError ?? error ?? undefined}
            rows={22}
            className="doc-editor-text"
            spellCheck
          />
        </div>
        <section
          className={preview ? 'doc-editor-pane' : 'doc-editor-pane doc-editor-hidden-narrow'}
          aria-labelledby="doc-preview-heading"
        >
          <h2 id="doc-preview-heading" className="doc-preview-heading">
            Preview
          </h2>
          <div className="doc-preview">
            {text.trim() ? (
              <Markdown>{text}</Markdown>
            ) : (
              <p className="text-muted">Nothing to preview yet.</p>
            )}
          </div>
        </section>
      </div>

      <div className="doc-actions">
        <Button
          variant="primary"
          onClick={() => setPublishing(true)}
          disabled={!text.trim() || Boolean(textError)}
        >
          Publish…
        </Button>
        <Button onClick={save} loading={saveDraft.isPending} disabled={!dirty}>
          Save draft
        </Button>
        <Button
          variant="quiet"
          className="doc-preview-toggle"
          icon={<Eye />}
          onClick={() => setPreview((value) => !value)}
        >
          {preview ? 'Edit' : 'Preview'}
        </Button>
        {(hasDraft || dirty) && (
          <Button variant="quiet" onClick={() => setConfirmDiscard(true)}>
            Discard draft
          </Button>
        )}
      </div>

      <RegistrationSetting document={document} />

      <section className="section" aria-labelledby="doc-history-heading">
        <h2 id="doc-history-heading">Revision history</h2>
        {document.revisions.length === 0 ? (
          <p className="text-secondary">No revision is published yet.</p>
        ) : (
          <ol className="doc-history">
            {document.revisions.map((revision) => (
              <li key={revision.revision}>
                <div>
                  <strong>Revision {revision.revision}</strong>
                  <span className="text-meta">
                    {' '}
                    · {formatDateTime(revision.publishedAt)} ·{' '}
                    {RESTRICTION_LABELS[revision.acknowledgment]}
                  </span>
                </div>
                <Button variant="quiet" size="small" onClick={() => setViewing(revision.revision)}>
                  View
                </Button>
              </li>
            ))}
          </ol>
        )}
      </section>

      <PublishDialog
        open={publishing}
        document={document}
        text={text}
        onClose={() => setPublishing(false)}
        onPublished={() => {
          setPublishing(false);
          setSavedText(text);
        }}
      />

      <ConfirmDialog
        open={confirmDiscard}
        title="Discard the draft?"
        confirmLabel="Discard draft"
        pending={discard.isPending}
        error={
          discard.isError
            ? isApiError(discard.error)
              ? discard.error.message
              : 'The draft could not be discarded.'
            : null
        }
        onCancel={() => setConfirmDiscard(false)}
        onConfirm={() =>
          discard.mutate(document.kind, {
            onSuccess: () => {
              setConfirmDiscard(false);
              const published = document.published?.body ?? '';
              setText(published);
              setSavedText(published);
              setHasDraft(false);
              toast.show({ message: 'Draft discarded.' });
            },
          })
        }
      >
        <p>
          The unpublished text of the <strong>{document.title}</strong> is deleted.
          {document.published
            ? ` The editor returns to the published revision ${document.published.revision}.`
            : ' The editor becomes empty.'}
        </p>
      </ConfirmDialog>

      <RevisionDialog
        kind={document.kind}
        title={document.title}
        revision={viewing}
        onClose={() => setViewing(null)}
      />

      <ConfirmDialog
        open={blocker.state === 'blocked'}
        title="Leave without saving?"
        confirmLabel="Leave"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        <p>Your changes to the {document.title} are not saved.</p>
      </ConfirmDialog>
    </div>
  );
}

function RegistrationSetting({ document }: { document: AdminDocument }) {
  const update = useUpdateDocumentSettings();
  const toast = useToast();
  const [required, setRequired] = useState(document.requiredForRegistration);
  const changed = required !== document.requiredForRegistration;
  return (
    <section className="section" aria-labelledby="doc-registration-heading">
      <h2 id="doc-registration-heading">Registration</h2>
      <Checkbox
        id="doc-required"
        label="New members must acknowledge this document to join"
        description="Applies to both registration modes. People can read the document before they join."
        checked={required}
        onChange={(event) => setRequired(event.target.checked)}
      />
      {update.isError && (
        <Notice tone="danger">
          {isApiError(update.error) ? update.error.message : 'The setting could not be saved.'}
        </Notice>
      )}
      <div>
        <Button
          disabled={!changed}
          loading={update.isPending}
          onClick={() =>
            update.mutate(
              { kind: document.kind, required },
              { onSuccess: () => toast.show({ message: 'Registration setting saved.' }) },
            )
          }
        >
          Save registration setting
        </Button>
      </div>
    </section>
  );
}

interface PublishDialogProps {
  open: boolean;
  document: AdminDocument;
  text: string;
  onClose: () => void;
  onPublished: () => void;
}

type AskMembers = 'no' | 'yes';

function PublishDialog({ open, document, text, onClose, onPublished }: PublishDialogProps) {
  if (!open) return null;
  return (
    <PublishForm document={document} text={text} onClose={onClose} onPublished={onPublished} />
  );
}

function PublishForm({ document, text, onClose, onPublished }: Omit<PublishDialogProps, 'open'>) {
  const publish = usePublishDocument();
  const settings = useUpdateDocumentSettings();
  const toast = useToast();
  const first = !document.published;
  const [ask, setAsk] = useState<AskMembers>('no');
  const [restriction, setRestriction] =
    useState<Exclude<AcknowledgmentRestriction, 'none'>>('read_only');
  const [required, setRequired] = useState(document.requiredForRegistration);
  const [error, setError] = useState<string | null>(null);
  const pending = publish.isPending || settings.isPending;
  const nextRevision = (document.published?.revision ?? 0) + 1;

  const confirm = async () => {
    setError(null);
    try {
      if (required !== document.requiredForRegistration) {
        await settings.mutateAsync({ kind: document.kind, required });
      }
      const result = await publish.mutateAsync({
        kind: document.kind,
        request: { body: text, acknowledgment: ask === 'yes' ? restriction : 'none' },
      });
      toast.show({
        message:
          result.acknowledgment === 'none'
            ? `Revision ${result.revision} of the ${document.title} is published.`
            : `Revision ${result.revision} of the ${document.title} is published. ${formatCount(result.membersAsked, 'member was', 'members were')} asked to acknowledge it.`,
      });
      onPublished();
    } catch (failure) {
      setError(
        isApiError(failure)
          ? (failure.fields.find((field) => field.field === 'body')?.message ?? failure.message)
          : 'The document could not be published.',
      );
    }
  };

  return (
    <Dialog
      open
      onClose={onClose}
      title={`Publish revision ${nextRevision}`}
      dismissible={!pending}
      footer={
        <>
          <Button variant="secondary" onClick={onClose} disabled={pending} data-autofocus>
            Cancel
          </Button>
          <Button variant="primary" onClick={() => void confirm()} loading={pending}>
            Publish now
          </Button>
        </>
      }
    >
      <div className="doc-publish">
        <p className="dialog-text">
          The text in the editor becomes revision {nextRevision} of the{' '}
          <strong>{document.title}</strong>. Members see it at once.
        </p>
        <Checkbox
          id="publish-required"
          label="New members must acknowledge this document to join"
          checked={required}
          onChange={(event) => setRequired(event.target.checked)}
        />
        {!first && (
          <RadioGroup
            id="publish-ask"
            legend="Existing members"
            name="publish-ask"
            value={ask}
            onChange={setAsk}
            options={[
              {
                value: 'no',
                label: 'No new acknowledgment',
                description: 'For small corrections such as a spelling mistake.',
              },
              {
                value: 'yes',
                label: 'Ask members to acknowledge this revision',
                description: 'An earlier acknowledgment does not count. Members are notified.',
              },
            ]}
          />
        )}
        {first && (
          <RadioGroup
            id="publish-ask"
            legend="Existing members"
            name="publish-ask"
            value={ask}
            onChange={setAsk}
            options={[
              {
                value: 'no',
                label: 'No acknowledgment',
                description: 'Members can read it under Help.',
              },
              {
                value: 'yes',
                label: 'Ask members to acknowledge it',
                description: 'Every member who joined before now is notified.',
              },
            ]}
          />
        )}
        {ask === 'yes' && (
          <RadioGroup
            id="publish-restriction"
            legend="Until they acknowledge"
            name="publish-restriction"
            value={restriction}
            onChange={setRestriction}
            options={[
              {
                value: 'read_only',
                label: 'Read-only access',
                description:
                  'Members can browse and their library connections keep working, but they cannot make changes.',
              },
              {
                value: 'full',
                label: 'Full restriction',
                description:
                  'Members can only sign in, read, and acknowledge. Their API keys stop working until then.',
              },
            ]}
          />
        )}
        {error && <Notice tone="danger">{error}</Notice>}
      </div>
    </Dialog>
  );
}

function RevisionDialog({
  kind,
  title,
  revision,
  onClose,
}: {
  kind: string;
  title: string;
  revision: number | null;
  onClose: () => void;
}) {
  const query = useAdminDocumentRevision(kind, revision);
  return (
    <Dialog
      open={revision !== null}
      onClose={onClose}
      title={`${title}, revision ${revision ?? ''}`}
      size="large"
    >
      {query.isPending ? (
        <LoadingState label="Loading the revision" />
      ) : query.isError ? (
        <ServiceFailureState
          compact
          error={query.error}
          onRetry={() => void query.refetch()}
          retrying={query.isFetching}
        />
      ) : (
        <div className="doc-revision">
          <p className="text-meta">Published {formatDateTime(query.data.publishedAt)}</p>
          <Markdown>{query.data.body}</Markdown>
        </div>
      )}
    </Dialog>
  );
}
