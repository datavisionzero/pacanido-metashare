import { useEffect, useState, type ReactNode } from 'react';
import { Link } from 'react-router';
import { PenLine, Trash2 } from 'lucide-react';
import {
  api,
  isApiError,
  useActiveProfile,
  useDocuments,
  useDrafts,
  type ProposalItem,
  type RecordType,
} from '../../api';
import { Badge, Button, ConfirmDialog, Dialog, Notice } from '../../components';
import { itemTitle, nextRef, removeItem, replaceItem } from '../../lib/proposal';
import { documentTitle, draftPath, recordPath, typeLabel } from '../../lib/records';
import { editorGroups, formFor, profileFieldsOf } from '../../lib/profileForms';
import { groupLabel, primaryField } from '../../lib/recordSchema';
import { fieldId, sectionId } from './fieldIds';
import { ARTWORK_SECTION } from './ArtworkSection';
import { hasArtwork } from '../../lib/artwork';
import { useShare } from '../../app/useSession';
import { documentPath } from '../documents/documentLabels';
import { CORRECTION_GUIDE_PATH } from '../help/taskGuides';
import { RecordForm } from './RecordForm';
import { RestrictedFieldsNotice } from './RestrictedFieldsNotice';
import { SharedRecordUsage } from '../record/SharedRecordUsage';
import { ReactivateByIdForm } from '../contributions/Reactivation';
import { includeForReactivation } from '../../lib/reactivation';
import { useProposalNames } from './useProposalNames';
import type { ItemFieldError } from './useDraftSession';
import './ProposalEditor.css';
import { actionLabel, actionTone } from '../../lib/actions';

export interface ProposalEditorProps {
  items: readonly ProposalItem[];
  setItems: (update: (items: ProposalItem[]) => ProposalItem[]) => void;
  /** The record the editor was opened for. Linked records open in a short form. */
  mainRef: string;
  errors?: readonly ItemFieldError[];
  /** The saved draft, so linked edits that belong to another draft can be explained. */
  draftId?: string | null;
  /** A record and field to focus on open, for example from a preview error with its message. */
  focus?: { ref?: string | null; field?: string | null; message?: string | null } | null;
  /** Shown above the main form, for example save problems or conflicts. */
  notices?: ReactNode;
}

interface OpenRecord {
  /** The record being edited in the short form. */
  item: ProposalItem;
  /** Whether the record is already part of the proposal. */
  added: boolean;
  /** Links a newly proposed record where the member asked for it. */
  attach?: (ref: string) => void;
}

/** The document field of an error path such as `alternativeNames[3]`. */
function baseField(path: string | null | undefined): string | null {
  return path ? (/^[A-Za-z][A-Za-z0-9]*/.exec(path)?.[0] ?? null) : null;
}

function errorsFor(errors: readonly ItemFieldError[], ref: string): Record<string, string> {
  const result: Record<string, string> = {};
  for (const error of errors) {
    if (error.ref === ref && error.field) result[error.field] ??= error.message;
  }
  return result;
}

/**
 * The editor of a proposal: the main record in sections with jump links, and every linked record
 * that is new or edited in the same proposal. Missing records are proposed in a short form without
 * leaving the editor. Everything in the proposal is submitted and decided together.
 */
