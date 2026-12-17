import { PageTitle } from '../../../app/shell/PageTitle';
import { useEffect, useMemo, useState } from 'react';
import { Download, Eye, Save, Send, Trash2 } from 'lucide-react';
import {
  isApiError,
  profilePaths,
  useActiveProfile,
  useDiscardProfileDraft,
  usePreviewProfileDraft,
  useProfileDraft,
  useProfileSlots,
  usePublishProfileDraft,
  useSaveProfileDraft,
  useStartProfileDraft,
  type ActiveProfile,
  type FieldError,
  type ProfileDraft,
  type ProfileDraftMode,
  type ProfilePreview,
  type ProfileSlot,
} from '../../../api';
import { useDocumentTitle } from '../../../app/useSession';
import {
  Badge,
  Button,
  ConfirmDialog,
  CopyValue,
  LoadingState,
  Notice,
  ServiceFailureState,
  TextArea,
  TextField,
  useToast,
} from '../../../components';
import { formatDateTime } from '../../../lib/format';
import { CatalogNav } from './CatalogNav';
import { DefinitionEditor } from './DefinitionEditor';
import { ProfilePreviewPanel } from './ProfilePreviewPanel';
import {
  definitionFromForm,
  errorsByPath,
  formFromDraft,
  formSignature,
  localCodeErrors,
  shownPaths,
  type ProfileForm,
} from './profileModel';
import './CatalogAdmin.css';

/** Administration → Metadata Profile: the active profile, its download, and the graphical editor. */
export function ProfilePage() {
  useDocumentTitle('Metadata profile');
  const active = useActiveProfile();
  const draft = useProfileDraft();
  const slots = useProfileSlots();

  const failed = active.error ?? draft.error ?? slots.error;
  let body;
  if (failed) {
    body = (
      <ServiceFailureState
        headingLevel={2}
        error={failed}
        onRetry={() => {
          void active.refetch();
          void draft.refetch();
          void slots.refetch();
        }}
        retrying={active.isFetching || draft.isFetching || slots.isFetching}
      />
    );
  } else if (!active.data || draft.data === undefined || !slots.data) {
    body = <LoadingState label="Loading the profile" rows={6} />;
  } else {
    body = (
      <>
        <ActiveProfileCard profile={active.data} />
        {draft.data ? (
          <DraftWorkspace
            // A reload with a newer version starts the editor again from the server's draft.
            key={`${draft.data.profileId}-${draft.data.version}`}
            draft={draft.data}
            slots={slots.data}
            onReload={() => void draft.refetch()}
          />
        ) : (
          <StartDraft profile={active.data} onExisting={() => void draft.refetch()} />
        )}
      </>
    );
  }

  return (
    <div className="page catalog-admin-page">
      <PageTitle>Metadata profile</PageTitle>
      <CatalogNav />
      {body}
    </div>
  );
}

function revisionLabel(profile: Pick<ActiveProfile, 'builtIn' | 'publisherRevision'>): string {
  if (profile.builtIn) return 'Built in';
  return profile.publisherRevision ? `Revision ${profile.publisherRevision}` : 'Not published';
}

function ActiveProfileCard({ profile }: { profile: ActiveProfile }) {
  return (
    <section className="active-profile" aria-labelledby="active-profile-heading">
      <div className="active-profile-main">
        <p className="text-meta">Active profile</p>
        <h2 id="active-profile-heading">{profile.name}</h2>
        {profile.description && <p className="text-secondary">{profile.description}</p>}
        <dl className="active-profile-facts">
          <div>
            <dt>Profile ID</dt>
            <dd>
              <CopyValue value={profile.id} label="profile ID" />
            </dd>
          </div>
          <div>
            <dt>Publisher revision</dt>
            <dd>
              <Badge tone={profile.builtIn ? 'neutral' : 'accent'}>{revisionLabel(profile)}</Badge>
            </dd>
          </div>
          {profile.updatedAt && !profile.builtIn && (
            <div>
              <dt>Last published</dt>
              <dd>{formatDateTime(profile.updatedAt)}</dd>
            </div>
          )}
        </dl>
      </div>
      <div className="active-profile-actions">
        <a
          className="button button-secondary button-medium"
          href={profilePaths.profileExport}
          download
        >
          <Download aria-hidden="true" />
          Download profile
        </a>
        <p className="text-meta">
          {profile.builtIn
            ? 'Libraries on any profile can connect to a share on the Standard profile.'
            : 'Members install this file in pacanido to connect their library. It never contains the share’s requirements.'}
        </p>
      </div>
    </section>
  );
}

