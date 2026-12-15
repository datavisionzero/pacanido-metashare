import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { apiRequest } from './client';
import { paths, withQuery } from './paths';
import type { AdminDashboard, CommunityStatistics, DashboardRange } from './statisticsTypes';

export const statisticsApi = {
  community: (signal?: AbortSignal) =>
    apiRequest<CommunityStatistics>('GET', paths.communityStatistics, { signal }),
  dashboard: (range: DashboardRange, signal?: AbortSignal) =>
    apiRequest<AdminDashboard>('GET', withQuery(paths.adminDashboard, { range }), { signal }),
};

export const statisticsKeys = {
  community: ['statistics', 'community'] as const,
  dashboard: (range: DashboardRange) => ['admin', 'dashboard', range] as const,
};

/** The community totals. Other members change them, so every visit checks for updates. */
export function useCommunityStatistics() {
  return useQuery({
    queryKey: statisticsKeys.community,
    queryFn: ({ signal }) => statisticsApi.community(signal),
    staleTime: 0,
  });
}

/** The administration dashboard for one range; the previous range stays visible while the next loads. */
export function useAdminDashboard(range: DashboardRange) {
  return useQuery({
    queryKey: statisticsKeys.dashboard(range),
    queryFn: ({ signal }) => statisticsApi.dashboard(range, signal),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
}
