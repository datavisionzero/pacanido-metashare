// Types of the statistics endpoints: the community totals and the administration dashboard.

/** Totals of the published catalog that every member can read. Withheld and archived records stay out. */
export interface CommunityTotals {
  videos: number;
  versions: number;
  hashes: number;
  people: number;
  studios: number;
  categories: number;
  genres: number;
  tags: number;
  sources: number;
  members: number;
}

export interface CommunityStatistics {
  totals: CommunityTotals;
  /** Whether any record is published. Until then the summary stays hidden. */
  published: boolean;
}

export type DashboardRange = 7 | 30 | 365;

/** One UTC day. Catalog totals are absent for a day without a snapshot. */
export interface DashboardDay {
  day: string;
  videos?: number | null;
  versions?: number | null;
  hashes?: number | null;
  people?: number | null;
  studios?: number | null;
  members?: number | null;
  registrations: number;
  activeMembers: number;
  apiRequests: number;
  sourceRequests: number;
  contributionRequests: number;
  hashChecks: number;
  matches: number;
  misses: number;
}

export interface DashboardApiSummary {
  hashIndexAvailable: boolean;
  requests: number;
  sourceRequests: number;
  contributionRequests: number;
  hashChecks: number;
  matches: number;
  misses: number;
  failedChecks: number;
  /** Matches divided by matches plus misses; absent without an answered check. */
  hitRate?: number | null;
}

export interface DashboardHealthItem {
  key: string;
  state: 'ok' | 'attention' | 'failing' | 'off';
  summary: string;
  link: string;
}

export interface DashboardTaskFailure {
  kind: string;
  count: number;
  maxAttempts: number;
  lastError?: string | null;
}

export interface AdminDashboard {
  range: DashboardRange;
  from: string;
  to: string;
  days: DashboardDay[];
  catalog: {
    current: CommunityTotals;
    videosAtStart?: number | null;
    registrations: number;
    peakActiveMembers: number;
  };
  api: DashboardApiSummary;
  backlog: { submissions: number; contentReports: number; matchReports: number };
  storage: { databaseBytes: number; imageFiles: number; imageBytes: number };
  health: DashboardHealthItem[];
  tasks: {
    pending: number;
    overdue: number;
    retrying: number;
    failures: DashboardTaskFailure[];
    lastCompletedAt?: string | null;
  };
  /**
   * The creation time of the last backup `backup create` completed, null when the share was never
   * backed up. After a restore it is the restored backup's time and `restored` is true.
   */
  backup: { lastBackupAt?: string | null; restored: boolean };
}
