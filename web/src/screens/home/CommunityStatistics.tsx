import { useHome, type HomeTotals } from '../../api';

// The community statistics panel on Home, mounted below the personal tasks and the activity lists.
// This is the mount point the dashboard strand replaces with the full community totals panel; Home
// renders <CommunityStatistics /> without props, so the body can change freely. Until then it shows
// the compact published totals from the home summary.

const ORDER: readonly (keyof HomeTotals)[] = [
  'videos',
  'versions',
  'people',
  'studios',
  'categories',
  'genres',
  'tags',
  'sources',
  'members',
];

const LABELS: Record<keyof HomeTotals, [string, string]> = {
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

/** Compact community totals. Hidden until the first publication, and zero values are left out. */
export function CommunityStatistics() {
  const home = useHome();
  if (!home.data) return null;
  const { totals } = home.data;
  const catalogEmpty = ORDER.every((key) => key === 'members' || totals[key] === 0);
  if (catalogEmpty) return null;
  const shown = ORDER.filter((key) => totals[key] > 0);
  return (
    <section className="section" aria-labelledby="totals-heading">
      <h2 id="totals-heading">In this share</h2>
      <dl className="home-totals">
        {shown.map((key) => {
          const [singular, plural] = LABELS[key];
          const value = totals[key];
          return (
            <div key={key}>
              <dt>{value === 1 ? singular : plural}</dt>
              <dd>{value.toLocaleString('en')}</dd>
            </div>
          );
        })}
      </dl>
    </section>
  );
}
