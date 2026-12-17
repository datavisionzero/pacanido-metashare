import { PageTitle } from '../../../app/shell/PageTitle';
import { useState } from 'react';
import { Link } from 'react-router';
import { HardDrive, ImageOff, PlugZap, RefreshCw } from 'lucide-react';
import {
  isApiError,
  useArtworkDisablePreview,
  useMissingImages,
  useStorageStatus,
  useUpdateSettings,
  useVerifyStorage,
  type StorageStatus,
  type StorageVerification,
} from '../../../api';
import { useDocumentTitle } from '../../../app/useSession';
import {
  Badge,
  Button,
  Dialog,
  LoadingState,
  Notice,
  ServiceFailureState,
  Spinner,
  useToast,
} from '../../../components';
import { formatImageBytes } from '../../../lib/artwork';
import { formatDateTime } from '../../../lib/format';
import { recordPath } from '../../../lib/records';
import './StoragePage.css';

const STATE_LABELS: Record<
  StorageStatus['state'],
  { label: string; tone: 'success' | 'warning' | 'danger' | 'neutral' }
> = {
  not_configured: { label: 'Not configured', tone: 'neutral' },
  unverified: { label: 'Not verified', tone: 'warning' },
  available: { label: 'Connected and verified', tone: 'success' },
  unreachable: { label: 'Unreachable', tone: 'danger' },
};

const STEP_LABELS: Record<string, string> = {
  put: 'uploading a test object',
  head: 'checking the test object',
  get: 'reading the test object',
  list: 'listing the bucket',
  anonymous_read: 'checking that the bucket is private',
  delete: 'deleting the test object',
};

/**
 * Administration → Storage and artwork: the object storage connection, its test, the artwork policy with what
 * switching it off affects, profile pictures, and images missing from storage after a restore. The credentials stay
 * in the deployment configuration; this page never shows or asks for them.
 */
export function StoragePage() {
  useDocumentTitle('Storage and artwork');
  const status = useStorageStatus();
  return (
    <div className="page storage-page">
      <PageTitle>Storage and artwork</PageTitle>
      {status.isPending ? (
        <LoadingState label="Checking the storage connection" rows={4} />
      ) : status.isError ? (
        <ServiceFailureState
          error={status.error}
          onRetry={() => void status.refetch()}
          retrying={status.isFetching}
        />
      ) : (
        <>
          <ConnectionSection status={status.data} />
          <ArtworkSection status={status.data} />
          <ProfilePicturesSection status={status.data} />
          {status.data.configured && <MissingImagesSection />}
        </>
      )}
    </div>
  );
}

