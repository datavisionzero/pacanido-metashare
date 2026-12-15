import type { ReactNode } from 'react';
import { ExternalLink } from 'lucide-react';
import { useActiveProfile, type RecordView } from '../../api';
import { CopyValue } from '../../components';
import {
  describeProfileValue,
  formFor,
  profileFieldLabel,
  profileFieldsOf,
} from '../../lib/profileForms';

/** A link to another website, opened in a new tab and never fetched by Metashare. */
export function OutboundLink({ href }: { href: string }) {
  return (
    <a href={href} target="_blank" rel="noopener noreferrer nofollow" className="record-url">
      {href}
      <ExternalLink aria-hidden="true" className="inline-icon" />
    </a>
  );
}

/**
 * The fields the active profile defines, as stored on the record: external IDs labeled with their source system and
 * a copy action, coded values by meaning with a note for deprecated codes, and custom values. Empty fields are left
 * out. Used under More details on every record page.
 */
export function ProfileDetailList({ record }: { record: RecordView }) {
  const profile = useActiveProfile().data;
  const rows = profileFieldsOf(formFor(profile, record.type)).flatMap((field) => {
    const raw: unknown = record.document[field.field];
    const text = describeProfileValue(field, raw);
    if (text === null) return [];
    const label = profileFieldLabel(field);
    const value: ReactNode =
      field.kind === 'external_id' && typeof raw === 'string' ? (
        <span className="external-id">
          <CopyValue value={raw} label={label} />
          {field.system && <span className="text-meta">{field.system}</span>}
        </span>
      ) : (
        text
      );
    return [{ term: label, value, key: field.field }];
  });
  if (rows.length === 0) return null;
  return (
    <dl className="detail-list" aria-label="Profile fields">
      {rows.map((row) => (
        <div key={row.key}>
          <dt>{row.term}</dt>
          <dd>{row.value}</dd>
        </div>
      ))}
    </dl>
  );
}
