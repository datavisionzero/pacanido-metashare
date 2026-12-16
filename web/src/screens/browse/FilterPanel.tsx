import { useId, useState } from 'react';
import { Ban, Plus, X } from 'lucide-react';
import {
  useActiveProfile,
  useRecordSearch,
  type CatalogCollection,
  type FormFieldView,
  type RecordType,
} from '../../api';
import { IconButton } from '../../components';
import { useShare } from '../../app/useSession';
import { CREDIT_ROLES, roleLabel } from '../../lib/recordSchema';
import { creditRoleLabel, formFor, profileFieldLabel } from '../../lib/profileForms';
import {
  FACETS,
  MISSING_FIELDS,
  ARTWORK_WORD,
  RESOLUTIONS,
  listOf,
  withFilters,
  type FacetKey,
  type Filters,
} from './filters';
import { useRecordNames } from './useRecordNames';
import './FilterPanel.css';

interface FilterPanelProps {
  collection: CatalogCollection;
  filters: Filters;
  onChange: (filters: Filters) => void;
}

/**
 * Filters of a list. Common filters come first; the rest sit under More filters. Every change applies at once on the
 * server. Videos have the full set; other types offer missing metadata, artwork, and custom fields.
 */
export function FilterPanel({ collection, filters, onChange }: FilterPanelProps) {
  const share = useShare();
  const profile = useActiveProfile().data;
  const isVideos = collection === 'videos';
  const set = (changes: Record<string, string | string[] | null>) =>
    onChange(withFilters(filters, changes));
  const artworkWord = ARTWORK_WORD[collection];
  const type = FACET_TYPES[collection];
  const custom = customFields(formFor(profile, type)?.fields);
  const missing = MISSING_FIELDS[collection] ?? [];
  const advancedActive = Object.keys(filters).some(
    (key) =>
      ![
        'studio',
        'studioMode',
        'studioNot',
        'person',
        'personMode',
        'personNot',
        'personRole',
        'tag',
        'tagMode',
        'tagNot',
        'releasedFrom',
        'releasedTo',
      ].includes(key),
  );

  const more = (
    <>
      {isVideos &&
        FACETS.filter((facet) => !facet.common).map((facet) => (
          <FacetFilter key={facet.key} facet={facet.key} filters={filters} onChange={set} />
        ))}
      {isVideos && (
        <fieldset className="filter-group">
          <legend>Resolution</legend>
          <div className="filter-options">
            {RESOLUTIONS.map((resolution) => {
              const selected = listOf(filters.resolution);
              return (
                <label key={resolution.value} className="filter-check" title={resolution.hint}>
                  <input
                    type="checkbox"
                    checked={selected.includes(resolution.value)}
                    onChange={(event) =>
                      set({
                        resolution: event.target.checked
                          ? [...selected, resolution.value]
                          : selected.filter((value) => value !== resolution.value),
                      })
                    }
                  />
                  {resolution.label}
                </label>
              );
            })}
          </div>
        </fieldset>
      )}
      {isVideos && (
        <fieldset className="filter-group">
          <legend>Duration in minutes</legend>
          <div className="filter-range">
            <NumberInput
              label="Shortest"
              value={filters.durationMin}
              onChange={(value) => set({ durationMin: value })}
            />
            <span aria-hidden="true">–</span>
            <NumberInput
              label="Longest"
              value={filters.durationMax}
              onChange={(value) => set({ durationMax: value })}
            />
          </div>
        </fieldset>
      )}
      {isVideos && (
        <ChoiceFilter
          legend="File versions"
          value={filters.versions}
          options={[
            ['with', 'With a version'],
            ['without', 'Without an OSHash'],
          ]}
          onChange={(value) => set({ versions: value })}
        />
      )}
      {artworkWord && share.artworkEnabled && (
        <ChoiceFilter
          legend={capitalize(artworkWord)}
          value={filters.artwork}
          options={[
            ['with', `With a ${artworkWord}`],
            ['without', `Without a ${artworkWord}`],
          ]}
          onChange={(value) => set({ artwork: value })}
        />
      )}
      {missing.length > 0 && (
        <fieldset className="filter-group">
          <legend>Missing metadata</legend>
          <div className="filter-options">
            {missing.map(({ field, label }) => {
              const selected = listOf(filters.missing);
              return (
                <label key={field} className="filter-check">
                  <input
                    type="checkbox"
                    checked={selected.includes(field)}
                    onChange={(event) =>
                      set({
                        missing: event.target.checked
                          ? [...selected, field]
                          : selected.filter((value) => value !== field),
                      })
                    }
                  />
                  {label}
                </label>
              );
            })}
          </div>
        </fieldset>
      )}
      <fieldset className="filter-group">
        <legend>Completeness</legend>
        <label className="filter-check">
          <input
            type="checkbox"
            checked={filters.incomplete === 'true'}
            onChange={(event) => set({ incomplete: event.target.checked ? 'true' : null })}
          />
          Only incomplete records
        </label>
      </fieldset>
      {custom.map((field) => (
        <CustomFilter key={field.field} field={field} filters={filters} onChange={set} />
      ))}
    </>
  );

  return (
    <section className="filter-panel" aria-label="Filters">
      {isVideos && (
        <div className="filter-grid">
          {FACETS.filter((facet) => facet.common).map((facet) => (
            <FacetFilter key={facet.key} facet={facet.key} filters={filters} onChange={set} />
          ))}
          <fieldset className="filter-group">
            <legend>Release date</legend>
            <div className="filter-range">
              <label>
                <span className="visually-hidden">Released from</span>
                <input
                  type="date"
                  value={filters.releasedFrom ?? ''}
                  onChange={(event) => set({ releasedFrom: event.target.value })}
                />
              </label>
              <span aria-hidden="true">–</span>
              <label>
                <span className="visually-hidden">Released until</span>
                <input
                  type="date"
                  value={filters.releasedTo ?? ''}
                  onChange={(event) => set({ releasedTo: event.target.value })}
                />
              </label>
            </div>
          </fieldset>
        </div>
      )}
      <details className="filter-more" open={isVideos ? advancedActive || undefined : true}>
        <summary>More filters</summary>
        <div className="filter-grid">{more}</div>
      </details>
    </section>
  );
}

