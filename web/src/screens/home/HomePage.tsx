import { Link } from 'react-router';
import {
  FilePen,
  Film,
  Hourglass,
  ListChecks,
  MessageSquareWarning,
  Plus,
  ScanSearch,
  UserPlus,
} from 'lucide-react';
import {
  useHome,
  useSubmissions,
  type HomeSummary,
  type HomeTotals,
  type Role,
  type Submission,
} from '../../api';
import { hasRole } from '../../app/roles';
import {
  shareDisplayName,
  useDocumentTitle,
  useShare,
  useSignedInMember,
} from '../../app/useSession';
import { ButtonLink, EmptyState, LoadingState, ServiceFailureState } from '../../components';
import { formatCount, formatDateTime, formatRelative } from '../../lib/format';
import { submissionPath } from '../../lib/records';
import { VideoTable } from '../browse/CatalogViews';
import { awaitingCorrections } from '../review/reviewState';
import { CommunityStatistics } from './CommunityStatistics';
import { HomeCommunity } from '../community/HomeCommunity';
import './HomePage.css';

const CATALOG_TOTALS: readonly (keyof HomeTotals)[] = [
  'videos',
  'versions',
  'people',
  'studios',
  'categories',
  'genres',
  'tags',
  'sources',
];

/**
 * The community dashboard. Order: the Identify shortcut beside the heading (global search is in
 * the header), requested corrections with their deadlines, other personal tasks, the empty-share
 * welcome or recent activity, and the community statistics last.
 */
export function HomePage() {
  const share = useShare();
  const member = useSignedInMember();
  const home = useHome();
  const shareName = shareDisplayName(share);
  useDocumentTitle('Home');

  let content;
  if (home.isPending) {
    content = <LoadingState label="Loading the dashboard" rows={4} />;
  } else if (home.isError) {
    content = (
      <ServiceFailureState
        compact
        error={home.error}
        onRetry={() => void home.refetch()}
        retrying={home.isFetching}
      />
    );
  } else {
    const empty = CATALOG_TOTALS.every((key) => home.data.totals[key] === 0);
    content = (
      <>
        <CorrectionRequests role={member.role} />
        <PersonalTasks tasks={home.data.tasks} role={member.role} />
        {empty ? (
          <EmptyShareWelcome shareName={shareName} role={member.role} />
        ) : (
          <RecentActivity summary={home.data} />
        )}
        <CommunityStatistics />
      </>
    );
  }

  return (
    <div className="page">
      <div className="page-heading">
        <h1>{shareName}</h1>
        <ButtonLink to="/identify" icon={<ScanSearch />}>
          Identify a video
        </ButtonLink>
      </div>
      <HomeCommunity />
      {content}
    </div>
  );
}

/** Submissions a reviewer returned for corrections: the reason, the deadline, and Continue editing. */
function CorrectionRequests({ role }: { role: Role }) {
  const contributor = hasRole(role, 'contributor');
  const submissions = useSubmissions(contributor);
  const requests = (submissions.data?.items ?? [])
    .filter((item) => awaitingCorrections(item))
    .sort((a, b) => (a.correctionCloseAt ?? '').localeCompare(b.correctionCloseAt ?? ''));
  if (!contributor || requests.length === 0) return null;
  return (
    <section className="home-corrections" aria-labelledby="corrections-heading">
      <h2 id="corrections-heading">
        <MessageSquareWarning aria-hidden="true" />
        Changes requested
      </h2>
      <ul aria-labelledby="corrections-heading">
        {requests.map((submission) => (
          <CorrectionRequest key={submission.id} submission={submission} />
        ))}
      </ul>
    </section>
  );
}

function CorrectionRequest({ submission }: { submission: Submission }) {
  const titles = submission.records.map((record) => record.title).join(', ');
  const deadline = submission.correctionCloseAt;
  return (
    <li className="home-correction">
      <div className="home-correction-body">
        <strong>{titles || 'Your submission'}</strong>
        {submission.changesRequestedReason && (
          <p className="home-correction-reason">
            <span className="text-meta">Reason: </span>
            {submission.changesRequestedReason}
          </p>
        )}
        {deadline && (
          <p className="text-meta">
            Due {formatRelative(deadline)} ·{' '}
            <time dateTime={deadline}>{formatDateTime(deadline)}</time>
          </p>
        )}
      </div>
      <div className="home-correction-actions">
        <ButtonLink to={`${submissionPath(submission.id)}/revise`} variant="primary" size="small">
          Continue editing
        </ButtonLink>
        <ButtonLink to={submissionPath(submission.id)} variant="quiet" size="small">
          Feedback
        </ButtonLink>
      </div>
    </li>
  );
}

function PersonalTasks({ tasks, role }: { tasks: HomeSummary['tasks']; role: Role }) {
  const items = [];
  if (hasRole(role, 'moderator') && tasks.pendingReview) {
    items.push(
      <li key="review">
        <ListChecks aria-hidden="true" />
        <Link to="/review/submissions">
          {formatCount(tasks.pendingReview, 'submission')} to review
        </Link>
      </li>,
    );
  }
  if (tasks.ownDrafts > 0) {
    items.push(
      <li key="drafts">
        <FilePen aria-hidden="true" />
        <Link to="/contributions">
          {tasks.ownDrafts === 1 ? '1 draft' : `${tasks.ownDrafts.toLocaleString('en')} drafts`} to
          finish
        </Link>
      </li>,
    );
  }
  if (tasks.ownPending > 0) {
    items.push(
      <li key="pending">
        <Hourglass aria-hidden="true" />
        <Link to="/contributions?tab=pending">
          {formatCount(tasks.ownPending, 'submission')} awaiting review
        </Link>
      </li>,
    );
  }
  if (items.length === 0) return null;
  return (
    <section className="home-tasks" aria-labelledby="tasks-heading">
      <h2 id="tasks-heading">Your tasks</h2>
      <ul>{items}</ul>
    </section>
  );
}

function RecentActivity({ summary }: { summary: HomeSummary }) {
  if (summary.recentlyAdded.length === 0) return null;
  return (
    <section className="section" aria-labelledby="recent-heading">
      <div className="section-heading">
        <h2 id="recent-heading">Recently added</h2>
        <Link to="/browse/videos">Browse all</Link>
      </div>
      <VideoTable videos={summary.recentlyAdded} from="/" caption="Recently added videos" />
    </section>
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
              Add another record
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
        <p>
          Start with a title. You can add a file version later. People, studios, and other records
          can come first too.
        </p>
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
