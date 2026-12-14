import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from './endpoints';
import { queryKeys } from './queryKeys';
import type { AddVersionRequest, CatalogCollection, CatalogQuery } from './types';

// ---- Home ----

export function useHome() {
  return useQuery({
    queryKey: queryKeys.home,
    queryFn: ({ signal }) => api.getHome(signal),
    // Other members change this data, so every visit checks for updates and shows the cached copy meanwhile.
    staleTime: 0,
  });
}

// ---- Catalog lists and records ----

/** One page of published videos. The previous page stays visible while the next one loads. */
export function useVideoList(query: CatalogQuery, enabled = true) {
  return useQuery({
    queryKey: queryKeys.catalogList('videos', query),
    queryFn: ({ signal }) => api.listVideos(query, signal),
    // Other members change this data, so every visit checks for updates and shows the cached copy meanwhile.
    staleTime: 0,
    placeholderData: keepPreviousData,
    enabled,
  });
}

/** One page of people, studios, or a classification type. */
export function useNamedList(
  collection: Exclude<CatalogCollection, 'videos'>,
  query: CatalogQuery,
) {
  return useQuery({
    queryKey: queryKeys.catalogList(collection, query),
    queryFn: ({ signal }) => api.listNamed(collection, query, signal),
    // Other members change this data, so every visit checks for updates and shows the cached copy meanwhile.
    staleTime: 0,
    placeholderData: keepPreviousData,
  });
}

export function useRecord(id: string) {
  return useQuery({
    queryKey: queryKeys.record(id),
    queryFn: ({ signal }) => api.getRecord(id, signal),
    // Other members change this data, so every visit checks for updates and shows the cached copy meanwhile.
    staleTime: 0,
  });
}

/**
 * Adds a file version to a published video. The OSHash travels only in the request body and the
 * mutation is not kept in the cache once the dialog is done with it.
 */
export function useAddVersion(recordId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (body: AddVersionRequest) => api.addVersion(recordId, body),
    gcTime: 0,
    onSuccess: (result) => {
      if (result.outcome === 'added') {
        void queryClient.invalidateQueries({ queryKey: queryKeys.record(recordId) });
        void queryClient.invalidateQueries({ queryKey: queryKeys.catalog });
        void queryClient.invalidateQueries({ queryKey: queryKeys.home });
      }
    },
  });
}