const FACET_TYPES: Record<CatalogCollection, RecordType> = {
  videos: 'video',
  people: 'person',
  studios: 'studio',
  categories: 'category',
  genres: 'genre',
  tags: 'tag',
  sources: 'source',
};

function capitalize(text: string): string {
  return text.charAt(0).toUpperCase() + text.slice(1);
}

function customFields(fields: readonly FormFieldView[] | undefined): FormFieldView[] {
  return (fields ?? []).filter((field) =>
    ['custom_boolean', 'custom_integer', 'custom_string'].includes(field.kind),
  );
}

function ChoiceFilter({
  legend,
  value,
  options,
  onChange,
}: {
  legend: string;
  value: string | undefined;
  options: readonly (readonly [string, string])[];
  onChange: (value: string | null) => void;
}) {
  const name = useId();
  return (
    <fieldset className="filter-group">
      <legend>{legend}</legend>
      <div className="filter-options">
        {[['', 'Any'] as const, ...options].map(([option, label]) => (
          <label key={option || 'any'} className="filter-check">
            <input
              type="radio"
              name={name}
              checked={(value ?? '') === option}
              onChange={() => onChange(option || null)}
            />
            {label}
          </label>
        ))}
      </div>
    </fieldset>
  );
}

function NumberInput({
  label,
  value,
  onChange,
}: {
  label: string;
  value: string | undefined;
  onChange: (value: string | null) => void;
}) {
  return (
    <label>
      <span className="visually-hidden">{label}</span>
      <input
        type="number"
        min={0}
        inputMode="numeric"
        placeholder={label}
        value={value ?? ''}
        onChange={(event) => onChange(event.target.value.replace(/\D/g, '') || null)}
      />
    </label>
  );
}

function CustomFilter({
  field,
  filters,
  onChange,
}: {
  field: FormFieldView;
  filters: Filters;
  onChange: (changes: Record<string, string | null>) => void;
}) {
  const key = `custom.${field.field}`;
  const label = profileFieldLabel(field);
  const value = filters[key];
  if (field.kind === 'custom_boolean') {
    return (
      <ChoiceFilter
        legend={label}
        value={value}
        options={[
          ['true', 'Yes'],
          ['false', 'No'],
        ]}
        onChange={(next) => onChange({ [key]: next })}
      />
    );
  }
  if (field.kind === 'custom_integer') {
    const [min = '', max = ''] = (value ?? '').split('..');
    const update = (nextMin: string | null, nextMax: string | null) =>
      onChange({ [key]: nextMin || nextMax ? `${nextMin ?? ''}..${nextMax ?? ''}` : null });
    return (
      <fieldset className="filter-group">
        <legend>{label}</legend>
        <div className="filter-range">
          <NumberInput label="From" value={min} onChange={(next) => update(next, max)} />
          <span aria-hidden="true">–</span>
          <NumberInput label="To" value={max} onChange={(next) => update(min, next)} />
        </div>
      </fieldset>
    );
  }
  return (
    <fieldset className="filter-group">
      <legend>{label}</legend>
      <label>
        <span className="visually-hidden">{label} contains</span>
        <input
          type="text"
          placeholder="Contains…"
          defaultValue={value ?? ''}
          onBlur={(event) => onChange({ [key]: event.target.value.trim() || null })}
          onKeyDown={(event) => {
            if (event.key === 'Enter')
              onChange({ [key]: event.currentTarget.value.trim() || null });
          }}
        />
      </label>
    </fieldset>
  );
}

