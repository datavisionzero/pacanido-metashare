import { X } from 'lucide-react';
import { useActiveProfile, type CatalogCollection, type RecordType } from '../../api';
import { Button } from '../../components';
import { formatCalendarDate } from '../../lib/format';
import { creditRoleLabel, formFor, profileFieldLabel } from '../../lib/profileForms';
import { roleLabel } from '../../lib/recordSchema';
import { useRecordNames } from './useRecordNames';
import {
  ARTWORK_WORD,
  FACETS,
  MISSING_FIELDS,
  RESOLUTIONS,
  hasFilters,
  listOf,
  withFilters,
  type Filters,
} from './filters';

interface Condition {
  key: string;
  label: string;
  /** The parameters the condition removes. */
  remove: Record<string, null>;
}

const TYPES: Record<CatalogCollection, RecordType> = {
  videos: 'video',
  people: 'person',
  studios: 'studio',
  categories: 'category',
  genres: 'genre',
  tags: 'tag',
  sources: 'source',
};

/**
 * Every active filter in plain words above the results, such as "Any of these studios: Amberline, Bluecrest" or
 * "Exclude these tags: Trailer". Each condition can be removed on its own; Clear filters keeps the search text.
 */
export function ActiveFilters({
  collection,
  filters,
  onChange,
}: {
  collection: CatalogCollection;
  filters: Filters;
  onChange: (filters: Filters) => void;
}) {
  const profile = useActiveProfile().data;
  const ids = FACETS.flatMap((facet) => [
    ...listOf(filters[facet.key]),
    ...listOf(filters[`${facet.key}Not`]),
  ]);
  const nameOf = useRecordNames(ids);
  if (!hasFilters(filters)) return null;

  const conditions: Condition[] = [];
  for (const facet of FACETS) {
    const children =
      facet.key === 'category' && filters.categoryChildren === 'true'
        ? ' (with child categories)'
        : facet.key === 'person' && filters.personStudios === 'true'
          ? ' (with owned studios)'
          : '';
    const included = listOf(filters[facet.key]);
    const excluded = listOf(filters[`${facet.key}Not`]);
    if (included.length > 0) {
      const all = filters[`${facet.key}Mode`] === 'all';
      const role =
        facet.key === 'person' &&
        (filters.personRole === 'Actor' || filters.personRole === 'Director')
          ? ` as ${creditRoleLabel(profile, filters.personRole, roleLabel(filters.personRole))}`
          : '';
      const head =
        included.length === 1
          ? facet.singular.charAt(0).toUpperCase() + facet.singular.slice(1)
          : `${all ? 'All' : 'Any'} of ${facet.plural}`;
      conditions.push({
        key: facet.key,
        label: `${head}${role}${children}: ${included.map(nameOf).join(', ')}`,
        remove: {
          [facet.key]: null,
          [`${facet.key}Mode`]: null,
          ...(facet.key === 'person' ? { personRole: null } : {}),
        },
      });
    }
    if (excluded.length > 0) {
      conditions.push({
        key: `${facet.key}Not`,
        label: `Exclude ${excluded.length === 1 ? `this ${facet.singular}` : facet.plural}${children}: ${excluded.map(nameOf).join(', ')}`,
        remove: { [`${facet.key}Not`]: null },
      });
    }
  }
  if (filters.releasedFrom || filters.releasedTo) {
    const from = filters.releasedFrom ? formatCalendarDate(filters.releasedFrom) : null;
    const to = filters.releasedTo ? formatCalendarDate(filters.releasedTo) : null;
    conditions.push({
      key: 'released',
      label:
        from && to
          ? `Released ${from} to ${to}`
          : from
            ? `Released on or after ${from}`
            : `Released on or before ${to}`,
      remove: { releasedFrom: null, releasedTo: null },
    });
  }
  if (filters.resolution) {
    const labels = listOf(filters.resolution).map(
      (value) => RESOLUTIONS.find((resolution) => resolution.value === value)?.label ?? value,
    );
    conditions.push({
      key: 'resolution',
      label: `Resolution: ${labels.join(' or ')}`,
      remove: { resolution: null },
    });
  }
  if (filters.durationMin || filters.durationMax) {
    const { durationMin: min, durationMax: max } = filters;
    conditions.push({
      key: 'duration',
      label:
        min && max
          ? `${min} to ${max} minutes`
          : min
            ? `At least ${min} minutes`
            : `At most ${max} minutes`,
      remove: { durationMin: null, durationMax: null },
    });
  }
  if (filters.versions) {
    conditions.push({
      key: 'versions',
      label: filters.versions === 'with' ? 'With a file version' : 'Without an OSHash',
      remove: { versions: null },
    });
  }
  if (filters.artwork) {
    const word = ARTWORK_WORD[collection] ?? 'image';
    conditions.push({
      key: 'artwork',
      label: filters.artwork === 'with' ? `With a ${word}` : `Without a ${word}`,
      remove: { artwork: null },
    });
  }
  if (filters.missing) {
    const labels = listOf(filters.missing).map(
      (field) =>
        MISSING_FIELDS[collection]?.find((option) => option.field === field)?.label ?? field,
    );
    conditions.push({
      key: 'missing',
      label: `Missing: ${labels.join(', ')}`,
      remove: { missing: null },
    });
  }
  if (filters.incomplete === 'true') {
    conditions.push({
      key: 'incomplete',
      label: 'Incomplete records',
      remove: { incomplete: null },
    });
  }
  const form = formFor(profile, TYPES[collection]);
  for (const [key, value] of Object.entries(filters)) {
    if (!key.startsWith('custom.')) continue;
    const field = form?.fields.find((candidate) => candidate.field === key.slice('custom.'.length));
    const label = field ? profileFieldLabel(field) : key.slice('custom.'.length);
    let text = `contains “${value}”`;
    if (field?.kind === 'custom_boolean') text = value === 'true' ? 'Yes' : 'No';
    if (field?.kind === 'custom_integer') {
      const [min, max] = value.split('..');
      text =
        min && max
          ? min === max
            ? min
            : `${min} to ${max}`
          : min
            ? `at least ${min}`
            : `at most ${max}`;
    }
    conditions.push({ key, label: `${label}: ${text}`, remove: { [key]: null } });
  }

  return (
    <div className="active-filters" aria-label="Active filters" role="group">
      <ul>
        {conditions.map((condition) => (
          <li key={condition.key} className="active-filter">
            <span>{condition.label}</span>
            <button
              type="button"
              aria-label={`Remove filter: ${condition.label}`}
              title="Remove this filter"
              onClick={() => onChange(withFilters(filters, condition.remove))}
            >
              <X aria-hidden="true" />
            </button>
          </li>
        ))}
      </ul>
      <Button size="small" variant="quiet" onClick={() => onChange({})}>
        Clear filters
      </Button>
    </div>
  );
}
