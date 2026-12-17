import { PageTitle } from '../../app/shell/PageTitle';
import { Link } from 'react-router';
import {
  BookOpen,
  ChevronRight,
  HardDrive,
  Mail,
  ScrollText,
  Settings,
  SlidersHorizontal,
  type LucideIcon,
} from 'lucide-react';
import { useDocumentTitle } from '../../app/useSession';
import { AdminDashboardPanel } from './dashboard/AdminDashboardPanel';
import './AdminHomePage.css';

interface Area {
  to: string;
  title: string;
  summary: string;
  icon: LucideIcon;
}

// The administration areas, below the dashboard.
const AREAS: readonly Area[] = [
  {
    to: '/admin/settings',
    title: 'Share settings',
    summary:
      'Registration, email delivery, the public landing page, moderation, and audit retention.',
    icon: Settings,
  },
  {
    to: '/admin/metadata-profile',
    title: 'Metadata Profile',
    summary:
      'The metadata profile with its custom fields, external IDs, and codes, and the requirements for new records.',
    icon: SlidersHorizontal,
  },
  {
    to: '/admin/storage',
    title: 'Storage and artwork',
    summary:
      'The object storage connection and its test, catalog artwork, profile pictures, and missing images.',
    icon: HardDrive,
  },
  {
    to: '/admin/documents',
    title: 'Community documents',
    summary:
      'Description, rules, guidelines, privacy policy, and legal notice, with acknowledgments.',
    icon: BookOpen,
  },
  {
    to: '/admin/invitations',
    title: 'Invitations',
    summary: 'Single-use links that assign a role, optionally for one email address.',
    icon: Mail,
  },
  {
    to: '/admin/audit-log',
    title: 'Audit log',
    summary: 'Security events and administrative changes with before and after values.',
    icon: ScrollText,
  },
];

/** Administration: the dashboard with health, backlog, and usage charts, then the entry to every area. */
export function AdminHomePage() {
  useDocumentTitle('Administration');
  return (
    <div className="page admin-home">
      <PageTitle>Administration</PageTitle>
      <AdminDashboardPanel />
      <h2 className="admin-areas-heading">Areas</h2>
      <ul className="admin-areas">
        {AREAS.map(({ to, title, summary, icon: Icon }) => (
          <li key={to}>
            <Link to={to} className="admin-area">
              <span className="admin-area-icon" aria-hidden="true">
                <Icon />
              </span>
              <span className="admin-area-text">
                <span className="admin-area-title">{title}</span>
                <span className="text-meta">{summary}</span>
              </span>
              <ChevronRight aria-hidden="true" className="admin-area-chevron" />
            </Link>
          </li>
        ))}
      </ul>
    </div>
  );
}