function StartDraft({ profile, onExisting }: { profile: ActiveProfile; onExisting: () => void }) {
  const start = useStartProfileDraft();
  const [error, setError] = useState<string | null>(null);
  const begin = (mode: ProfileDraftMode) => {
    setError(null);
    start.mutate(mode, {
      onError: (failure) => {
        if (isApiError(failure) && failure.code === 'profile_draft_exists') {
          onExisting();
          return;
        }
        setError(isApiError(failure) ? failure.message : 'The draft could not be started.');
      },
    });
  };
  const pending = start.isPending ? start.variables : null;
  return (
    <section className="profile-start" aria-labelledby="profile-start-heading">
      <h2 id="profile-start-heading">Change the profile</h2>
      {profile.builtIn ? (
        <p className="text-secondary">
          The built-in Standard profile is read-only. <strong>Customize</strong> starts a private
          working copy with a new profile ID that stays the same for the profile’s lifetime.
          Members, libraries, and the APIs see nothing until you publish it.
        </p>
      ) : (
        <p className="text-secondary">
          Edit the active profile under its ID, start an independent profile with a new ID, or
          return to the built-in Standard profile. Every change starts as a private working copy.
        </p>
      )}
      {error && <Notice tone="danger">{error}</Notice>}
      <div className="row">
        {!profile.builtIn && (
          <Button
            variant="primary"
            onClick={() => begin('edit')}
            loading={pending === 'edit'}
            disabled={start.isPending}
          >
            Edit profile
          </Button>
        )}
        <Button
          variant={profile.builtIn ? 'primary' : 'secondary'}
          onClick={() => begin('customize')}
          loading={pending === 'customize'}
          disabled={start.isPending}
        >
          {profile.builtIn ? 'Customize' : 'Customize as a new profile'}
        </Button>
        {!profile.builtIn && (
          <Button
            variant="secondary"
            onClick={() => begin('standard')}
            loading={pending === 'standard'}
            disabled={start.isPending}
          >
            Switch back to Standard
          </Button>
        )}
      </div>
    </section>
  );
}

const MODE_TEXT: Record<ProfileDraftMode, string> = {
  customize:
    'A new, independent profile. Its ID stays the same for its lifetime; the first publication is revision 1.',
  edit: 'A new revision of the active profile under the same ID. The revision advances only when the definition changes.',
  standard:
    'Publishing switches the share back to the built-in Standard profile. Its definition cannot be edited.',
};

const MODE_TITLE: Record<ProfileDraftMode, string> = {
  customize: 'New custom profile',
  edit: 'Edit of the active profile',
  standard: 'Switch back to Standard',
};

type Problem =
  | { kind: 'conflict'; currentVersion: number | null }
  | { kind: 'missing' }
  | { kind: 'outdated' }
  | { kind: 'error'; message: string };

interface DraftWorkspaceProps {
  draft: ProfileDraft;
  slots: readonly ProfileSlot[];
  onReload: () => void;
}

