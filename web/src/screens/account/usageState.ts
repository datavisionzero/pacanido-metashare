import type { ApiUsage } from '../../api';

export type UsageState = 'normal' | 'nearly_exhausted' | 'exhausted' | 'disabled';

/** Nearly exhausted from the last tenth of the allowance on. */
export function usageState(usage: ApiUsage): UsageState {
  if (usage.limit === 0) return 'disabled';
  if (usage.remaining <= 0) return 'exhausted';
  if (usage.remaining <= usage.limit / 10) return 'nearly_exhausted';
  return 'normal';
}
