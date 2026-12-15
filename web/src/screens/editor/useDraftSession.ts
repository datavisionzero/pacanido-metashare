import { useCallback, useEffect, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import {
  api,
  isApiError,
  queryKeys,
  type ApiError,
  type CatalogChange,
  type Draft,
  type DraftRecordSummary,
  type MergeConflict,
  type MergeResolution,
  type ProposalItem,
} from '../../api';
import { hasContent, normalizeItems, serializeItems } from '../../lib/proposal';
import { useAutosave, type SaveStatus } from './useAutosave';

export interface SavedDraftState {
  id: string;
  version: number;
  updatedAt: string;
  expiresAt: string;
  /** The items the server holds at this version: the base of a merge with another tab. */
  items: ProposalItem[];
}

/** A field error of the last save, addressed to a record of the proposal. */
export interface ItemFieldError {
  ref: string | null;
  field: string | null;
  message: string;
}

/** Another draft of the member already edits one of these records. */
export interface OtherDraft {
  draftId: string | null;
  records: DraftRecordSummary[];
}

export interface DraftSessionOptions {
  /** The saved draft, or null for a proposal that has not been saved yet. */
  draft: SavedDraftState | null;
  /** The editor's starting content. */
  items: ProposalItem[];
  /** Catalog changes since the draft started, from the draft as loaded. */
  catalogChanges?: CatalogChange[];
  /** Called once after the first save created the draft, with the content at that moment. */
  onCreated?: (draft: Draft, items: ProposalItem[]) => void;
}

/** A merge of two tabs that needs the author's decisions. */
export interface TabConflict {
  conflicts: MergeConflict[];
  /** The common ancestor of the open editor and the latest saved draft. */
  base: ProposalItem[];
}

export interface DraftSession {
  items: ProposalItem[];
  setItems: (update: (items: ProposalItem[]) => ProposalItem[]) => void;
  saved: SavedDraftState | null;
  /** The latest saved draft, also right after a save in the same event handler. */
  getSaved: () => SavedDraftState | null;
  status: SaveStatus;
  dirty: boolean;
  saving: boolean;
  saveNow: () => Promise<boolean>;
  errors: ItemFieldError[];
  formError: string | null;
  limitError: ApiError | null;
  otherDraft: OtherDraft | null;
  tabConflict: TabConflict | null;
  resolveTabConflict: (resolutions: MergeResolution[]) => Promise<boolean>;
  merging: boolean;
  catalogChanges: CatalogChange[];
  applyCatalogChanges: (resolutions: MergeResolution[]) => Promise<boolean>;
  applyingCatalog: boolean;
  catalogError: string | null;
}

/** Maps a server field path such as "items[1].document.title" to the record and field. */
export function errorTarget(
  path: string,
  items: readonly ProposalItem[],
): { ref: string | null; field: string | null } {
  const match = /^items\[(\d+)\](?:\.document)?\.?([A-Za-z][A-Za-z0-9]*)?/.exec(path);
  if (!match) return { ref: null, field: null };
  const item = items[Number(match[1])];
  return { ref: item?.ref ?? null, field: match[2] && match[2] !== 'ref' ? match[2] : null };
}

/**
 * The open draft of one editor: local content, autosave, and the server's merge operation for a
 * draft saved elsewhere in the meantime. A stale save pauses autosave and keeps the local content.
 * Independent changes combine automatically; conflicting ones wait for the author's decisions.
 */
export function useDraftSession({
  draft,
  items: initialItems,
  catalogChanges: initialCatalogChanges = [],
  onCreated,
}: DraftSessionOptions): DraftSession {
  const queryClient = useQueryClient();
  const [items, setItemsState] = useState<ProposalItem[]>(initialItems);
  const [saved, setSaved] = useState<SavedDraftState | null>(draft);
  // The content the server last confirmed. Before the first save of an edit, the published state.
  const [confirmed, setConfirmed] = useState<string | null>(() =>
    draft ? serializeItems(draft.items) : null,
  );
  const [initial] = useState(() => serializeItems(initialItems));
  const [errors, setErrors] = useState<ItemFieldError[]>([]);
  const [formError, setFormError] = useState<string | null>(null);
  const [limitError, setLimitError] = useState<ApiError | null>(null);
  const [otherDraft, setOtherDraft] = useState<OtherDraft | null>(null);
  const [tabConflict, setTabConflict] = useState<TabConflict | null>(null);
  const [paused, setPaused] = useState(false);
  const [merging, setMerging] = useState(false);
  const [catalogChanges, setCatalogChanges] = useState(initialCatalogChanges);
  const [applyingCatalog, setApplyingCatalog] = useState(false);
  const [catalogError, setCatalogError] = useState<string | null>(null);

  const itemsRef = useRef(items);
  const savedRef = useRef(saved);
  const onCreatedRef = useRef(onCreated);
  useEffect(() => {
    itemsRef.current = items;
    savedRef.current = saved;
    onCreatedRef.current = onCreated;
  });

  const content = serializeItems(items);
  const dirty =
    confirmed !== null
      ? content !== confirmed
      : items.some((item) => item.action === 'create' && hasContent(item)) || content !== initial;

  const setItems = useCallback((update: (items: ProposalItem[]) => ProposalItem[]) => {
    setItemsState((current) => {
      const next = update(current);
      itemsRef.current = next;
      return next;
    });
  }, []);

  const remember = useCallback(
    (result: Draft) => {
      const next: SavedDraftState = {
        id: result.id,
        version: result.version,
        updatedAt: result.updatedAt,
        expiresAt: result.expiresAt,
        items: result.items,
      };
      savedRef.current = next;
      setSaved(next);
      queryClient.setQueryData(queryKeys.draft(result.id), (current: Draft | undefined) => ({
        ...result,
        catalogChanges: current?.catalogChanges,
      }));
      void queryClient.invalidateQueries({ queryKey: queryKeys.drafts, exact: true });
      void queryClient.invalidateQueries({ queryKey: queryKeys.contributionLimits });
      void queryClient.invalidateQueries({ queryKey: queryKeys.home });
    },
    [queryClient],
  );

  const reportError = useCallback((error: unknown, snapshot: readonly ProposalItem[]) => {
    if (isApiError(error) && error.code === 'draft_exists') {
      const records = Array.isArray(error.details.records)
        ? (error.details.records as DraftRecordSummary[])
        : [];
      setOtherDraft({ draftId: error.detail('draftId'), records });
      return;
    }
    if (isApiError(error) && error.code === 'limit_reached') {
      setLimitError(error);
      return;
    }
    const fieldErrors: ItemFieldError[] = [];
    if (isApiError(error)) {
      for (const field of error.fields) {
        fieldErrors.push({ ...errorTarget(field.field, snapshot), message: field.message });
      }
    }
    setErrors(fieldErrors);
    if (fieldErrors.length === 0) {
      setFormError(isApiError(error) ? error.message : 'The draft could not be saved.');
    }
  }, []);

  /**
   * Combines the open editor with the latest saved draft and saves the result once it is clean.
   * Loops while the draft keeps moving or the member keeps typing during a request.
   */
  const reconcile = useCallback(
    async (startBase: ProposalItem[], resolutions: MergeResolution[]): Promise<boolean> => {
      const current = savedRef.current;
      if (!current) return false;
      setMerging(true);
      let base = startBase;
      try {
        for (let attempt = 0; attempt < 5; attempt++) {
          const latest = await api.getDraft(current.id);
          const local = itemsRef.current;
          const result = await api.mergeDraft(
            current.id,
            normalizeItems(base),
            normalizeItems(local),
            resolutions,
          );
          if (result.version !== latest.version || itemsRef.current !== local) continue;
          if (result.conflicts.length > 0) {
            setTabConflict({ conflicts: result.conflicts, base });
            return false;
          }
          // Clean: the open editor continues from the combined content.
          setItems(() => result.items);
          const snapshot = itemsRef.current;
          try {
            const put = await api.saveDraft(current.id, result.version, normalizeItems(snapshot));
            remember(put);
            setConfirmed(serializeItems(snapshot));
            setTabConflict(null);
            setPaused(false);
            setErrors([]);
            setFormError(null);
            return true;
          } catch (error) {
            if (isApiError(error) && error.code === 'draft_conflict') {
              base = latest.items;
              continue;
            }
            reportError(error, snapshot);
            setPaused(false);
            return false;
          }
        }
        setFormError('The draft keeps changing elsewhere. Wait a moment and save again.');
        return false;
      } catch (error) {
        setFormError(
          isApiError(error) ? error.message : 'The latest draft could not be loaded. Try again.',
        );
        return false;
      } finally {
        setMerging(false);
      }
    },
    [remember, reportError, setItems],
  );

  const save = useCallback(async (): Promise<boolean> => {
    const snapshot = itemsRef.current;
    const current = savedRef.current;
    setFormError(null);
    setOtherDraft(null);
    setLimitError(null);
    try {
      const result = current
        ? await api.saveDraft(current.id, current.version, normalizeItems(snapshot))
        : await api.createDraft(normalizeItems(snapshot));
      remember(result);
      setConfirmed(serializeItems(snapshot));
      setErrors([]);
      if (!current) onCreatedRef.current?.(result, itemsRef.current);
      return true;
    } catch (error) {
      if (current && isApiError(error) && error.code === 'draft_conflict') {
        // Another tab or device saved first: keep the open work and combine it with that save.
        setPaused(true);
        await reconcile(current.items, []);
        return false;
      }
      reportError(error, snapshot);
      return false;
    }
  }, [reconcile, remember, reportError]);

  const autosave = useAutosave({
    content,
    dirty,
    everSaved: saved !== null,
    save,
    paused: paused || tabConflict !== null,
  });

  const resolveTabConflict = useCallback(
    (resolutions: MergeResolution[]) =>
      tabConflict ? reconcile(tabConflict.base, resolutions) : Promise.resolve(true),
    [reconcile, tabConflict],
  );

  const applyCatalogChanges = useCallback(
    async (resolutions: MergeResolution[]): Promise<boolean> => {
      setCatalogError(null);
      setApplyingCatalog(true);
      try {
        if (dirty || !savedRef.current) {
          const ok = await autosave.saveNow();
          if (!ok) return false;
        }
        const current = savedRef.current;
        if (!current) return false;
        const result = await api.resolveDraft(current.id, current.version, resolutions);
        remember(result);
        setItems(() => result.items);
        setConfirmed(serializeItems(result.items));
        setCatalogChanges([]);
        return true;
      } catch (error) {
        setCatalogError(
          isApiError(error) ? error.message : 'The catalog changes could not be applied.',
        );
        return false;
      } finally {
        setApplyingCatalog(false);
      }
    },
    [autosave, dirty, remember, setItems],
  );

  return {
    items,
    setItems,
    saved,
    getSaved: () => savedRef.current,
    status: autosave.status,
    dirty,
    saving: autosave.saving || merging,
    saveNow: autosave.saveNow,
    errors,
    formError,
    limitError,
    otherDraft,
    tabConflict,
    resolveTabConflict,
    merging,
    catalogChanges,
    applyCatalogChanges,
    applyingCatalog,
    catalogError,
  };
}
