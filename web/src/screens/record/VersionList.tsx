import { Check, CheckCheck, Flag, MoreHorizontal, Trash2 } from 'lucide-react';
import type { FileVersion } from '../../api';
import { Badge, Button, CopyValue, Menu } from '../../components';
import { formatDate } from '../../lib/format';
import { technicalDetails } from '../../lib/records';
import { confirmationText } from '../../lib/versionCorrections';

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
  threshold,
}: {
  versions: readonly FileVersion[];
  actions?: VersionActions;
  /** The share's minimum confirmations for an exact match, to show "N of M". */
  threshold?: number | null;
}) {
  return (
    <ul className="version-list">
      {versions.map((version, index) => {
        const name = version.label?.trim() || `Version ${index + 1}`;
        return (
          <li key={version.id} className="version version-row-item" aria-label={name}>
            <VersionSummary
              version={version}
              fallbackLabel={`Version ${index + 1}`}
              threshold={threshold}
            />
            {actions && (
              <div className="version-actions">
                {version.suppliedByYou ? (
                  <span
                    className="version-viewer-state"
                    title="You supplied this match, so you cannot confirm it."
                  >
                    <Badge tone="neutral">Your match</Badge>
                  </span>
                ) : version.confirmedByYou ? (
                  <span className="version-viewer-state" title="Your confirmation counts once.">
                    <Badge tone="success">
                      <Check aria-hidden="true" className="inline-icon" />
                      Confirmed by you
                    </Badge>
                  </span>
                ) : (
                  <Button
                    size="small"
                    variant="secondary"
                    icon={<CheckCheck />}
                    onClick={() => actions.onConfirm(version)}
                    aria-label={`Confirm match of ${name}`}
                  >
                    Confirm match
                  </Button>
                )}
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
  threshold,
}: {
  version: FileVersion;
  fallbackLabel?: string;
  threshold?: number | null;
}) {
  const details = technicalDetails(version);
  return (
    <div className="version-body">
      <div className="version-title">
        <strong>{version.label?.trim() || fallbackLabel}</strong>
        <Badge tone={version.confidence === 'exact' ? 'success' : 'warning'}>
          {version.confidence === 'exact' ? 'Exact match' : 'Probable match'}
        </Badge>
        <span className="text-meta">{confirmationText(version.confirmations, threshold)}</span>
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
