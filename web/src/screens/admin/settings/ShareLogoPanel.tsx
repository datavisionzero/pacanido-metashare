import { useState } from 'react';
import { ImageUp, Trash2 } from 'lucide-react';
import { isApiError, useRemoveShareLogo, useSetShareLogo } from '../../../api';
import { useShare } from '../../../app/useSession';
import {
  Button,
  ConfirmDialog,
  ImageFileButton,
  Notice,
  ShareLogo,
  useToast,
} from '../../../components';

/**
 * The share's public logo under the general settings. It lives in the database, so it works without object storage
 * and stays when artwork is turned off.
 */
export function ShareLogoPanel() {
  const share = useShare();
  const upload = useSetShareLogo();
  const remove = useRemoveShareLogo();
  const toast = useToast();
  const [progress, setProgress] = useState<number | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [confirming, setConfirming] = useState(false);

  const send = (file: File) => {
    setProblem(null);
    setProgress(0);
    upload.mutate(
      { file, onProgress: setProgress },
      {
        onSuccess: () =>
          toast.show({ message: share.hasLogo ? 'The logo was replaced.' : 'The logo was added.' }),
        onError: (error) =>
          setProblem(isApiError(error) ? error.message : 'The logo could not be saved. Try again.'),
        onSettled: () => setProgress(null),
      },
    );
  };

  return (
    <section className="share-logo-panel" aria-labelledby="share-logo-heading">
      <h3 id="share-logo-heading">Logo</h3>
      <div className="share-logo-row">
        <span className="share-logo-preview">
          <ShareLogo share={share} size={72} />
        </span>
        <div className="share-logo-text">
          <p className="text-secondary">
            {share.hasLogo
              ? 'Shown in the header, on the sign-in page, and to visitors.'
              : 'No logo yet. The bundled mark is shown until you upload one.'}{' '}
            JPEG, PNG, WebP, or GIF up to 20 MB, optimized to at most 1024 × 1024 pixels. The logo
            is stored with the share, so it works without object storage.
          </p>
          <div className="row">
            <ImageFileButton
              variant="secondary"
              size="small"
              icon={<ImageUp />}
              loading={upload.isPending}
              inputLabel="Choose a logo file"
              onFile={send}
              onRejected={setProblem}
            >
              {share.hasLogo ? 'Replace logo' : 'Upload a logo'}
            </ImageFileButton>
            {share.hasLogo && (
              <Button
                variant="quiet"
                size="small"
                icon={<Trash2 />}
                disabled={upload.isPending}
                onClick={() => setConfirming(true)}
              >
                Remove logo
              </Button>
            )}
          </div>
          {progress !== null && (
            <progress max={1} value={progress} aria-label="Logo upload progress" />
          )}
        </div>
      </div>
      {problem && <Notice tone="danger">{problem}</Notice>}
      <ConfirmDialog
        open={confirming}
        title="Remove the logo?"
        confirmLabel="Remove logo"
        pending={remove.isPending}
        error={remove.error ? remove.error.message : null}
        onCancel={() => setConfirming(false)}
        onConfirm={() =>
          remove.mutate(undefined, {
            onSuccess: () => {
              setConfirming(false);
              toast.show({ message: 'The logo was removed.' });
            },
          })
        }
      >
        <p>The header and the sign-in page show the bundled share mark again.</p>
      </ConfirmDialog>
    </section>
  );
}