function ConnectionSection({ status }: { status: StorageStatus }) {
  const verify = useVerifyStorage();
  const [result, setResult] = useState<StorageVerification | null>(null);
  const state = STATE_LABELS[status.state];
  const test = () => {
    setResult(null);
    verify.mutate(undefined, { onSuccess: setResult });
  };
  return (
    <section className="section storage-section" aria-labelledby="storage-connection-heading">
      <div className="section-heading">
        <div className="row">
          <HardDrive aria-hidden="true" className="storage-icon" />
          <h2 id="storage-connection-heading">Object storage</h2>
        </div>
        <Badge tone={state.tone}>{state.label}</Badge>
      </div>
      {!status.configured ? (
        <>
          <p className="text-secondary">
            Catalog artwork and profile pictures are stored only in S3-compatible object storage.
            This share has no storage connection, so both stay off. Everything else, including the
            share logo, works without it.
          </p>
          <Notice tone="info" title="How to connect storage">
            <p>
              The operator sets the endpoint, region, bucket, access key, and secret key in the
              deployment configuration, with the keys in protected files like the database password,
              and restarts the share. The credentials never enter the web app, the database, or a
              backup. The deployment guide&apos;s section on object storage for member images lists
              the settings.
            </p>
            <p>Come back here afterwards to test the connection and turn artwork on.</p>
          </Notice>
        </>
      ) : (
        <>
          <dl className="detail-list storage-facts">
            <div>
              <dt>Endpoint</dt>
              <dd>{status.endpoint ?? '—'}</dd>
            </div>
            <div>
              <dt>Bucket</dt>
              <dd>{status.bucket ?? '—'}</dd>
            </div>
            <div>
              <dt>Region</dt>
              <dd>{status.region ?? '—'}</dd>
            </div>
            <div>
              <dt>Verified</dt>
              <dd>{status.verified ? formatDateTime(status.verifiedAt) : 'Not verified'}</dd>
            </div>
            <div>
              <dt>Last successful request</dt>
              <dd>{formatDateTime(status.lastSuccessAt)}</dd>
            </div>
            {status.lastFailureAt && (
              <div>
                <dt>Last failure</dt>
                <dd>
                  {formatDateTime(status.lastFailureAt)}
                  {status.lastError && (
                    <>
                      {' '}
                      <code>{status.lastError}</code>
                    </>
                  )}
                </dd>
              </div>
            )}
            <div>
              <dt>Stored images</dt>
              <dd>
                {status.usage.files.toLocaleString('en-US')}{' '}
                {status.usage.files === 1 ? 'file' : 'files'} ·{' '}
                {formatImageBytes(status.usage.bytes)}
              </dd>
            </div>
          </dl>
          {status.state === 'unreachable' && (
            <Notice tone="danger" title="The storage cannot be reached">
              Records stay readable without their images, and uploads fail with a message until the
              storage answers again. Ask the operator to check the storage service.
            </Notice>
          )}
          {status.state === 'unverified' && (
            <Notice tone="warning" title="Test the connection">
              The connection has not passed a test with its current settings. Artwork and profile
              pictures can be turned on after a successful test.
            </Notice>
          )}
          <div className="row">
            <Button icon={<PlugZap />} onClick={test} loading={verify.isPending}>
              Test connection
            </Button>
            <span className="text-meta">
              Uploads, reads, lists, and deletes a small test object, and checks that the bucket
              refuses anonymous reads.
            </span>
          </div>
          {result?.verified && (
            <Notice tone="success" title="The connection works">
              Every step succeeded and the bucket is private.
            </Notice>
          )}
          {result && !result.verified && (
            <Notice tone="danger" title="The connection test failed">
              <p>
                {result.step
                  ? `The test failed while ${STEP_LABELS[result.step] ?? result.step}. `
                  : ''}
                {result.message}
              </p>
              {result.error && (
                <p className="text-meta">
                  Error code: <code>{result.error}</code>
                </p>
              )}
            </Notice>
          )}
          {verify.isError && (
            <Notice tone="danger">
              {isApiError(verify.error) ? verify.error.message : 'The test could not be started.'}
            </Notice>
          )}
        </>
      )}
    </section>
  );
}

function SwitchError({ error }: { error: unknown }) {
  if (!error) return null;
  const message = isApiError(error)
    ? error.fields.map((field) => field.message).join(' ') || error.message
    : 'The setting could not be saved. Try again.';
  return <Notice tone="danger">{message}</Notice>;
}

