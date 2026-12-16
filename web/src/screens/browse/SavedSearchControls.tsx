import { useState, type SubmitEvent } from 'react';
import { useNavigate } from 'react-router';
import { Bookmark, ChevronDown, Pencil, Trash2 } from 'lucide-react';
import {
  isApiError,
  useCreateSavedSearch,
  useDeleteSavedSearch,
  useSavedSearches,
  useUpdateSavedSearch,
  type CatalogCollection,
  type SavedSearch,
} from '../../api';
import { Button, Dialog, IconButton, Menu, Notice, TextField, useToast } from '../../components';
import { tooLong } from '../../lib/forms';
import { looksLikeOshash } from '../../lib/oshash';
import { COLLECTIONS } from '../../lib/records';
import { browsePath, savedSearchPath } from './filters';

/** The server's limit for a saved search name, in characters. */
const NAME_LIMIT = 100;

function sameParameters(a: Record<string, string>, b: Record<string, string>): boolean {
  const keys = new Set([...Object.keys(a), ...Object.keys(b)]);
  return [...keys].every((key) => (a[key] ?? '') === (b[key] ?? ''));
}

interface SavedSearchControlsProps {
  collection: CatalogCollection;
  /** The current search text, sort, and filters as list parameters. */
  parameters: Record<string, string>;
  /** The open saved search from the address, if any. */
  savedId: string | null;
}

/**
 * Personal saved searches: open one, save the current search, update the open one, and rename or delete. Saving is
 * always explicit. A search for an OSHash cannot be saved; Identify a video checks hashes without keeping them.
 */
export function SavedSearchControls({ collection, parameters, savedId }: SavedSearchControlsProps) {
  const navigate = useNavigate();
  const toast = useToast();
  const saved = useSavedSearches();
  const update = useUpdateSavedSearch();
  const [saving, setSaving] = useState(false);
  const [managing, setManaging] = useState(false);
  const items = saved.data?.items ?? [];
  const open = items.find((item) => item.id === savedId) ?? null;
  const changed =
    open !== null &&
    (open.collection !== collection || !sameParameters(open.parameters, parameters));
  const lookup = looksLikeOshash(parameters.q ?? '');

  const menuItems = [
    ...items.map((item) => ({
      key: item.id,
      label: (
        <span className="saved-search-item">
          <span>{item.name}</span>
          <span className="text-meta">
            {COLLECTIONS.find((candidate) => candidate.id === item.collection)?.label}
          </span>
        </span>
      ),
      to: savedSearchPath(item),
    })),
    ...(items.length > 0
      ? [
          {
            key: 'manage',
            label: 'Rename or delete…',
            icon: <Pencil />,
            onSelect: () => setManaging(true),
          },
        ]
      : []),
  ];

  return (
    <div className="saved-search-controls">
      {items.length > 0 && (
        <Menu
          label="Saved searches"
          align="end"
          triggerClassName="button button-secondary button-medium"
          trigger={
            <>
              <Bookmark aria-hidden="true" />
              Saved
              <ChevronDown aria-hidden="true" />
            </>
          }
          items={menuItems}
        />
      )}
      {open && changed && (
        <Button
          variant="secondary"
          loading={update.isPending}
          onClick={() =>
            update.mutate(
              { id: open.id, collection, parameters },
              {
                onSuccess: () => toast.show({ message: `“${open.name}” now uses this search.` }),
                onError: (error) =>
                  toast.show({
                    tone: 'danger',
                    message: isApiError(error)
                      ? error.message
                      : 'The saved search was not updated.',
                  }),
              },
            )
          }
        >
          Update “{open.name}”
        </Button>
      )}
      {!lookup && (!open || changed) && (
        <Button variant="secondary" icon={<Bookmark />} onClick={() => setSaving(true)}>
          Save search
        </Button>
      )}
      <SaveSearchDialog
        open={saving}
        collection={collection}
        parameters={parameters}
        onClose={() => setSaving(false)}
        onSaved={(search) => {
          setSaving(false);
          toast.show({ message: `Saved as “${search.name}”. Only you can see it.` });
          void navigate(savedSearchPath(search), { replace: true });
        }}
      />
      <ManageSavedSearchesDialog
        open={managing}
        items={items}
        onClose={() => setManaging(false)}
        onDeleted={(id) => {
          if (id === savedId) {
            void navigate(browsePath(collection, parameters), { replace: true });
          }
        }}
      />
    </div>
  );
}

