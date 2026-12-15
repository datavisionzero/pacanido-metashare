import { Link } from 'react-router';
import { FilePen, Film, Hourglass, ListChecks, Plus, ScanSearch, UserPlus } from 'lucide-react';
import { useHome, type HomeSummary, type HomeTotals, type Role } from '../../api';
import { hasRole } from '../../app/roles';
import {
  shareDisplayName,
  useDocumentTitle,
  useShare,
  useSignedInMember,
} from '../../app/useSession';
import { ButtonLink, EmptyState, LoadingState, ServiceFailureState } from '../../components';
import { formatCount } from '../../lib/format';
import { VideoTable } from '../browse/CatalogViews';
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

const TOTAL_LABELS: Record<keyof HomeTotals, [string, string]> = {
  videos: ['video', 'videos'],
  versions: ['file version', 'file versions'],
  people: ['person', 'people'],
  studios: ['studio', 'studios'],
  categories: ['category', 'categories'],
  genres: ['genre', 'genres'],
  tags: ['tag', 'tags'],
  sources: ['source', 'sources'],
  members: ['member', 'members'],
};

/** The community dashboard: personal tasks first, then recent videos and compact totals. */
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
        <PersonalTasks tasks={home.data.tasks} role={member.role} />
        {empty ? (
          <EmptyShareWelcome shareName={shareName} role={member.role} />
        ) : (
          <CatalogOverview summary={home.data} />
        )}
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

function CatalogOverview({ summary }: { summary: HomeSummary }) {
  const totals = [...CATALOG_TOTALS, 'members' as const].filter((key) => summary.totals[key] > 0);
  return (
    <>
      {summary.recentlyAdded.length > 0 && (
        <section className="section" aria-labelledby="recent-heading">
          <div className="section-heading">
            <h2 id="recent-heading">Recently added</h2>
            <Link to="/browse/videos">Browse all</Link>
          </div>
          <VideoTable videos={summary.recentlyAdded} from="/" caption="Recently added videos" />
        </section>
      )}
      <section className="section" aria-labelledby="totals-heading">
        <h2 id="totals-heading">In this share</h2>
        <dl className="home-totals">
          {totals.map((key) => {
            const [singular, plural] = TOTAL_LABELS[key];
            const value = summary.totals[key];
            return (
              <div key={key}>
                <dt>{value === 1 ? singular : plural}</dt>
                <dd>{value.toLocaleString('en')}</dd>
              </div>
            );
          })}
        </dl>
      </section>
    </>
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