function ArtworkSection({ status }: { status: StorageStatus }) {
  const update = useUpdateSettings();
  const toast = useToast();
  const [confirming, setConfirming] = useState(false);
  const enable = () =>
    update.mutate(
      { 'artwork.enabled': true },
      { onSuccess: () => toast.show({ message: 'Catalog artwork is on.' }) },
    );
  return (
    <section className="section storage-section" aria-labelledby="storage-artwork-heading">
      <div className="section-heading">
        <h2 id="storage-artwork-heading">Catalog artwork</h2>
        <Badge tone={status.artworkEnabled ? 'success' : 'neutral'}>
          {status.artworkEnabled ? 'On' : 'Off'}
        </Badge>
      </div>
      <p className="text-secondary">
        Video covers and galleries, portraits, and studio logos. Contributions with images follow
        the usual review. Metashare optimizes every upload; administrators cannot change the sizes.
      </p>
      {status.artworkEnabled ? (
        <div className="row">
          <Button variant="danger" icon={<ImageOff />} onClick={() => setConfirming(true)}>
            Turn artwork off…
          </Button>
        </div>
      ) : (
        <>
          {!status.verified && (
            <p className="text-meta">
              {status.configured
                ? 'Turning artwork on needs a successful connection test.'
                : 'Turning artwork on needs a verified storage connection.'}
            </p>
          )}
          <div className="row">
            <Button
              variant="primary"
              onClick={enable}
              disabled={!status.verified}
              loading={update.isPending && !confirming}
            >
              Turn artwork on
            </Button>
          </div>
        </>
      )}
      {!confirming && <SwitchError error={update.error} />}
      <DisableArtworkDialog
        open={confirming}
        onClose={() => {
          setConfirming(false);
          update.reset();
        }}
        pending={update.isPending}
        error={update.error}
        onConfirm={() =>
          update.mutate(
            { 'artwork.enabled': false },
            {
              onSuccess: () => {
                setConfirming(false);
                toast.show({ message: 'Catalog artwork is off.' });
              },
            },
          )
        }
      />
    </section>
  );
}

function DisableArtworkDialog({
  open,
  onClose,
  onConfirm,
  pending,
  error,
}: {
  open: boolean;
  onClose: () => void;
  onConfirm: () => void;
  pending: boolean;
  error: unknown;
}) {
  const preview = useArtworkDisablePreview(open);
  const data = preview.data;
  return (
    <Dialog
      open={open}
      onClose={onClose}
      title="Turn catalog artwork off?"
      size="medium"
      dismissible={!pending}
      footer={
        <>
          <Button variant="secondary" onClick={onClose} disabled={pending} data-autofocus>
            Cancel
          </Button>
          <Button
            variant="danger"
            onClick={onConfirm}
            loading={pending}
            disabled={!data?.canDisable}
          >
            Turn artwork off
          </Button>
        </>
      }
    >
      {preview.isPending ? (
        <div className="row">
          <Spinner size={18} /> <span className="text-secondary">Checking what this affects…</span>
        </div>
      ) : preview.isError ? (
        <Notice tone="danger">
          {isApiError(preview.error) ? preview.error.message : 'The preview could not be loaded.'}
        </Notice>
      ) : (
        <div className="dialog-text storage-preview">
          <p>
            Images stop being delivered at once and upload controls disappear. Stored images stay
            under their normal retention, and the share logo and profile pictures are unaffected.
            Turning artwork on again restores delivery under the same publication and moderation
            rules.
          </p>
          {data && data.blockingRequirements.length > 0 && (
            <Notice tone="warning" title="Resolve these requirements first">
              <p>The share requires artwork for new records. Make these fields optional first:</p>
              <ul>
                {data.blockingRequirements.map((requirement) => (
                  <li key={requirement.key}>{requirement.description}</li>
                ))}
              </ul>
            </Notice>
          )}
          {data && data.pendingImageChanges.length > 0 ? (
            <>
              <h3 className="storage-preview-heading">
                Pending submissions with image changes ({data.pendingImageChanges.length})
              </h3>
              <p className="text-secondary">
                They lose automatic approval and wait for a manual decision.
              </p>
              <ul className="storage-preview-list">
                {data.pendingImageChanges.map((change) => (
                  <li key={change.submissionId}>
                    <Link to={`/review/submissions/${encodeURIComponent(change.submissionId)}`}>
                      Submission {change.submissionId.slice(0, 8)}
                    </Link>{' '}
                    <span className="text-meta">
                      revision {change.revision}
                      {change.automaticApprovalScheduled && ' · automatic approval scheduled'}
                    </span>
                  </li>
                ))}
              </ul>
            </>
          ) : (
            <p className="text-secondary">No pending submission changes images.</p>
          )}
          <SwitchError error={error} />
        </div>
      )}
    </Dialog>
  );
}

