import { useEffect, useRef, useState, type SubmitEvent } from 'react';
import { Link, useBeforeUnload, useBlocker, useNavigate } from 'react-router';
import { Eye, Save } from 'lucide-react';
import {
  useDraftQuality,
  useRecords,
  type CatalogChange,
  type MergeConflict,
  type MergeResolution,
  type ProposalItem,
} from '../../api';
import { Button, ConfirmDialog, Notice } from '../../components';
import { formatDateTime } from '../../lib/format';
import { itemTitle, stableStringify } from '../../lib/proposal';
import { draftPath, fieldLabel, typeLabel } from '../../lib/records';
import { primaryField } from '../../lib/recordSchema';
import { ConflictResolver, type RecordName } from '../contributions/ConflictResolver';
import { CATALOG_LABELS, TAB_LABELS } from '../contributions/conflicts';
import { LimitNotice } from '../contributions/LimitNotice';
import { describeValue } from '../contributions/values';
import { handOff } from './editorHandoff';
import { ProposalEditor } from './ProposalEditor';
import { HiddenFieldsNotice } from '../reports/Restricted';
import { fieldId } from './fieldIds';
import { useDraftSession, type SavedDraftState } from './useDraftSession';
import { useProposalNames } from './useProposalNames';
import type { SaveStatus } from './useAutosave';
import { GuidelinesLink } from '../documents/GuidelinesLink';
import { EditorQuality } from './EditorQuality';

export interface DraftEditorProps {
  draft: SavedDraftState | null;
  items: ProposalItem[];
  mainRef: string;
  catalogChanges?: CatalogChange[];
  focus?: { ref?: string | null; field?: string | null; message?: string | null } | null;
}

/**
 * A proposal saved as a private draft: autosave five seconds after the last change, Save as Draft
 * and Ctrl+S or Command+S, a save status that reads saved only after the server confirmed the
 * latest content, and a warning before leaving with unsaved changes. Nothing is kept in the
 * browser's storage.
 */
