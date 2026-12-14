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
    path: 'browse/*',
    title: 'Browse',
    purpose: 'Videos, people, studios, and the other record types of the published catalog.',
    minRole: 'reader',
  },
  {
    path: 'identify',
    title: 'Identify a video',
    purpose: 'Check a local file or a pasted OSHash against the catalog.',
    minRole: 'reader',
  },
  {
    path: 'videos/*',
    title: 'Video',
    purpose: 'Read a published video and its file versions.',
    minRole: 'reader',
  },
  {
    path: 'people/*',
    title: 'Person',
    purpose: 'Read a published person and the videos that credit them.',
    minRole: 'reader',
  },
  {
    path: 'studios/*',
    title: 'Studio',
    purpose: 'Read a published studio and its videos.',
    minRole: 'reader',
  },
  {
    path: 'notifications',
    title: 'Notifications',
    purpose: 'Updates on your submissions, reports, and community announcements.',
    minRole: 'reader',
  },
  {
    path: 'help/*',
    title: 'Help & community rules',
    purpose: 'Short task guides, community documents, and a glossary.',
    minRole: 'reader',
  },
  {
    path: 'contributions/*',
    title: 'My contributions',
    purpose: 'Requested changes, drafts, pending submissions, and your history.',
    minRole: 'contributor',
  },
  {
    path: 'add/*',
    title: 'Add',
    purpose: 'Add a video, a person, a studio, or another record type.',
    minRole: 'contributor',
  },
  {
    path: 'review/submissions/*',
    title: 'Submissions',
    purpose: 'Review proposals from contributors.',
    minRole: 'moderator',
  },
  {
    path: 'review/hash-reports/*',
    title: 'Hash reports',
    purpose: 'Resolve reports of incorrect file matches.',
    minRole: 'moderator',
  },
  {
    path: 'review/content-reports/*',
    title: 'Content reports',
    purpose: 'Resolve reports about catalog content.',
    minRole: 'moderator',
  },
  {
    path: 'review/blocked-hashes/*',
    title: 'Blocked hashes',
    purpose: 'Manage OSHashes that cannot be matched.',
    minRole: 'moderator',
  },
  {
    path: 'review/match-cleanup/*',
    title: 'Match cleanup',
    purpose: "Clean up a member's matches after misuse.",
    minRole: 'moderator',
  },
  {
    path: 'review/archive/*',
    title: 'Archived records',
    purpose: 'Review and reactivate archived catalog records.',
    minRole: 'moderator',
  },
  {
    path: 'admin',
    title: 'Administration',
    purpose: 'Catalog growth, usage, moderation backlog, and system health.',
    minRole: 'administrator',
  },
  {
    path: 'admin/members/*',
    title: 'Members',
    purpose: 'Manage roles, restrictions, and accounts.',
    minRole: 'administrator',
  },
  {
    path: 'admin/profile-reports/*',
    title: 'Profile reports',
    purpose: 'Resolve reports about member profiles.',
    minRole: 'administrator',
  },
  {
    path: 'admin/audit-log',
    title: 'Audit log',
    purpose: 'Security events and administrative changes.',
    minRole: 'administrator',
  },
  {
    path: 'admin/metadata-profile/*',
    title: 'Metadata profile',
    purpose: 'Edit the active metadata profile and export it to pacanido.',
    minRole: 'administrator',
  },
  {
    path: 'admin/settings/*',
    title: 'Share settings',
    purpose: 'Registration, email, images, branding, and review policy.',
    minRole: 'administrator',
  },
];
