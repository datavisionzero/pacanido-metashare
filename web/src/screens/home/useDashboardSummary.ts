/**
 * What the community dashboard has to show.
 *
 * There is no dashboard endpoint yet and no catalog data, so the dashboard shows the empty-share
 * welcome. When the catalog lands, replace this with a query hook in src/api that returns the
 * published totals and recent activity, and set hasPublishedRecords from the totals.
 */
export interface DashboardSummary {
  hasPublishedRecords: boolean;
}

export function useDashboardSummary(): DashboardSummary {
  return { hasPublishedRecords: false };
}
