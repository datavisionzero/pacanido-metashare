import { Link } from 'react-router';
import { Film, Plus, ScanSearch, UserPlus } from 'lucide-react';
import type { Role } from '../../api';
import { hasRole } from '../../app/roles';
import {
  shareDisplayName,
  useDocumentTitle,
  useShare,
  useSignedInMember,
} from '../../app/useSession';
import { ButtonLink, EmptyState } from '../../components';
import { useDashboardSummary } from './useDashboardSummary';

/** The community dashboard. On an empty share it explains how the catalog starts. */
export function HomePage() {
  const share = useShare();
  const member = useSignedInMember();
  const summary = useDashboardSummary();
  const shareName = shareDisplayName(share);
  useDocumentTitle('Home');

  return (
    <div className="page">
      <div className="page-heading">
        <h1>{shareName}</h1>
        <ButtonLink to="/identify" icon={<ScanSearch />}>
          Identify a video
        </ButtonLink>
      </div>
      {/* Totals, announcements, and activity lists stay hidden until the first publication. */}
      {!summary.hasPublishedRecords && (
        <EmptyShareWelcome shareName={shareName} role={member.role} />
      )}
    </div>
  );
}

function EmptyShareWelcome({ shareName, role }: { shareName: string; role: Role }) {
  const contributor = hasRole(role, 'contributor');
  const administrator = hasRole(role, 'administrator');

  return (
    <EmptyState
      icon={<Film />}
      title={`Welcome to ${shareName}`}
      actions={
        contributor && (
          <>
            <ButtonLink to="/add/video" variant="primary" icon={<Plus />}>
              Add the first video
            </ButtonLink>
            <ButtonLink to="/add" variant="secondary">
              Add another record type
            </ButtonLink>
            {administrator && (
              <ButtonLink to="/admin/invitations" variant="secondary" icon={<UserPlus />}>
                Invite members
              </ButtonLink>
            )}
          </>
        )
      }
    >
      <p>Our community builds this catalog together.</p>
      {contributor ? (
        <p>Start with a title. You can add a file version later.</p>
      ) : (
        <>
          <p>
            No videos are published yet. As members add them, you can browse the catalog, identify
            your files, and confirm matches.
          </p>
          <p>
            Curious about contributing? Read <Link to="/help">Help &amp; community rules</Link>.
          </p>
        </>
      )}
    </EmptyState>
  );
}