function FacetFilter({
  facet,
  filters,
  onChange,
}: {
  facet: FacetKey;
  filters: Filters;
  onChange: (changes: Record<string, string | string[] | null>) => void;
}) {
  const spec = FACETS.find((candidate) => candidate.key === facet) ?? FACETS[0];
  const profile = useActiveProfile().data;
  const included = listOf(filters[facet]);
  const excluded = listOf(filters[`${facet}Not`]);
  const nameOf = useRecordNames([...included, ...excluded]);
  const [text, setText] = useState('');
  const search = useRecordSearch(spec.type, text);
  const inputId = useId();
  const listId = useId();
  const candidates = (search.data?.items ?? []).filter(
    (item) => !included.includes(item.id) && !excluded.includes(item.id),
  );
  const singular = spec.singular;
  const add = (id: string, exclude: boolean) => {
    onChange(exclude ? { [`${facet}Not`]: [...excluded, id] } : { [facet]: [...included, id] });
    setText('');
  };

  return (
    <fieldset className="filter-group filter-facet">
      <legend>{spec.label}</legend>
      {included.length > 1 && (
        <div className="filter-mode" role="group" aria-label={`Match ${spec.label.toLowerCase()}`}>
          {(['any', 'all'] as const).map((mode) => (
            <button
              key={mode}
              type="button"
              aria-pressed={(filters[`${facet}Mode`] ?? 'any') === mode}
              onClick={() => onChange({ [`${facet}Mode`]: mode === 'all' ? 'all' : null })}
            >
              {mode === 'any' ? 'Any' : 'All'}
            </button>
          ))}
        </div>
      )}
      {(included.length > 0 || excluded.length > 0) && (
        <ul className="filter-values">
          {included.map((id) => (
            <ValueChip
              key={id}
              label={nameOf(id)}
              onRemove={() => onChange({ [facet]: included.filter((value) => value !== id) })}
            />
          ))}
          {excluded.map((id) => (
            <ValueChip
              key={id}
              excluded
              label={nameOf(id)}
              onRemove={() =>
                onChange({ [`${facet}Not`]: excluded.filter((value) => value !== id) })
              }
            />
          ))}
        </ul>
      )}
      <div className="filter-search">
        <label htmlFor={inputId} className="visually-hidden">
          Find {spec.label.toLowerCase()} to filter by
        </label>
        <input
          id={inputId}
          type="search"
          value={text}
          autoComplete="off"
          placeholder={`Add a ${singular}…`}
          aria-controls={listId}
          onChange={(event) => setText(event.target.value)}
        />
        {text.trim() && (
          <ul
            className="filter-candidates"
            id={listId}
            aria-label={`Matching ${spec.label.toLowerCase()}`}
          >
            {candidates.length === 0 && (
              <li className="filter-candidate-empty">
                {search.isFetching ? 'Searching…' : `No ${spec.label.toLowerCase()} match`}
              </li>
            )}
            {candidates.map((item) => (
              <li key={item.id} className="filter-candidate">
                <button
                  type="button"
                  className="filter-candidate-add"
                  onClick={() => add(item.id, false)}
                >
                  <Plus aria-hidden="true" />
                  <span>
                    {item.name}
                    {item.matchedName && <span className="text-meta"> · {item.matchedName}</span>}
                  </span>
                </button>
                <IconButton
                  size="small"
                  label={`Exclude ${item.name}`}
                  icon={<Ban />}
                  onClick={() => add(item.id, true)}
                />
              </li>
            ))}
          </ul>
        )}
      </div>
      {facet === 'category' && (included.length > 0 || excluded.length > 0) && (
        <label className="filter-children">
          <input
            type="checkbox"
            checked={filters.categoryChildren === 'true'}
            onChange={(event) =>
              onChange({ categoryChildren: event.target.checked ? 'true' : null })
            }
          />
          <span>Include child categories</span>
        </label>
      )}
      {facet === 'person' && (included.length > 0 || excluded.length > 0) && (
        <label className="filter-children">
          <input
            type="checkbox"
            checked={filters.personStudios === 'true'}
            onChange={(event) =>
              onChange(
                event.target.checked
                  ? { personStudios: 'true', personRole: null }
                  : { personStudios: null },
              )
            }
          />
          <span>Include studios the person owns</span>
        </label>
      )}
      {facet === 'person' && included.length > 0 && (
        <label className="filter-role">
          <span>Credit role</span>
          <select
            value={filters.personRole ?? ''}
            onChange={(event) =>
              // A studio link has no credit role, so choosing a role ends the owned-studios option.
              onChange(
                event.target.value
                  ? { personRole: event.target.value, personStudios: null }
                  : { personRole: null },
              )
            }
          >
            <option value="">Any role</option>
            {CREDIT_ROLES.map((role) => (
              <option key={role} value={role}>
                {creditRoleLabel(profile, role, roleLabel(role))}
              </option>
            ))}
          </select>
        </label>
      )}
    </fieldset>
  );
}

function ValueChip({
  label,
  excluded = false,
  onRemove,
}: {
  label: string;
  excluded?: boolean;
  onRemove: () => void;
}) {
  return (
    <li className={excluded ? 'filter-chip filter-chip-excluded' : 'filter-chip'}>
      {excluded && <span className="filter-chip-prefix">Not</span>}
      <span>{label}</span>
      <button
        type="button"
        aria-label={`Remove ${excluded ? 'exclusion of ' : ''}${label}`}
        onClick={onRemove}
      >
        <X aria-hidden="true" />
      </button>
    </li>
  );
}