function SaveSearchDialog({
  open,
  collection,
  parameters,
  onClose,
  onSaved,
}: {
  open: boolean;
  collection: CatalogCollection;
  parameters: Record<string, string>;
  onClose: () => void;
  onSaved: (search: SavedSearch) => void;
}) {
  const create = useCreateSavedSearch();
  const [name, setName] = useState('');
  const [lengthError, setLengthError] = useState<string | null>(null);
  const error = create.error && isApiError(create.error) ? create.error : null;
  const nameError = lengthError ?? error?.fields.find((field) => field.field === 'name')?.message;

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const problem = tooLong(name, NAME_LIMIT);
    setLengthError(problem);
    if (problem) return;
    create.mutate(
      { name: name.trim(), collection, parameters },
      {
        onSuccess: (search) => {
          setName('');
          create.reset();
          onSaved(search);
        },
      },
    );
  };

  return (
    <Dialog
      open={open}
      onClose={() => {
        create.reset();
        onClose();
      }}
      size="small"
      title="Save search"
      description="Saved searches are private. Opening one later shows the current catalog."
      dismissible={!create.isPending}
      footer={
        <>
          <Button variant="secondary" onClick={onClose} disabled={create.isPending}>
            Cancel
          </Button>
          <Button
            variant="primary"
            type="submit"
            form="save-search-form"
            loading={create.isPending}
          >
            Save
          </Button>
        </>
      }
    >
      <form id="save-search-form" onSubmit={submit}>
        <TextField
          label="Name"
          value={name}
          limit={NAME_LIMIT}
          required
          autoFocus
          onChange={(event) => {
            setName(event.target.value);
            setLengthError(null);
          }}
          error={nameError}
        />
        {error && !nameError && (
          <Notice tone="danger" title="The search was not saved">
            {error.message}
          </Notice>
        )}
      </form>
    </Dialog>
  );
}

function ManageSavedSearchesDialog({
  open,
  items,
  onClose,
  onDeleted,
}: {
  open: boolean;
  items: readonly SavedSearch[];
  onClose: () => void;
  onDeleted: (id: string) => void;
}) {
  const update = useUpdateSavedSearch();
  const remove = useDeleteSavedSearch();
  const [editing, setEditing] = useState<{ id: string; name: string } | null>(null);
  const [confirming, setConfirming] = useState<string | null>(null);
  const [lengthError, setLengthError] = useState<string | null>(null);
  const error =
    lengthError ?? (update.error && isApiError(update.error) ? update.error.message : null);

  return (
    <Dialog open={open} onClose={onClose} title="Saved searches" size="medium">
      <ul className="saved-search-list">
        {items.map((item) => (
          <li key={item.id}>
            {editing?.id === item.id ? (
              <form
                className="saved-search-rename"
                onSubmit={(event) => {
                  event.preventDefault();
                  const problem = tooLong(editing.name, NAME_LIMIT);
                  setLengthError(problem);
                  if (problem) return;
                  update.mutate(
                    { id: item.id, name: editing.name.trim() },
                    { onSuccess: () => setEditing(null) },
                  );
                }}
              >
                <TextField
                  label={`New name for ${item.name}`}
                  value={editing.name}
                  limit={NAME_LIMIT}
                  autoFocus
                  onChange={(event) => {
                    setEditing({ id: item.id, name: event.target.value });
                    setLengthError(null);
                  }}
                  error={error ?? undefined}
                />
                <Button type="submit" variant="primary" size="small" loading={update.isPending}>
                  Rename
                </Button>
                <Button size="small" variant="quiet" onClick={() => setEditing(null)}>
                  Cancel
                </Button>
              </form>
            ) : confirming === item.id ? (
              <>
                <span className="saved-search-name">
                  Delete “{item.name}”? Only the saved search is removed.
                </span>
                <Button
                  size="small"
                  variant="danger"
                  loading={remove.isPending}
                  onClick={() =>
                    remove.mutate(item.id, {
                      onSuccess: () => {
                        setConfirming(null);
                        onDeleted(item.id);
                      },
                    })
                  }
                >
                  Delete
                </Button>
                <Button size="small" variant="quiet" onClick={() => setConfirming(null)}>
                  Cancel
                </Button>
              </>
            ) : (
              <>
                <span className="saved-search-name">{item.name}</span>
                <IconButton
                  size="small"
                  label={`Rename ${item.name}`}
                  icon={<Pencil />}
                  onClick={() => {
                    update.reset();
                    setEditing({ id: item.id, name: item.name });
                  }}
                />
                <IconButton
                  size="small"
                  label={`Delete ${item.name}`}
                  icon={<Trash2 />}
                  onClick={() => setConfirming(item.id)}
                />
              </>
            )}
          </li>
        ))}
        {items.length === 0 && <li className="text-secondary">No saved searches.</li>}
      </ul>
    </Dialog>
  );
}
