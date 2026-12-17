import {
  Archive,
  Ban,
  BookOpen,
  ClipboardList,
  Eraser,
  Gauge,
  HardDrive,
  Flag,
  Hash,
  History,
  House,
  IdCard,
  LayoutGrid,
  LifeBuoy,
  ListChecks,
  Mail,
  MessagesSquare,
  ScanSearch,
  ScrollText,
  Settings,
  SlidersHorizontal,
  SquarePen,
  Users,
  type LucideIcon,
} from 'lucide-react';
import type { Role } from '../api';
import { hasRole } from './roles';

// The navigation follows the vision's navigation table. Each destination states the lowest role
// that can open it. The server checks every request; this only hides destinations.

export interface NavItem {
  to: string;
  label: string;
  section?: 'Community' | 'Catalog' | 'System';
  icon: LucideIcon;
  minRole: Role;
  /** Match the path exactly, for index routes such as Home. */
  end?: boolean;
}

export interface NavGroup {
  id: 'main' | 'review' | 'administration';
  /** Visible group heading. The main group has none. */
  label?: string;
  items: readonly NavItem[];
}

export const NAVIGATION: readonly NavGroup[] = [
  {
    id: 'main',
    items: [
      { to: '/', label: 'Home', icon: House, minRole: 'reader', end: true },
      { to: '/browse', label: 'Browse', icon: LayoutGrid, minRole: 'reader' },
      { to: '/identify', label: 'Identify a video', icon: ScanSearch, minRole: 'reader' },
      { to: '/contributions', label: 'My contributions', icon: SquarePen, minRole: 'contributor' },
    ],
  },
  {
    id: 'review',
    label: 'Review',
    items: [
      { to: '/review/submissions', label: 'Submissions', icon: ListChecks, minRole: 'moderator' },
      { to: '/review/hash-reports', label: 'Hash reports', icon: Hash, minRole: 'moderator' },
      { to: '/review/content-reports', label: 'Content reports', icon: Flag, minRole: 'moderator' },
      { to: '/review/blocked-hashes', label: 'Blocked hashes', icon: Ban, minRole: 'moderator' },
      { to: '/review/hash-history', label: 'Hash history', icon: History, minRole: 'moderator' },
      { to: '/review/match-cleanup', label: 'Match cleanup', icon: Eraser, minRole: 'moderator' },
      { to: '/review/archive', label: 'Archived records', icon: Archive, minRole: 'moderator' },
    ],
  },
  {
    id: 'administration',
    label: 'Administration',
    items: [
      {
        to: '/admin',
        label: 'Overview',
        icon: Gauge,
        minRole: 'administrator',
        end: true,
      },
      {
        to: '/admin/members',
        section: 'Community',
        label: 'Members',
        icon: Users,
        minRole: 'administrator',
      },
      {
        to: '/admin/invitations',
        section: 'Community',
        label: 'Invitations',
        icon: Mail,
        minRole: 'administrator',
      },
      {
        to: '/admin/messages',
        section: 'Community',
        label: 'Member messages',
        icon: MessagesSquare,
        minRole: 'administrator',
      },
      {
        to: '/admin/documents',
        section: 'Community',
        label: 'Community documents',
        icon: BookOpen,
        minRole: 'administrator',
      },
      {
        to: '/admin/profile-reports',
        section: 'Community',
        label: 'Profile reports',
        icon: IdCard,
        minRole: 'administrator',
      },
      {
        to: '/admin/audit-log',
        section: 'System',
        label: 'Audit log',
        icon: ScrollText,
        minRole: 'administrator',
      },
      {
        to: '/admin/metadata-profile',
        section: 'Catalog',
        label: 'Metadata Profile',
        icon: SlidersHorizontal,
        minRole: 'administrator',
      },
      {
        to: '/admin/catalog/requirements',
        section: 'Catalog',
        label: 'Catalog requirements',
        icon: ClipboardList,
        minRole: 'administrator',
      },
      {
        to: '/admin/settings',
        section: 'System',
        label: 'Share settings',
        icon: Settings,
        minRole: 'administrator',
      },
      {
        to: '/admin/storage',
        section: 'System',
        label: 'Storage and artwork',
        icon: HardDrive,
        minRole: 'administrator',
      },
    ],
  },
];

/** Always shown at the bottom of the navigation. */
export const HELP_ITEM: NavItem = {
  to: '/help',
  label: 'Help & community rules',
  icon: LifeBuoy,
  minRole: 'reader',
};

/** The record picker on Home and My contributions. */
export const ADD_ACTION = { to: '/add', label: 'Add', minRole: 'contributor' as Role };

/** API access lives in the account menu. */
export const API_ACCESS_PATH = '/account/api-access';

/** The member's own account page, in the account menu. */
export const ACCOUNT_PATH = '/account';

/** The groups and items the role can open. Empty groups are removed. */
export function navigationFor(role: Role): NavGroup[] {
  return NAVIGATION.map((group) => ({
    ...group,
    items: group.items.filter((item) => hasRole(role, item.minRole)),
  })).filter((group) => group.items.length > 0);
}

export function canAdd(role: Role): boolean {
  return hasRole(role, ADD_ACTION.minRole);
}
