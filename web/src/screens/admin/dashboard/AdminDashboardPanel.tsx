import { Link, useSearchParams } from 'react-router';
import {
  AlertTriangle,
  CheckCircle2,
  CircleOff,
  Database,
  ListChecks,
  ScanSearch,
  XCircle,
  type LucideIcon,
} from 'lucide-react';
import { useAdminDashboard, type AdminDashboard, type DashboardHealthItem } from '../../../api';
import { LoadingState, ServiceFailureState, Table, type Column } from '../../../components';
import {
  formatCalendarDate,
  formatDateTime,
  formatFileSize,
  formatRelative,
} from '../../../lib/format';
import { INDEX_USAGE } from '../../account/apiDocs';
import { TrendChart } from './TrendChart';
import {
  RANGES,
  dayHitRate,
  formatNumber,
  formatRate,
  parseRange,
  rangeNote,
} from './dashboardFormat';
import './AdminDashboard.css';

const HEALTH_LABELS: Record<string, string> = {
  object_storage: 'Image storage',
  email: 'Email delivery',
  background_tasks: 'Background tasks',
};

const HEALTH_ICONS: Record<DashboardHealthItem['state'], LucideIcon> = {
  ok: CheckCircle2,
  attention: AlertTriangle,
  failing: XCircle,
  off: CircleOff,
};

const HEALTH_STATE_LABELS: Record<DashboardHealthItem['state'], string> = {
  ok: 'OK',
  attention: 'Needs attention',
  failing: 'Failing',
  off: 'Off',
};

/** The administration dashboard: health first, then backlog and usage, then the charts for 7, 30, or 365 days. */
export function AdminDashboardPanel() {
  const [params, setParams] = useSearchParams();
  const range = parseRange(params.get('range'));
  const dashboard = useAdminDashboard(range);

  const selectRange = (next: number) => {
    const updated = new URLSearchParams(params);
    if (next === 30) updated.delete('range');
    else updated.set('range', String(next));
    setParams(updated, { replace: true });
  };

  return (
    <section className="dashboard" aria-labelledby="dashboard-heading">
      <div className="dashboard-toolbar">
        <h2 id="dashboard-heading">Dashboard</h2>
        <div className="range-switch" role="group" aria-label="Time range">
          {RANGES.map((option) => (
            <button
              key={option}
              type="button"
              className="range-switch-option"
              aria-pressed={option === range}
              onClick={() => selectRange(option)}
            >
              {option} days
            </button>
          ))}
        </div>
      </div>
      {dashboard.isPending ? (
        <LoadingState label="Loading the dashboard" rows={6} />
      ) : dashboard.isError ? (
        <ServiceFailureState
          compact
          error={dashboard.error}
          onRetry={() => void dashboard.refetch()}
          retrying={dashboard.isFetching}
        />
      ) : (
        <DashboardContent dashboard={dashboard.data} />
      )}
    </section>
  );
}

