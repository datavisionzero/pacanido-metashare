import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { looksLikeOshash } from '../lib/oshash';
import { apiRequest } from './client';
import { withQuery } from './paths';
import type { CatalogCollection, NamedSummary, VideoSummary } from './types';

// Catalog search (decision record 0025): suggestions for the catalog search, personal saved searches, and the
// member's list preferences. The server checks every request; saved searches are visible to their owner only.

const web = '/api/web';

export const searchPaths = {
  suggestions: `${web}/search/suggestions`,
  savedSearches: `${web}/saved-searches`,
  savedSearch: (id: string) => `${web}/saved-searches/${encodeURIComponent(id)}`,
  listPreferences: `${web}/list-preferences`,
};

export type ListView = 'grid' | 'table';

/** The collections whose members choose between an image grid and a table. */
export type ViewCollection = 'videos' | 'people' | 'studios';

export interface ListViews {
  videos: ListView;
  people: ListView;
  studios: ListView;
}

export interface ListPreferences {
  pageSize: number;
  /** The views in effect: the member's choice while artwork is on, otherwise the table. */
  views: ListViews;
  defaultView: ListView;
  artworkEnabled: boolean;
  chosen: { pageSize: number | null; views: Partial<Record<ViewCollection, ListView | null>> };
}

export interface ListPreferencesChange {
  pageSize?: number;
  views?: Partial<Record<ViewCollection, ListView>>;
}

export interface SavedSearch {
  id: string;
  name: string;
  collection: CatalogCollection;
  /** Canonical list parameters: `q`, `sort`, and filters such as `studio` or `missing`. */
  parameters: Record<string, string>;
  createdAt: string;
  updatedAt: string;
}

export interface SavedSearchRequest {
  name?: string;
  collection?: CatalogCollection;
  parameters?: Record<string, string>;
}

export interface SuggestionGroup {
  collection: CatalogCollection;
  total: number;
  items: (VideoSummary | NamedSummary)[];
}

const keys = {
  suggestions: (q: string) => ['search-suggestions', q] as const,
  savedSearches: ['saved-searches'] as const,
  listPreferences: ['list-preferences'] as const,
};

export const searchApi = {
  suggestions: (q: string, signal?: AbortSignal) =>
    apiRequest<{ groups: SuggestionGroup[] }>('GET', withQuery(searchPaths.suggestions, { q }), {
      signal,
    }),
  listSavedSearches: (signal?: AbortSignal) =>
    apiRequest<{ items: SavedSearch[] }>('GET', searchPaths.savedSearches, { signal }),
  createSavedSearch: (body: SavedSearchRequest) =>
    apiRequest<SavedSearch>('POST', searchPaths.savedSearches, { body }),
  updateSavedSearch: (id: string, body: SavedSearchRequest) =>
    apiRequest<SavedSearch>('PUT', searchPaths.savedSearch(id), { body }),
  deleteSavedSearch: (id: string) => apiRequest<undefined>('DELETE', searchPaths.savedSearch(id)),
  getListPreferences: (signal?: AbortSignal) =>
    apiRequest<ListPreferences>('GET', searchPaths.listPreferences, { signal }),
  saveListPreferences: (body: ListPreferencesChange) =>
    apiRequest<ListPreferences>('PUT', searchPaths.listPreferences, { body }),
};

/**
 * Suggestions while the member types. A complete OSHash is never sent: it belongs to Identify a video. The query key
 * holds the text, so a late response to an older query never replaces the current suggestions.
 */
export function useSuggestions(q: string) {
  const text = q.trim();
  const enabled = text.length >= 2 && !looksLikeOshash(text);
  return useQuery({
    queryKey: keys.suggestions(text),
    queryFn: ({ signal }) => searchApi.suggestions(text, signal),
    enabled,
    staleTime: 10_000,
    placeholderData: enabled ? keepPreviousData : undefined,
  });
}

export function useSavedSearches() {
  return useQuery({
    queryKey: keys.savedSearches,
    queryFn: ({ signal }) => searchApi.listSavedSearches(signal),
  });
}

export function useCreateSavedSearch() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (body: SavedSearchRequest) => searchApi.createSavedSearch(body),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: keys.savedSearches }),
  });
}

export function useUpdateSavedSearch() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, ...body }: SavedSearchRequest & { id: string }) =>
      searchApi.updateSavedSearch(id, body),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: keys.savedSearches }),
  });
}

export function useDeleteSavedSearch() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => searchApi.deleteSavedSearch(id),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: keys.savedSearches }),
  });
}

export function useListPreferences() {
  return useQuery({
    queryKey: keys.listPreferences,
    queryFn: ({ signal }) => searchApi.getListPreferences(signal),
    staleTime: 60_000,
  });
}

/** Saves a change and shows it at once; the server's answer replaces the optimistic value. */
export function useSaveListPreferences() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (change: ListPreferencesChange) => searchApi.saveListPreferences(change),
    onMutate: (change) => {
      const current = queryClient.getQueryData<ListPreferences>(keys.listPreferences);
      if (!current) return;
      queryClient.setQueryData<ListPreferences>(keys.listPreferences, {
        ...current,
        pageSize: change.pageSize ?? current.pageSize,
        views: current.artworkEnabled ? { ...current.views, ...change.views } : current.views,
      });
    },
    onSuccess: (result) => queryClient.setQueryData(keys.listPreferences, result),
  });
}
