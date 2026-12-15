import { useCommunityStatistics, type CommunityTotals } from '../../api';
import './CommunityStatistics.css';

const TOTALS: readonly { key: keyof CommunityTotals; singular: string; plural: string }[] = [
  { key: 'videos', singular: 'video', plural: 'videos' },
  { key: 'versions', singular: 'file version', plural: 'file versions' },
  { key: 'hashes', singular: 'OSHash', plural: 'OSHashes' },
  { key: 'people', singular: 'person', plural: 'people' },
  { key: 'studios', singular: 'studio', plural: 'studios' },
  { key: 'categories', singular: 'category', plural: 'categories' },
  { key: 'genres', singular: 'genre', plural: 'genres' },
  { key: 'tags', singular: 'tag', plural: 'tags' },
  { key: 'sources', singular: 'source', plural: 'sources' },
  { key: 'members', singular: 'member', plural: 'members' },
];

/**
 * The compact community totals below the main tasks on the home page. They equal the published catalog: archived,
 * withheld, and unpublished records stay out. Until the first publication the summary stays hidden, and totals of
 * zero are left out. A failed load hides the summary too: the totals are secondary to the tasks above.
 */
export function CommunityStatistics() {
  const statistics = useCommunityStatistics();
  if (!statistics.data?.published) return null;
  const totals = statistics.data.totals;
  const shown = TOTALS.filter(({ key }) => totals[key] > 0);
  return (
    <section
      className="section community-statistics"
      aria-labelledby="community-statistics-heading"
    >
      <h2 id="community-statistics-heading">In this share</h2>
      <dl className="community-totals" data-testid="community-totals">
        {shown.map(({ key, singular, plural }) => {
          const value = totals[key];
          return (
            <div key={key} data-total={key}>
              <dt>{value === 1 ? singular : plural}</dt>
              <dd>{value.toLocaleString('en')}</dd>
            </div>
          );
        })}
      </dl>
    </section>
  );
}