function DashboardContent({ dashboard }: { dashboard: AdminDashboard }) {
  const days = dashboard.days.map((d) => d.day);
  const note = rangeNote(dashboard);
  const { api, backlog, storage, catalog, backup } = dashboard;
  const latestActive = dashboard.days[dashboard.days.length - 1]?.activeMembers ?? 0;

  return (
    <>
      <ul className="dashboard-health" aria-label="System health">
        {dashboard.health.map((item) => {
          const Icon = HEALTH_ICONS[item.state];
          return (
            <li key={item.key} className={`health-item health-${item.state}`}>
              <Icon aria-hidden="true" />
              <div className="health-text">
                <span className="health-title">
                  {HEALTH_LABELS[item.key] ?? item.key}
                  <span className="health-state"> · {HEALTH_STATE_LABELS[item.state]}</span>
                </span>
                <span className="text-meta">{item.summary}</span>
              </div>
              {item.state !== 'ok' && (
                <Link className="health-link" to={item.link}>
                  {item.state === 'off' ? 'Set up' : 'Review'}
                </Link>
              )}
            </li>
          );
        })}
      </ul>

      <div className="dashboard-tiles">
        <section className="dashboard-tile" aria-labelledby="backlog-heading">
          <h3 id="backlog-heading">
            <ListChecks aria-hidden="true" /> Moderation backlog
          </h3>
          <dl className="tile-figures">
            <BacklogFigure
              to="/review/submissions"
              label="Submissions"
              value={backlog.submissions}
            />
            <BacklogFigure
              to="/review/content-reports"
              label="Content reports"
              value={backlog.contentReports}
            />
            <BacklogFigure
              to="/review/hash-reports"
              label="Hash reports"
              value={backlog.matchReports}
            />
          </dl>
        </section>
        <section className="dashboard-tile" aria-labelledby="lookups-heading">
          <h3 id="lookups-heading">
            <ScanSearch aria-hidden="true" /> Lookups {note}
          </h3>
          <p className="tile-hero">{formatRate(api.hitRate)}</p>
          <p className="text-meta">
            Hit rate: {api.matches.toLocaleString('en')} matches of{' '}
            {(api.matches + api.misses).toLocaleString('en')} answered checks.{' '}
            {api.failedChecks > 0 &&
              `${api.failedChecks.toLocaleString('en')} failed checks are not counted. `}
            {api.hashChecks.toLocaleString('en')} OSHashes checked in{' '}
            {api.requests.toLocaleString('en')} API {api.requests === 1 ? 'request' : 'requests'}.
          </p>
          {api.hashIndexAvailable && <p className="text-meta">{INDEX_USAGE}</p>}
        </section>
        <section className="dashboard-tile" aria-labelledby="storage-heading">
          <h3 id="storage-heading">
            <Database aria-hidden="true" /> Storage
          </h3>
          <dl className="tile-figures">
            <div>
              <dt>Database</dt>
              <dd>{formatFileSize(storage.databaseBytes)}</dd>
            </div>
            <div>
              <dt>
                <Link to="/admin/storage">Images</Link>
              </dt>
              <dd>
                {formatFileSize(storage.imageBytes)}
                <span className="text-meta">
                  {' '}
                  · {storage.imageFiles.toLocaleString('en')} files
                </span>
              </dd>
            </div>
            <div>
              <dt>Last backup</dt>
              <dd>
                <LastBackup backup={backup} />
              </dd>
            </div>
          </dl>
        </section>
      </div>

      <div className="dashboard-charts">
        <TrendChart
          title="Published videos"
          headline={catalog.current.videos.toLocaleString('en')}
          headlineNote={
            catalog.videosAtStart !== null && catalog.videosAtStart !== undefined
              ? `${signed(catalog.current.videos - catalog.videosAtStart)} ${note}`
              : 'now'
          }
          days={days}
          values={dashboard.days.map((d) => d.videos ?? null)}
          format={formatNumber}
          kind="line"
        />
        <TrendChart
          title="Registrations"
          headline={catalog.registrations.toLocaleString('en')}
          headlineNote={note}
          days={days}
          values={dashboard.days.map((d) => d.registrations)}
          format={formatNumber}
          kind="bar"
        />
        <TrendChart
          title="Active members per day"
          headline={latestActive.toLocaleString('en')}
          headlineNote={`today · peak ${catalog.peakActiveMembers.toLocaleString('en')}`}
          days={days}
          values={dashboard.days.map((d) => d.activeMembers)}
          format={formatNumber}
          kind="bar"
        />
        <TrendChart
          title="API requests per day"
          headline={api.requests.toLocaleString('en')}
          headlineNote={note}
          days={days}
          values={dashboard.days.map((d) => d.apiRequests)}
          format={formatNumber}
          kind="bar"
        />
        <TrendChart
          title="OSHashes checked per day"
          headline={api.hashChecks.toLocaleString('en')}
          headlineNote={note}
          days={days}
          values={dashboard.days.map((d) => d.hashChecks)}
          format={formatNumber}
          kind="bar"
        />
        <TrendChart
          title="Hit rate per day"
          headline={formatRate(api.hitRate)}
          headlineNote={note}
          days={days}
          values={dashboard.days.map(dayHitRate)}
          format={formatRate}
          kind="line"
          max={1}
        />
      </div>

      <details className="dashboard-table">
        <summary>Show the numbers as a table</summary>
        <DailyTable dashboard={dashboard} />
      </details>

      <section className="dashboard-tasks" id="tasks" aria-labelledby="tasks-heading">
        <h3 id="tasks-heading">Background tasks</h3>
        <p className="text-meta">
          {dashboard.tasks.pending.toLocaleString('en')} scheduled ·{' '}
          {dashboard.tasks.overdue.toLocaleString('en')} overdue ·{' '}
          {dashboard.tasks.retrying.toLocaleString('en')} retrying
          {dashboard.tasks.lastCompletedAt &&
            ` · last finished ${formatDateTime(dashboard.tasks.lastCompletedAt)}`}
        </p>
        {dashboard.tasks.failures.length > 0 && (
          <ul className="task-failures">
            {dashboard.tasks.failures.map((failure) => (
              <li key={failure.kind}>
                <code>{failure.kind}</code>: {failure.count.toLocaleString('en')} waiting for a
                retry after {failure.maxAttempts.toLocaleString('en')} attempts
                {failure.lastError ? ` (${failure.lastError})` : ''}. The server log has the
                details.
              </li>
            ))}
          </ul>
        )}
      </section>
    </>
  );
}