export function ProposalEditor({
  items,
  setItems,
  mainRef,
  errors = [],
  draftId = null,
  focus,
  notices,
}: ProposalEditorProps) {
  const { nameOf, remember } = useProposalNames(items);
  const drafts = useDrafts();
  const profile = useActiveProfile().data;
  const share = useShare();
  const main = items.find((item) => item.ref === mainRef) ?? items[0];
  // The preview's message for the focused field stays beside it until the member changes that field.
  const [focusError] = useState(() => {
    const field = baseField(focus?.field);
    if (!focus?.message || !field) return null;
    const target = items.find((item) => item.ref === focus.ref) ?? main;
    if (!target) return null;
    return {
      ref: target.ref,
      field,
      message: focus.message,
      value: JSON.stringify(target.document[field] ?? null),
    };
  });
  const shownErrors: readonly ItemFieldError[] = (() => {
    if (!focusError) return errors;
    const target = items.find((item) => item.ref === focusError.ref);
    const unchanged =
      target && JSON.stringify(target.document[focusError.field] ?? null) === focusError.value;
    const covered = errors.some(
      (error) => error.ref === focusError.ref && error.field === focusError.field,
    );
    return unchanged && !covered ? [...errors, focusError] : errors;
  })();
  // A focus target in a linked record opens that record's dialog right away.
  const [open, setOpen] = useState<OpenRecord | null>(() => {
    const target = focus?.ref ? items.find((item) => item.ref === focus.ref) : undefined;
    return target && target.ref !== main?.ref ? { item: target, added: true } : null;
  });
  const [removing, setRemoving] = useState<ProposalItem | null>(null);
  const [linkProblem, setLinkProblem] = useState<ReactNode>(null);

  useEffect(() => {
    if (!focus?.ref && !focus?.field) return;
    const target = items.find((item) => item.ref === focus.ref) ?? main;
    if (!target || target.ref !== main?.ref) return;
    const field = baseField(focus.field) ?? primaryField(target.type);
    const element = document.getElementById(fieldId(target.ref, field));
    element?.focus();
    if (typeof element?.scrollIntoView === 'function') element.scrollIntoView({ block: 'center' });
    // Only on open.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  if (!main) return null;

  const update = (item: ProposalItem) => setItems((current) => replaceItem(current, item));

  const propose = (type: RecordType, text: string, attach: (ref: string) => void) => {
    const item: ProposalItem = {
      ref: nextRef(items),
      type,
      action: 'create',
      document: { [primaryField(type)]: text },
    };
    setOpen({ item, added: false, attach });
  };

  /** A quick proposal from inside the short form: the record is added with its name only. */
  const proposeQuick = (type: RecordType, text: string, attach: (ref: string) => void) => {
    const ref = nextRef(items);
    setItems((current) => [
      ...current,
      { ref, type, action: 'create', document: { [primaryField(type)]: text } },
    ]);
    attach(ref);
  };

  const editLinked = async (id: string, type: RecordType) => {
    setLinkProblem(null);
    const existing = items.find((item) => item.ref === id);
    if (existing) {
      setOpen({ item: existing, added: true });
      return;
    }
    const other = drafts.data?.items.find(
      (draft) => draft.id !== draftId && draft.records.some((record) => record.ref === id),
    );
    if (other) {
      setLinkProblem(
        <>
          Another of your drafts already edits this {typeLabel(type).toLowerCase()}.{' '}
          <Link to={draftPath(other.id)}>Open that draft</Link> to change it there. Linking it here
          stays possible.
        </>,
      );
      return;
    }
    try {
      const record = await api.getRecord(id);
      if (record.lock) {
        setLinkProblem(
          <>
            {documentTitle(record.document)} is locked by a submission waiting for review. You can
            still link it. <Link to={recordPath(record.type, record.id)}>Open it</Link>
          </>,
        );
        return;
      }
      setOpen({
        item: {
          ref: record.id,
          type: record.type,
          action: 'edit',
          baseRevision: record.revision,
          document: record.document,
        },
        added: false,
      });
    } catch (error) {
      setLinkProblem(
        isApiError(error) ? error.message : 'The record could not be loaded. Try again.',
      );
    }
  };

  const others = items.filter((item) => item.ref !== main.ref);
  const jump = (group: string) => {
    const section = document.getElementById(sectionId(main.ref, group));
    section?.focus();
    if (typeof section?.scrollIntoView === 'function') section.scrollIntoView({ block: 'start' });
  };
  const groups = [
    ...editorGroups(main.type, profileFieldsOf(formFor(profile, main.type)).length > 0),
    ...(main.type === 'video' ? ['versions' as const] : []),
  ];
  const showArtwork = hasArtwork(main.type) && share.artworkEnabled;

  return (
    <div className="proposal-layout">
      <div className="proposal-main">
        <nav className="jump-links" aria-label="Sections">
          {groups.map((group) => (
            <button key={group} type="button" className="jump-link" onClick={() => jump(group)}>
              {group === 'versions' ? 'File versions' : groupLabel(main.type, group)}
            </button>
          ))}
          {showArtwork && (
            <button type="button" className="jump-link" onClick={() => jump(ARTWORK_SECTION)}>
              Artwork
            </button>
          )}
        </nav>
        {notices}
        <RestrictedFieldsNotice item={main} />
        {main.action === 'edit' && main.type !== 'video' && (
          <SharedRecordUsage
            type={main.type}
            id={main.ref}
            consequence="Your change applies to all of them once it is published."
          />
        )}
        {linkProblem && (
          <Notice tone="info" onDismiss={() => setLinkProblem(null)}>
            {linkProblem}
          </Notice>
        )}
        <RecordForm
          item={main}
          items={items}
          onChange={update}
          errors={errorsFor(shownErrors, main.ref)}
          nameOf={nameOf}
          onRemember={remember}
          onPropose={propose}
          onEditLinked={(id, type) => void editLinked(id, type)}
          sections
        />
      </div>

      <aside className="proposal-records" aria-labelledby="proposal-records-heading">
        <h2 id="proposal-records-heading">In this proposal</h2>
        <p className="text-meta">
          Everything listed here is submitted and decided together. Linking a published record does
          not change it.
        </p>
        <ul className="proposal-record-list">
          <li className="proposal-record">
            <span className="proposal-record-title">
              <Badge tone={actionTone(main.action)}>{actionLabel(main.action)}</Badge>
              <span className="text-meta">{typeLabel(main.type)}</span>
            </span>
            <strong>{itemTitle(main) || 'Untitled'}</strong>
          </li>
          {others.map((item) => {
            const title = itemTitle(item) || 'Untitled';
            const itemErrors = errors.filter((error) => error.ref === item.ref);
            return (
              <li key={item.ref} className="proposal-record">
                <span className="proposal-record-title">
                  <Badge tone={item.action === 'edit' ? 'warning' : actionTone(item.action)}>
                    {item.action === 'edit' ? 'Edited' : actionLabel(item.action)}
                  </Badge>
                  <span className="text-meta">{typeLabel(item.type)}</span>
                </span>
                <strong>{title}</strong>
                {itemErrors.length > 0 && (
                  <span className="field-error">{itemErrors[0]?.message}</span>
                )}
                <span className="proposal-record-actions">
                  <Button
                    size="small"
                    variant="quiet"
                    icon={<PenLine />}
                    onClick={() => setOpen({ item, added: true })}
                    aria-label={`Edit details of ${title}`}
                  >
                    Edit details
                  </Button>
                  <Button
                    size="small"
                    variant="quiet"
                    icon={<Trash2 />}
                    onClick={() => setRemoving(item)}
                    aria-label={`Remove ${title} from the proposal`}
                  >
                    Remove
                  </Button>
                </span>
              </li>
            );
          })}
        </ul>
        <ReactivateByIdForm
          onInclude={(view) => setItems((current) => includeForReactivation(current, view))}
        />
        <EditorHelp />
      </aside>

      {open && (
        <LinkedRecordDialog
          key={open.item.ref}
          open={open}
          items={items}
          errors={errorsFor(shownErrors, open.item.ref)}
          nameOf={nameOf}
          onRemember={remember}
          onPropose={proposeQuick}
          onChangeAdded={update}
          onAdd={(item) => {
            setItems((current) => [...current, item]);
            open.attach?.(item.ref);
            setOpen(null);
          }}
          onClose={() => setOpen(null)}
        />
      )}

      <ConfirmDialog
        open={removing !== null}
        title="Remove from this proposal?"
        confirmLabel="Remove"
        onCancel={() => setRemoving(null)}
        onConfirm={() => {
          if (removing) setItems((current) => removeItem(current, removing.ref));
          setRemoving(null);
        }}
      >
        <p>
          {removing && itemTitle(removing)}{' '}
          {removing?.action === 'create'
            ? 'is no longer proposed, and links to it are removed.'
            : 'keeps its published values. Links to it stay in place.'}
        </p>
      </ConfirmDialog>
    </div>
  );
}

interface LinkedRecordDialogProps {
  open: OpenRecord;
  items: readonly ProposalItem[];
  errors: Record<string, string>;
  nameOf: ReturnType<typeof useProposalNames>['nameOf'];
  onRemember: ReturnType<typeof useProposalNames>['remember'];
  onPropose: (type: RecordType, text: string, attach: (ref: string) => void) => void;
  onChangeAdded: (item: ProposalItem) => void;
  onAdd: (item: ProposalItem) => void;
  onClose: () => void;
}

/** The short form of a linked record. A new record joins the proposal only when the member adds it. */
function LinkedRecordDialog({
  open,
  items,
  errors,
  nameOf,
  onRemember,
  onPropose,
  onChangeAdded,
  onAdd,
  onClose,
}: LinkedRecordDialogProps) {
  const [pending, setPending] = useState(open.item);
  const [nameError, setNameError] = useState<string | null>(null);
  const current = open.added
    ? (items.find((item) => item.ref === open.item.ref) ?? pending)
    : pending;
  const singular = typeLabel(current.type).toLowerCase();
  const isNew = current.action === 'create';
  const title = open.added
    ? `${isNew ? 'New' : 'Edit'} ${singular}: ${itemTitle(current) || 'Untitled'}`
    : isNew
      ? `Propose a new ${singular}`
      : `Edit ${itemTitle(current) || singular} in this proposal`;

  const confirm = () => {
    if (!itemTitle(current)) {
      setNameError('Enter a name.');
      document.getElementById(fieldId(current.ref, primaryField(current.type)))?.focus();
      return;
    }
    if (open.added) onClose();
    else onAdd(current);
  };

  return (
    <Dialog
      open
      onClose={onClose}
      title={title}
      size="medium"
      description={
        isNew ? (
          <p>
            The {singular} is published only together with this proposal. You stay at the same place
            in the editor.
          </p>
        ) : (
          <>
            <p>
              The change applies everywhere this {singular} is used, once the whole proposal is
              published.
            </p>
            {current.type !== 'video' && (
              <SharedRecordUsage
                type={current.type}
                id={current.ref}
                consequence="Change only this video’s link instead if the others should stay as they are."
              />
            )}
          </>
        )
      }
      footer={
        <>
          {!open.added && (
            <Button variant="secondary" onClick={onClose}>
              Cancel
            </Button>
          )}
          <Button variant="primary" onClick={confirm}>
            {open.added ? 'Done' : isNew ? 'Add to proposal' : 'Add edit to proposal'}
          </Button>
        </>
      }
    >
      <div className="dialog-form">
        <RecordForm
          item={current}
          items={items}
          onChange={(item) => {
            setNameError(null);
            if (open.added) onChangeAdded(item);
            else setPending(item);
          }}
          errors={nameError ? { ...errors, [primaryField(current.type)]: nameError } : errors}
          nameOf={nameOf}
          onRemember={onRemember}
          // A record that is not part of the proposal yet links only existing records, so
          // canceling it never leaves other new records behind.
          onPropose={open.added ? onPropose : undefined}
          headingLevel={3}
        />
      </div>
    </Dialog>
  );
}

/**
 * Guides and the share's rules while editing (Vision: help where it is needed). They open in a new tab, so the form
 * stays exactly as the member left it.
 */
function EditorHelp() {
  const documents = useDocuments();
  const published = (documents.data?.items ?? []).filter(
    (document) =>
      document.kind === 'community_rules' || document.kind === 'contribution_guidelines',
  );
  return (
    <section className="editor-help" aria-labelledby="editor-help-heading">
      <h3 id="editor-help-heading">Help while you edit</h3>
      <ul>
        <li>
          <a href={CORRECTION_GUIDE_PATH} target="_blank" rel="noreferrer">
            Contribute a correction
          </a>
        </li>
        {published.map((document) => (
          <li key={document.kind}>
            <a href={documentPath(document.kind)} target="_blank" rel="noreferrer">
              {document.title}
            </a>
          </li>
        ))}
      </ul>
      <p className="text-meta">These open in a new tab, so this form stays as it is.</p>
    </section>
  );
}
