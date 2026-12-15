import { useEffect, useRef, useState, type SubmitEvent } from 'react';
import { useBeforeUnload, useBlocker, useNavigate } from 'react-router';
import { Eye, Save } from 'lucide-react';
import { api, isApiError, useSaveDraft, type ProposalItem } from '../../api';
import {
  Button,
  ButtonLink,
  ConfirmDialog,
  ErrorSummary,
  Notice,
  TextArea,
  TextField,
} from '../../components';
import { formatDateTime } from '../../lib/format';
import { draftPath } from '../../lib/records';
import { summarize, withoutError, type FieldErrors } from '../../lib/forms';
import {
  FIELD_IDS,
  VIDEO_FIELDS,
  documentFromValues,
  editorField,
  sameValues,
  valuesFromDocument,
  withItem,
  type VideoValues,
} from './videoDocument';
import './VideoEditor.css';
import { GuidelinesLink } from '../documents/GuidelinesLink';

export interface SavedDraft {
  id: string;
  version: number;
  updatedAt: string;
}

interface VideoEditorProps {
  /** The saved draft, or null when nothing is saved yet. */
  draft: SavedDraft | null;
  /** All items of the draft. The editor changes only `item` and keeps the others. */
  items: readonly ProposalItem[];
  /** The video item to edit: a new video or an edit of a published one. */
  item: ProposalItem;
  /** A field to focus on open, for example when the preview links back to an error. */
  focusField?: string | null;
}

type SaveState = 'idle' | 'saving' | 'saved' | 'failed' | 'conflict';

/**
 * The video editor with save status, Save as Draft, and Preview changes. Ctrl+S or Command+S
 * saves. Leaving with unsaved changes asks first. Nothing is kept in the browser's storage.
 */
