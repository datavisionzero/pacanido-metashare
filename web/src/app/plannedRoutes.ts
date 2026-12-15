import type { Role } from '../api';

// Destinations that exist in the navigation but have no screen yet. Each renders the shared
// <NotAvailableYet> state. To build one, add a real <Route> in routes.tsx and delete its entry here.

export interface PlannedRoute {
  /** Route path relative to the root, React Router syntax. */
  path: string;
  title: string;
  /** One sentence about what the screen will offer. */
  purpose: string;
  minRole: Role;
}

export const PLANNED_ROUTES: readonly PlannedRoute[] = [
  {
    path: 'identify',
    title: 'Identify a video',
    purpose: 'Check a local file or a pasted OSHash against the catalog.',
    minRole: 'reader',
  },
  {
    path: 'review/content-reports/*',
    title: 'Content reports',
    purpose: 'Resolve reports about catalog content.',
    minRole: 'moderator',
  },
  {
    path: 'review/archive/*',
    title: 'Archived records',
    purpose: 'Review and reactivate archived catalog records.',
    minRole: 'moderator',
  },
  {
    path: 'admin/profile-reports/*',
    title: 'Profile reports',
    purpose: 'Resolve reports about member profiles.',
    minRole: 'administrator',
  },
  {
    path: 'admin/metadata-profile/*',
    title: 'Metadata profile',
    purpose: 'Edit the active metadata profile and export it to pacanido.',
    minRole: 'administrator',
  },
];