function BacklogFigure({ to, label, value }: { to: string; label: string; value: number }) {
  return (
    <div>
      <dt>
        <Link to={to}>{label}</Link>
      </dt>
      <dd>{value.toLocaleString('en')}</dd>
    </div>
  );
}

function signed(value: number): string {
  return value > 0 ? `+${value.toLocaleString('en')}` : value.toLocaleString('en');
}

function DailyTable({ dashboard }: { dashboard: AdminDashboard }) {
  const rows = [...dashboard.days].reverse();
  const columns: Column<(typeof rows)[number]>[] = [
    { key: 'day', header: 'Day (UTC)', rowHeader: true, render: (d) => formatCalendarDate(d.day) },
    {
      key: 'videos',
      header: 'Videos',
      align: 'end',
      render: (d) =>
        d.videos === null || d.videos === undefined ? '—' : d.videos.toLocaleString('en'),
    },
    {
      key: 'registrations',
      header: 'Registrations',
      align: 'end',
      render: (d) => d.registrations.toLocaleString('en'),
    },
    {
      key: 'active',
      header: 'Active members',
      align: 'end',
      render: (d) => d.activeMembers.toLocaleString('en'),
    },
    {
      key: 'requests',
      header: 'API requests',
      align: 'end',
      render: (d) => d.apiRequests.toLocaleString('en'),
    },
    {
      key: 'checks',
      header: 'OSHashes checked',
      align: 'end',
      render: (d) => d.hashChecks.toLocaleString('en'),
    },
    {
      key: 'matches',
      header: 'Matches',
      align: 'end',
      render: (d) => d.matches.toLocaleString('en'),
    },
    { key: 'misses', header: 'Misses', align: 'end', render: (d) => d.misses.toLocaleString('en') },
    { key: 'rate', header: 'Hit rate', align: 'end', render: (d) => formatRate(dayHitRate(d)) },
  ];
  return <Table caption="Daily statistics" columns={columns} rows={rows} rowKey={(d) => d.day} />;
}

/**
 * The age of the last backup that `backup create` recorded (decision record 0034 #3). Metashare
 * schedules no backups, so there is no warning threshold.
 */
function LastBackup({ backup }: { backup: AdminDashboard['backup'] }) {
  if (!backup.lastBackupAt) return <>Never backed up</>;
  return (
    <>
      <time dateTime={backup.lastBackupAt} title={formatDateTime(backup.lastBackupAt)}>
        {formatRelative(backup.lastBackupAt)}
      </time>
      <span className="text-meta">
        {' '}
        · {formatDateTime(backup.lastBackupAt)}
        {backup.restored && ' · the restored backup'}
      </span>
    </>
  );
}