function ProfilePicturesSection({ status }: { status: StorageStatus }) {
  const update = useUpdateSettings();
  const toast = useToast();
  const on = status.profilePicturesEnabled;
  return (
    <section className="section storage-section" aria-labelledby="storage-pictures-heading">
      <div className="section-heading">
        <h2 id="storage-pictures-heading">Profile pictures</h2>
        <Badge tone={on ? 'success' : 'neutral'}>{on ? 'On' : 'Off'}</Badge>
      </div>
      <p className="text-secondary">
        Members can upload a picture of at most 400 × 400 pixels, independent of catalog artwork. A
        replaced or removed picture leaves the storage at once.
      </p>
      {!on && !status.verified && (
        <p className="text-meta">
          Turning profile pictures on needs a verified storage connection.
        </p>
      )}
      <div className="row">
        <Button
          variant={on ? 'secondary' : 'primary'}
          disabled={!on && !status.verified}
          loading={update.isPending}
          onClick={() =>
            update.mutate(
              { 'profiles.pictures_enabled': !on },
              {
                onSuccess: () =>
                  toast.show({
                    message: on ? 'Profile pictures are off.' : 'Profile pictures are on.',
                  }),
              },
            )
          }
        >
          {on ? 'Turn profile pictures off' : 'Turn profile pictures on'}
        </Button>
      </div>
      <SwitchError error={update.error} />
    </section>
  );
}

const PURPOSE_TYPES = { video: 'video', portrait: 'person', logo: 'studio' } as const;
const PURPOSE_LABELS: Record<string, string> = {
  video: 'Video image',
  portrait: 'Portrait',
  logo: 'Studio logo',
  profile: 'Profile picture',
};

/** Files the database knows but the storage lacks, for example after restoring an older backup. */
function MissingImagesSection() {
  const missing = useMissingImages(true);
  return (
    <section className="section storage-section" aria-labelledby="storage-missing-heading">
      <div className="section-heading">
        <h2 id="storage-missing-heading">Missing images</h2>
        <Button
          size="small"
          variant="quiet"
          icon={<RefreshCw />}
          loading={missing.isFetching}
          onClick={() => void missing.refetch()}
        >
          Check again
        </Button>
      </div>
      {missing.isPending ? (
        <LoadingState label="Looking for missing images" rows={2} />
      ) : missing.isError ? (
        <Notice tone="danger">
          {isApiError(missing.error)
            ? missing.error.message
            : 'The list of missing images could not be loaded.'}
        </Notice>
      ) : missing.data.items.length === 0 ? (
        <p className="text-secondary">
          Every stored image is present. Checked {formatDateTime(missing.data.checkedAt)}.
        </p>
      ) : (
        <>
          <p className="text-secondary">
            {missing.data.files} {missing.data.files === 1 ? 'file is' : 'files are'} missing from
            the storage, checked {formatDateTime(missing.data.checkedAt)}. The records stay readable
            without these images.
          </p>
          <ul className="storage-missing-list">
            {missing.data.items.map((item) => {
              const type = PURPOSE_TYPES[item.purpose as keyof typeof PURPOSE_TYPES] as
                (typeof PURPOSE_TYPES)[keyof typeof PURPOSE_TYPES] | undefined;
              return (
                <li key={item.imageId}>
                  <span>{PURPOSE_LABELS[item.purpose] ?? item.purpose}</span>{' '}
                  <code className="text-meta">{item.imageId}</code>
                  {item.recordIds.length > 0 && type && (
                    <span>
                      {' '}
                      used by{' '}
                      {item.recordIds.map((id, index) => (
                        <span key={id}>
                          {index > 0 && ', '}
                          <Link to={recordPath(type, id)}>record {id.slice(0, 8)}</Link>
                        </span>
                      ))}
                    </span>
                  )}
                  {item.profilePicture && (
                    <span className="text-meta"> · a member&apos;s profile picture</span>
                  )}
                </li>
              );
            })}
          </ul>
        </>
      )}
    </section>
  );
}