export function DraftEditor({ draft, items, mainRef, catalogChanges, focus }: DraftEditorProps) {
  const navigate = useNavigate();
  const leaving = useRef(false);
  const session = useDraftSession({
    draft,
    items,
    catalogChanges,
    onCreated: (created, current) => {
      // The draft has an address now, so a reload or another tab finds it.
      handOff(created.id, { items: current });
      leaving.current = true;
      void navigate(draftPath(created.id), { replace: true });
    },
  });
  const { nameOf } = useProposalNames(session.items);
  const [previewProblem, setPreviewProblem] = useState<string | null>(null);
  const unsaved = session.dirty || session.saving;
  // Warnings and improvements of the saved version, checked again after every confirmed save.
  const quality = useDraftQuality(
    session.saved?.id ?? null,
    unsaved || session.tabConflict ? null : (session.saved?.version ?? null),
  ).data;

  const blocker = useBlocker(
    ({ currentLocation, nextLocation }) =>
      !leaving.current && unsaved && currentLocation.pathname !== nextLocation.pathname,
  );
  useBeforeUnload((event) => {
    if (unsaved && !leaving.current) event.preventDefault();
  });

  // Ctrl+S or Command+S saves from anywhere in the editor.
  const saveNow = useRef(session.saveNow);
  useEffect(() => {
    saveNow.current = session.saveNow;
  });
  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 's') {
        event.preventDefault();
        void saveNow.current();
      }
    };
    document.addEventListener('keydown', onKeyDown);
    return () => document.removeEventListener('keydown', onKeyDown);
  }, []);

  const main = session.items.find((item) => item.ref === mainRef) ?? session.items[0];
  const recordOf = (ref: string): RecordName | null => {
    const item = session.items.find((entry) => entry.ref === ref);
    return item ? { title: itemTitle(item) || 'Untitled', typeLabel: typeLabel(item.type) } : null;
  };
  // Conflicts about corrections name the published file version by its label.
  const { records: editedVideos } = useRecords(
    session.items
      .filter((item) => item.type === 'video' && item.action === 'edit')
      .map((item) => item.ref),
  );
  const versionName = (id: string): string | null => {
    for (const record of editedVideos.values()) {
      const versions = record.versions ?? [];
      const index = versions.findIndex((version) => version.id === id);
      if (index !== -1) return versions[index]?.label?.trim() || `Version ${index + 1}`;
    }
    return null;
  };
  const lookup = (id: string) => nameOf(id)?.name ?? versionName(id);

  const preview = async (event: SubmitEvent) => {
    event.preventDefault();
    setPreviewProblem(null);
    if (!main) return;
    if (session.tabConflict) {
      setPreviewProblem('Decide the conflicts with the other tab first.');
      return;
    }
    for (const item of session.items) {
      if (!itemTitle(item)) {
        setPreviewProblem(
          `Enter a ${item.type === 'video' ? 'title' : 'name'} for every record first.`,
        );
        document.getElementById(fieldId(item.ref, primaryField(item.type)))?.focus();
        return;
      }
    }
    if (session.dirty || !session.getSaved()) {
      const ok = await session.saveNow();
      if (!ok) return;
    }
    const target = session.getSaved();
    if (!target) return;
    leaving.current = true;
    void navigate(`${draftPath(target.id)}/preview`);
  };

  return (
    <form className="editor" noValidate onSubmit={(event) => void preview(event)}>
      <GuidelinesLink />
      <ProposalEditor
        items={session.items}
        setItems={session.setItems}
        mainRef={mainRef}
        errors={session.errors}
        draftId={session.saved?.id ?? null}
        focus={focus}
        notices={
          <>
            {session.items
              .filter((item) => item.action === 'edit')
              .map((item) => (
                <HiddenFieldsNotice key={item.ref} recordId={item.ref} type={item.type} />
              ))}
            <EditorQuality quality={quality} items={session.items} />
            {session.formError && <Notice tone="danger">{session.formError}</Notice>}
            {session.limitError && <LimitNotice error={session.limitError} />}
            {session.otherDraft && (
              <Notice
                tone="warning"
                title="You already have a draft for one of these records"
                actions={
                  session.otherDraft.draftId ? (
                    <Link
                      to={draftPath(session.otherDraft.draftId)}
                      onClick={() => {
                        leaving.current = true;
                      }}
                    >
                      Open that draft
                    </Link>
                  ) : (
                    <Link to="/contributions">Go to My contributions</Link>
                  )
                }
              >
                Each record can be in only one of your drafts. Continue in that draft, or discard it
                under My contributions.
                {session.otherDraft.records.length > 0 && (
                  <>
                    {' '}
                    It contains{' '}
                    {session.otherDraft.records.map((record) => record.title).join(', ')}.
                  </>
                )}
              </Notice>
            )}
            {session.tabConflict && (
              <section className="stack" aria-labelledby="tab-conflict-heading">
                <Notice
                  tone="warning"
                  title="This draft changed in another tab or on another device"
                >
                  Autosave is paused and your changes here are kept. Independent changes were
                  combined. Decide the{' '}
                  {session.tabConflict.conflicts.length === 1
                    ? 'conflict'
                    : `${session.tabConflict.conflicts.length} conflicts`}{' '}
                  below to continue.
                </Notice>
                <h2 id="tab-conflict-heading" className="visually-hidden">
                  Conflicts with another tab
                </h2>
                <ConflictResolver
                  conflicts={session.tabConflict.conflicts}
                  recordOf={recordOf}
                  nameOf={lookup}
                  labels={TAB_LABELS}
                  idPrefix="tab-conflict"
                  pending={session.merging}
                  onApply={(resolutions) => void session.resolveTabConflict(resolutions)}
                  applyLabel="Combine and save"
                />
              </section>
            )}
            {session.catalogChanges.length > 0 && (
              <CatalogChanges
                changes={session.catalogChanges}
                items={session.items}
                recordOf={recordOf}
                nameOf={lookup}
                pending={session.applyingCatalog}
                error={session.catalogError}
                onApply={(resolutions) => void session.applyCatalogChanges(resolutions)}
              />
            )}
          </>
        }
      />

      <div className="editor-bar">
        <p className="editor-status" role="status">
          <SaveStatusText status={session.status} savedAt={session.saved?.updatedAt ?? null} />
        </p>
        {previewProblem && <p className="field-error">{previewProblem}</p>}
        <div className="editor-bar-actions">
          <Button
            variant="secondary"
            icon={<Save />}
            onClick={() => void session.saveNow()}
            loading={session.status === 'saving'}
            title="Ctrl+S or Command+S"
          >
            Save as Draft
          </Button>
          <Button type="submit" variant="primary" icon={<Eye />} disabled={session.saving}>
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

export function SaveStatusText({
  status,
  savedAt,
}: {
  status: SaveStatus;
  savedAt: string | null;
}) {
  switch (status) {
    case 'saving':
      return <>Saving…</>;
    case 'failed':
      return <span className="editor-status-failed">Not saved. Try again.</span>;
    case 'paused':
      return <span className="editor-status-paused">Autosave paused: newer draft found</span>;
    case 'unsaved':
      return <>Unsaved changes</>;
    case 'saved':
      return <>Draft saved {savedAt ? formatDateTime(savedAt) : ''}</>;
    default:
      return <>Not saved yet</>;
  }
}

interface CatalogChangesProps {
  changes: readonly CatalogChange[];
  items: readonly ProposalItem[];
  recordOf: (ref: string) => RecordName | null;
  nameOf: (id: string) => string | null;
  pending: boolean;
  error: string | null;
  onApply: (resolutions: MergeResolution[]) => void;
}

/** A correction of a file version that was removed meanwhile: only keeping the published state resolves it. */
function removedVersionCorrection(conflict: MergeConflict): boolean {
  return conflict.field === 'versionCorrections' && conflict.kind === 'removed_and_changed';
}

/**
 * What changed in the published catalog since the draft started: values carried over into the
 * draft automatically, and conflicts the author decides.
 */
function CatalogChanges({
  changes,
  items,
  recordOf,
  nameOf,
  pending,
  error,
  onApply,
}: CatalogChangesProps) {
  const conflicts = changes.flatMap((change) => change.conflicts);
  return (
    <section
      className="catalog-changes stack"
      id="catalog-changes"
      tabIndex={-1}
      aria-labelledby="catalog-changes-heading"
    >
      <Notice
        tone={conflicts.length > 0 ? 'warning' : 'info'}
        title="The catalog changed since this draft started"
      >
        <ul className="message-list">
          {changes.map((change) => {
            const item = items.find((entry) => entry.ref === change.ref);
            const record = recordOf(change.ref);
            const conflicted = new Set(change.conflicts.map((conflict) => conflict.field));
            const carried = item
              ? Object.keys({ ...change.merged, ...item.document }).filter(
                  (field) =>
                    !conflicted.has(field) &&
                    stableStringify(change.merged[field] ?? null) !==
                      stableStringify(item.document[field] ?? null),
                )
              : [];
            return (
              <li key={change.ref}>
                <strong>{record?.title ?? change.ref}</strong> was published again (revision{' '}
                {change.baseRevision} → {change.currentRevision}).{' '}
                {carried.length > 0
                  ? `Carried over: ${carried
                      .map(
                        (field) =>
                          `${fieldLabel(field)} (${describeValue(field, change.merged[field], nameOf) || 'removed'})`,
                      )
                      .join(', ')}.`
                  : 'Nothing needed to be carried over.'}
                {change.conflicts.length > 0 &&
                  ` ${change.conflicts.length === 1 ? 'One value needs' : `${change.conflicts.length} values need`} your decision.`}
              </li>
            );
          })}
        </ul>
      </Notice>
      <h2 id="catalog-changes-heading" className="visually-hidden">
        Catalog changes
      </h2>
      {conflicts.length > 0 ? (
        <ConflictResolver
          conflicts={conflicts}
          recordOf={recordOf}
          nameOf={nameOf}
          labels={CATALOG_LABELS}
          idPrefix="catalog-conflict"
          currentOnly={removedVersionCorrection}
          pending={pending}
          error={error}
          onApply={onApply}
          applyLabel="Apply decisions to the draft"
        />
      ) : (
        <div>
          {error && <Notice tone="danger">{error}</Notice>}
          <Button size="small" variant="secondary" loading={pending} onClick={() => onApply([])}>
            Update the draft with these changes
          </Button>
        </div>
      )}
    </section>
  );
}
