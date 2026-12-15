import { CheckCheck, Flag, MoreHorizontal, Trash2 } from 'lucide-react';
import type { FileVersion } from '../../api';
import { Badge, Button, CopyValue, Menu } from '../../components';
import { formatCount, formatDate } from '../../lib/format';
import { technicalDetails } from '../../lib/records';

export interface VersionActions {
  onConfirm: (version: FileVersion) => void;
  onReport: (version: FileVersion) => void;
  /** Direct removal with a reason, for Moderators and Administrators. */
  onRemove?: (version: FileVersion) => void;
}

/**
 * The published file versions of a video, each with its OSHash and match information. With `actions` each row offers
 * Confirm match beside the version and Report incorrect match in its overflow menu.
 */
export function VersionList({
  versions,
  actions,
}: {
  versions: readonly FileVersion[];
  actions?: VersionActions;
}) {
  return (
    <ul className="version-list">
      {versions.map((version, index) => {
        const name = version.label?.trim() || `Version ${index + 1}`;
        return (
          <li key={version.id} className="version version-row-item" aria-label={name}>
            <VersionSummary version={version} fallbackLabel={`Version ${index + 1}`} />
            {actions && (
              <div className="version-actions">
                <Button
                  size="small"
                  variant="secondary"
                  icon={<CheckCheck />}
                  onClick={() => actions.onConfirm(version)}
                  aria-label={`Confirm match of ${name}`}
                >
                  Confirm match
                </Button>
                <Menu
                  label={`More actions for ${name}`}
                  trigger={<MoreHorizontal aria-hidden="true" />}
                  triggerClassName="icon-button icon-button-small"
                  items={[
                    {
                      key: 'report',
                      label: 'Report incorrect match',
                      icon: <Flag />,
                      onSelect: () => actions.onReport(version),
                    },
                    ...(actions.onRemove
                      ? [
                          {
                            key: 'remove',
                            label: 'Remove version',
                            icon: <Trash2 />,
                            danger: true,
                            onSelect: () => actions.onRemove?.(version),
                          },
                        ]
                      : []),
                  ]}
                />
              </div>
            )}
          </li>
        );
      })}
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
          {version.confidence === 'exact' ? 'Exact match' : 'Probable match'}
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