export function VideoEditor({ draft, items, item, focusField }: VideoEditorProps) {
  const navigate = useNavigate();
  const save = useSaveDraft();
  const [saved, setSaved] = useState<SavedDraft | null>(draft);
  const [savedItems, setSavedItems] = useState<readonly ProposalItem[]>(items);
  const initial = valuesFromDocument(item.document);
  const [values, setValues] = useState<VideoValues>(initial);
  const [savedValues, setSavedValues] = useState<VideoValues>(initial);
  const [saveState, setSaveState] = useState<SaveState>(draft ? 'saved' : 'idle');
  const [errors, setErrors] = useState<FieldErrors>({});
  const [formError, setFormError] = useState<string | null>(null);
  // Set when the member already has another draft for this record: the ID of that draft, or '' when unknown.
  const [otherDraft, setOtherDraft] = useState<string | null>(null);
  const leaving = useRef(false);

  // A new video counts as changed as soon as it has content. An edit counts once it differs from
  // the published values or the last save.
  const hasChanges =
    !sameValues(values, savedValues) ||
    (saved === null &&
      item.action === 'create' &&
      VIDEO_FIELDS.some((field) => values[field].trim() !== ''));
  const needsSave = hasChanges || saved === null;

  // Ask before leaving with unsaved changes, inside the app and when closing the tab.
  const blocker = useBlocker(
    ({ currentLocation, nextLocation }) =>
      !leaving.current && hasChanges && currentLocation.pathname !== nextLocation.pathname,
  );
  useBeforeUnload((event) => {
    if (hasChanges && !leaving.current) event.preventDefault();
  });

  useEffect(() => {
    const field = editorField(focusField);
    if (field) document.getElementById(FIELD_IDS[field])?.focus();
  }, [focusField]);

  const update = (field: keyof VideoValues) => (event: { target: { value: string } }) => {
    setValues((current) => ({ ...current, [field]: event.target.value }));
    setErrors((current) => withoutError(current, field));
    if (saveState === 'saved' || saveState === 'failed') setSaveState('idle');
  };

  /**
   * Saves the draft. Resolves with the saved draft, or null when saving failed. `base` replaces
   * the draft version and the other items, used to keep this editor's changes after a conflict.
   */
  const saveDraft = (base?: {
    version: number;
    items: readonly ProposalItem[];
  }): Promise<SavedDraft | null> => {
    const snapshot = values;
    const nextItem: ProposalItem = {
      ...item,
      document: documentFromValues(item.document, snapshot),
    };
    const nextItems = withItem(base?.items ?? savedItems, nextItem);
    setSaveState('saving');
    setFormError(null);
    setOtherDraft(null);
    return save
      .mutateAsync({
        draftId: saved?.id ?? null,
        version: base?.version ?? saved?.version ?? null,
        items: nextItems,
      })
      .then((result) => {
        const next = { id: result.id, version: result.version, updatedAt: result.updatedAt };
        setSaved(next);
        setSavedItems(result.items);
        setSavedValues(snapshot);
        setSaveState('saved');
        setErrors({});
        if (!saved) {
          // The draft has an address now, so a reload or a shared tab finds it.
          leaving.current = true;
          void navigate(draftPath(result.id), { replace: true });
        }
        return next;
      })
      .catch((error: unknown) => {
        if (isApiError(error) && error.code === 'draft_conflict') {
          setSaveState('conflict');
          return null;
        }
        if (isApiError(error) && error.code === 'draft_exists') {
          setSaveState('failed');
          setOtherDraft(error.detail('draftId') ?? '');
          return null;
        }
        setSaveState('failed');
        const fieldErrors: FieldErrors = {};
        const other: string[] = [];
        if (isApiError(error)) {
          for (const field of error.fields) {
            const key = editorField(field.field);
            if (key) fieldErrors[key] ??= field.message;
            else other.push(field.message);
          }
        }
        setErrors(fieldErrors);
        if (other.length) setFormError(other.join(' '));
        else if (Object.keys(fieldErrors).length === 0) {
          setFormError(isApiError(error) ? error.message : 'The draft could not be saved.');
        }
        return null;
      });
  };

  // Ctrl+S or Command+S saves the draft from anywhere in the editor.
  const saveShortcut = useRef(saveDraft);
  useEffect(() => {
    saveShortcut.current = saveDraft;
  });
  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 's') {
        event.preventDefault();
        void saveShortcut.current();
      }
    };
    document.addEventListener('keydown', onKeyDown);
    return () => document.removeEventListener('keydown', onKeyDown);
  }, []);

  const preview = async (event: SubmitEvent) => {
    event.preventDefault();
    if (!values.title.trim()) {
      setErrors({ title: 'Enter a title.' });
      document.getElementById(FIELD_IDS.title)?.focus();
      return;
    }
    const target = needsSave ? await saveDraft() : saved;
    if (!target) return;
    leaving.current = true;
    void navigate(`${draftPath(target.id)}/preview`);
  };

  const keepMine = async () => {
    // Replace the newer draft's version of this video with the values in this editor. Other
    // records in the draft keep their newer state.
    if (!saved) return;
    try {
      const latest = await api.getDraft(saved.id);
      await saveDraft({ version: latest.version, items: latest.items });
    } catch {
      setSaveState('failed');
      setFormError('The latest draft could not be loaded. Try again.');
    }
  };

  const loadLatest = () => {
    if (!saved) return;
    leaving.current = true;
    window.location.reload();
  };

  return (
    <form className="editor" noValidate onSubmit={(event) => void preview(event)}>
      <GuidelinesLink />
      <ErrorSummary errors={summarize(errors, FIELD_IDS)} />
      {formError && <Notice tone="danger">{formError}</Notice>}
      {otherDraft !== null && (
        <Notice
          tone="warning"
          title="You already have a draft for this video"
          actions={
            <ButtonLink
              size="small"
              variant="secondary"
              to={otherDraft ? draftPath(otherDraft) : '/contributions'}
              onClick={() => {
                leaving.current = true;
              }}
            >
              {otherDraft ? 'Open that draft' : 'Go to My contributions'}
            </ButtonLink>
          }
        >
          Each record can be in only one of your drafts. Continue in that draft, or discard it under
          My contributions before you start again here.
        </Notice>
      )}
      {saveState === 'conflict' && (
        <Notice
          tone="warning"
          title="This draft changed in another tab or on another device"
          actions={
            <>
              <Button size="small" variant="secondary" onClick={() => void keepMine()}>
                Keep my changes
              </Button>
              <Button size="small" variant="quiet" onClick={loadLatest}>
                Load the latest draft
              </Button>
            </>
          }
        >
          Your changes here are not saved yet. Keep them to replace the newer version, or load the
          latest draft and lose the changes made here.
        </Notice>
      )}

      <section className="editor-section" aria-labelledby="editor-basics">
        <h2 id="editor-basics">Video</h2>
        <TextField
          id={FIELD_IDS.title}
          label="Title"
          value={values.title}
          onChange={update('title')}
          error={errors.title}
          maxLength={500}
          autoComplete="off"
          required
        />
        <TextArea
          id={FIELD_IDS.description}
          label="Description"
          optional
          rows={5}
          value={values.description}
          onChange={update('description')}
          error={errors.description}
        />
        <div className="editor-dates">
          <TextField
            id={FIELD_IDS.publishedOn}
            label="Release date"
            optional
            type="date"
            value={values.publishedOn}
            onChange={update('publishedOn')}
            error={errors.publishedOn}
          />
          <TextField
            id={FIELD_IDS.recordedOn}
            label="Recording date"
            optional
            type="date"
            value={values.recordedOn}
            onChange={update('recordedOn')}
            error={errors.recordedOn}
          />
        </div>
        <p className="text-secondary editor-tip">
          A title is enough to start. File versions are added on the published video.
        </p>
      </section>

      <div className="editor-bar">
        <p className="editor-status" role="status">
          <SaveStatus state={saveState} saved={saved} hasChanges={hasChanges} />
        </p>
        <div className="editor-bar-actions">
          <Button
            variant="secondary"
            icon={<Save />}
            onClick={() => void saveDraft()}
            loading={saveState === 'saving'}
            title="Ctrl+S or Command+S"
          >
            Save as Draft
          </Button>
          <Button type="submit" variant="primary" icon={<Eye />} disabled={saveState === 'saving'}>
            Preview changes
          </Button>
        </div>
      </div>

      <ConfirmDialog
        open={blocker.state === 'blocked'}
        title="Leave without saving?"
        confirmLabel="Leave without saving"
        onConfirm={() => blocker.proceed?.()}
        onCancel={() => blocker.reset?.()}
      >
        <p>Your changes since the last save will be lost. Choose Save as Draft to keep them.</p>
      </ConfirmDialog>
    </form>
  );
}

function SaveStatus({
  state,
  saved,
  hasChanges,
}: {
  state: SaveState;
  saved: SavedDraft | null;
  hasChanges: boolean;
}) {
  if (state === 'saving') return <>Saving…</>;
  if (state === 'failed')
    return <span className="editor-status-failed">Not saved. Try again.</span>;
  if (state === 'conflict')
    return <span className="editor-status-failed">Not saved: newer draft found</span>;
  if (hasChanges) return <>Unsaved changes</>;
  if (saved) return <>Draft saved {formatDateTime(saved.updatedAt)}</>;
  return <>Not saved yet</>;
}
