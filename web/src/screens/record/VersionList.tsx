import type { FileVersion } from '../../api';
import { Badge, CopyValue } from '../../components';
import { formatCount, formatDate } from '../../lib/format';
import { technicalDetails } from '../../lib/records';

/** The published file versions of a video, each with its OSHash and match information. */
export function VersionList({ versions }: { versions: readonly FileVersion[] }) {
  return (
    <ul className="version-list">
      {versions.map((version, index) => (
        <li key={version.id} className="version">
          <VersionSummary version={version} fallbackLabel={`Version ${index + 1}`} />
        </li>
      ))}
    </ul>
  );
}

export function VersionSummary({
  version,
  fallbackLabel = 'Version',
}: {
  version: FileVersion;
  fallbackLabel?: string;
}) {
  const details = technicalDetails(version);
  return (
    <div className="version-body">
      <div className="version-title">
        <strong>{version.label?.trim() || fallbackLabel}</strong>
        <Badge tone={version.confidence === 'exact' ? 'success' : 'warning'}>
          {version.confidence === 'exact' ? 'Exact' : 'Probable'}
        </Badge>
        <span className="text-meta">{formatCount(version.confirmations, 'confirmation')}</span>
      </div>
      <div className="version-hash">
        <span className="text-meta">OSHash</span>
        <CopyValue value={version.oshash} label="OSHash" />
      </div>
      <p className="text-meta">
        {details.length > 0 && <span>{details.join(' · ')} · </span>}
        Added {formatDate(version.addedAt)}
      </p>
    </div>
  );
}