function DraftWorkspace({ draft, slots, onReload }: DraftWorkspaceProps) {
  const toast = useToast();
  const save = useSaveProfileDraft();
  const previewDraft = usePreviewProfileDraft();
  const publish = usePublishProfileDraft();
  const discard = useDiscardProfileDraft();

  const [form, setForm] = useState<ProfileForm>(() => formFromDraft(draft));
  const [version, setVersion] = useState(draft.version);
  const [savedSignature, setSavedSignature] = useState(() => formSignature(formFromDraft(draft)));
  const [draftErrors, setDraftErrors] = useState<FieldError[]>(draft.errors);
  const [savedAt, setSavedAt] = useState(draft.updatedAt);
  const [preview, setPreview] = useState<ProfilePreview | null>(null);
  const [previewSignature, setPreviewSignature] = useState<string | null>(null);
  const [blocked, setBlocked] = useState<FieldError[] | null>(null);
  const [problem, setProblem] = useState<Problem | null>(null);
  const [confirmPublish, setConfirmPublish] = useState(false);
  const [confirmDiscard, setConfirmDiscard] = useState(false);

  const signature = formSignature(form);
  const dirty = signature !== savedSignature;
  const readOnly = draft.readOnly;
  const local = localCodeErrors(form);
  const errors = errorsByPath(
    Object.entries(local).map(([field, message]) => ({ field, code: 'local', message })),
    draftErrors,
    blocked ?? preview?.errors,
  );
  const shown = useMemo(() => shownPaths(form, slots), [form, slots]);
  const otherErrors = (blocked ?? preview?.errors ?? []).filter((error) => !shown.has(error.field));
  const previewCurrent = preview !== null && previewSignature === signature && !dirty;
  const canPublish = previewCurrent && Boolean(preview.previewToken) && !blocked;
  const busy = save.isPending || previewDraft.isPending || publish.isPending || discard.isPending;

  useEffect(() => {
    if (!dirty) return;
    const warn = (event: BeforeUnloadEvent) => event.preventDefault();
    window.addEventListener('beforeunload', warn);
    return () => window.removeEventListener('beforeunload', warn);
  }, [dirty]);

  const update = (change: (current: ProfileForm) => ProfileForm) => setForm(change);

  /** Common answers of every draft request: a newer draft, a missing draft, or another failure. */
  const handleFailure = (failure: unknown) => {
    if (isApiError(failure) && failure.code === 'profile_draft_conflict') {
      const current = failure.details.currentVersion;
      setProblem({
        kind: 'conflict',
        currentVersion: typeof current === 'number' ? current : null,
      });
      return;
    }
    if (isApiError(failure) && failure.code === 'profile_draft_not_found') {
      setProblem({ kind: 'missing' });
      return;
    }
    if (isApiError(failure) && failure.status === 422 && failure.fields.length > 0) {
      setDraftErrors(failure.fields);
      setProblem({ kind: 'error', message: failure.message });
      return;
    }
    setProblem({
      kind: 'error',
      message: isApiError(failure) ? failure.message : 'The request failed. Try again.',
    });
  };

  /** Saves the working copy based on `baseVersion`. Returns the saved version, or null on failure. */
  const saveNow = async (baseVersion = version): Promise<number | null> => {
    if (Object.keys(local).length > 0) {
      setProblem({ kind: 'error', message: 'Fix the marked codes before saving.' });
      return null;
    }
    setProblem(null);
    try {
      const saved = await save.mutateAsync({
        version: baseVersion,
        name: form.name,
        description: form.description,
        definition: definitionFromForm(form),
      });
      setVersion(saved.version);
      setSavedSignature(signature);
      setDraftErrors(saved.errors);
      setSavedAt(saved.updatedAt);
      return saved.version;
    } catch (failure) {
      handleFailure(failure);
      return null;
    }
  };

  const onSave = async () => {
    if ((await saveNow()) !== null)
      toast.show({ message: 'Draft saved. Only Administrators see it.' });
  };

  const onPreview = async () => {
    let current = version;
    if (dirty && !readOnly) {
      const saved = await saveNow();
      if (saved === null) return;
      current = saved;
    }
    setProblem(null);
    setBlocked(null);
    try {
      const result = await previewDraft.mutateAsync({ version: current });
      setPreview(result);
      setPreviewSignature(signature);
      requestAnimationFrame(() => document.getElementById('profile-preview-heading')?.focus());
    } catch (failure) {
      handleFailure(failure);
    }
  };

  const onPublish = async () => {
    if (!preview?.previewToken) return;
    try {
      const result = await publish.mutateAsync({ version, previewToken: preview.previewToken });
      setConfirmPublish(false);
      toast.show({
        message: result.switchedProfile
          ? `Published. The share now uses ${result.id}${result.publisherRevision ? `, revision ${result.publisherRevision}` : ''}.`
          : result.definitionChanged
            ? `Published revision ${result.publisherRevision ?? ''}.`
            : 'Published. The definition is unchanged, so the revision stays the same.',
      });
    } catch (failure) {
      setConfirmPublish(false);
      if (isApiError(failure) && failure.code === 'profile_change_blocked') {
        setBlocked(failure.fields);
        return;
      }
      if (isApiError(failure) && failure.code === 'preview_outdated') {
        setPreview(null);
        setProblem({ kind: 'outdated' });
        return;
      }
      handleFailure(failure);
    }
  };

  const onDiscard = () => {
    discard.mutate(version, {
      onSuccess: () => {
        setConfirmDiscard(false);
        toast.show({ message: 'Draft discarded. The active profile is unchanged.' });
      },
      onError: (failure) => {
        setConfirmDiscard(false);
        handleFailure(failure);
      },
    });
  };

  return (
    <section className="profile-draft" aria-labelledby="profile-draft-heading">
      <div className="profile-draft-heading">
        <div>
          <p className="text-meta">Private working copy</p>
          <h2 id="profile-draft-heading">{MODE_TITLE[draft.mode]}</h2>
          <p className="text-secondary">{MODE_TEXT[draft.mode]}</p>
        </div>
        <dl className="active-profile-facts">
          <div>
            <dt>Profile ID</dt>
            <dd>
              <code className="profile-id">{draft.profileId}</code>
            </dd>
          </div>
          <div>
            <dt>Saved</dt>
            <dd>
              {formatDateTime(savedAt)}
              {dirty && <Badge tone="warning">Unsaved changes</Badge>}
            </dd>
          </div>
        </dl>
      </div>

      <ProblemNotice
        problem={problem}
        onOverwrite={(currentVersion) => void saveNow(currentVersion)}
        onReload={onReload}
        onPreview={() => void onPreview()}
        onDismiss={() => setProblem(null)}
      />

      {readOnly ? (
        <Notice tone="info" title="Standard cannot be edited">
          Preview the switch to see what depends on the current profile, then publish it or discard
          the draft.
        </Notice>
      ) : (
        <>
          <div className="profile-draft-fields">
            <TextField
              id="profile-name"
              label="Profile name"
              value={form.name}
              onChange={(event) => update((current) => ({ ...current, name: event.target.value }))}
              error={errors.name}
              autoComplete="off"
            />
            <TextArea
              id="profile-description"
              label="Description"
              optional
              rows={2}
              value={form.description}
              onChange={(event) =>
                update((current) => ({ ...current, description: event.target.value }))
              }
              error={errors.description}
            />
          </div>
          <DefinitionEditor
            form={form}
            slots={slots}
            onChange={update}
            errors={errors}
            readOnly={readOnly}
          />
        </>
      )}

      <div className="profile-actions" role="group" aria-label="Draft actions">
        {!readOnly && (
          <Button
            variant="secondary"
            icon={<Save />}
            onClick={() => void onSave()}
            loading={save.isPending}
            disabled={busy || !dirty}
          >
            Save draft
          </Button>
        )}
        <Button
          variant={canPublish ? 'secondary' : 'primary'}
          icon={<Eye />}
          onClick={() => void onPreview()}
          loading={previewDraft.isPending}
          disabled={busy}
        >
          Preview changes
        </Button>
        <Button
          variant="primary"
          icon={<Send />}
          onClick={() => setConfirmPublish(true)}
          disabled={busy || !canPublish}
        >
          Publish
        </Button>
        <Button
          variant="quiet"
          icon={<Trash2 />}
          onClick={() => setConfirmDiscard(true)}
          disabled={busy}
        >
          Discard draft
        </Button>
        <span className="text-meta profile-actions-status" aria-live="polite">
          {!preview
            ? 'Preview the change before publishing.'
            : !previewCurrent
              ? 'The draft changed after the preview. Preview again before publishing.'
              : canPublish
                ? 'Ready to publish.'
                : 'Resolve the problems in the preview first.'}
        </span>
      </div>

      {preview && (
        <ProfilePreviewPanel preview={preview} blocked={blocked} otherErrors={otherErrors} />
      )}

      <ConfirmDialog
        open={confirmPublish}
        title="Publish this profile?"
        confirmLabel="Publish"
        tone="primary"
        pending={publish.isPending}
        onConfirm={() => void onPublish()}
        onCancel={() => setConfirmPublish(false)}
      >
        {preview && (
          <p>
            The share will use <code>{preview.next.id}</code>
            {preview.next.builtIn
              ? ' (built in)'
              : preview.next.publisherRevision
                ? `, revision ${preview.next.publisherRevision}`
                : ''}
            . Forms, validation, review, downloads, and both APIs follow it at once.
            {preview.definitionChanged &&
              ' Connected libraries need the new profile file to keep matching.'}
          </p>
        )}
      </ConfirmDialog>
      <ConfirmDialog
        open={confirmDiscard}
        title="Discard the draft?"
        confirmLabel="Discard"
        pending={discard.isPending}
        onConfirm={onDiscard}
        onCancel={() => setConfirmDiscard(false)}
      >
        <p>
          The working copy and its unsaved changes are removed. The active profile stays as it is.
        </p>
      </ConfirmDialog>
    </section>
  );
}

function ProblemNotice({
  problem,
  onOverwrite,
  onReload,
  onPreview,
  onDismiss,
}: {
  problem: Problem | null;
  onOverwrite: (currentVersion: number) => void;
  onReload: () => void;
  onPreview: () => void;
  onDismiss: () => void;
}) {
  if (!problem) return null;
  switch (problem.kind) {
    case 'conflict':
      return (
        <Notice
          tone="warning"
          title="Another Administrator changed this draft"
          actions={
            <>
              {problem.currentVersion !== null && (
                <Button
                  size="small"
                  variant="secondary"
                  onClick={() => onOverwrite(problem.currentVersion ?? 0)}
                >
                  Save my version instead
                </Button>
              )}
              <Button size="small" variant="quiet" onClick={onReload}>
                Load their version
              </Button>
            </>
          }
        >
          Nothing was saved. Your changes are still here. Save your version over theirs, or load
          their version, which replaces what you typed.
        </Notice>
      );
    case 'missing':
      return (
        <Notice
          tone="warning"
          title="This draft no longer exists"
          actions={
            <Button size="small" variant="secondary" onClick={onReload}>
              Show the current profile
            </Button>
          }
        >
          Another Administrator published or discarded it. Your changes are still shown here; copy
          what you need before you continue.
        </Notice>
      );
    case 'outdated':
      return (
        <Notice
          tone="warning"
          title="The preview is out of date"
          actions={
            <Button size="small" variant="secondary" onClick={onPreview}>
              Preview again
            </Button>
          }
        >
          The draft, the active profile, or the affected catalog changed since the preview. Nothing
          was published.
        </Notice>
      );
    default:
      return (
        <Notice tone="danger" onDismiss={onDismiss}>
          {problem.message}
        </Notice>
      );
  }
}
