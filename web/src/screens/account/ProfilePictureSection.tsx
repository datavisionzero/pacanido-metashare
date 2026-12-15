import { useState } from 'react';
import { ImageUp, Trash2 } from 'lucide-react';
import {
  isApiError,
  useProfilePicture,
  useRemoveProfilePicture,
  useSetProfilePicture,
} from '../../api';
import {
  ArtworkImage,
  Button,
  ConfirmDialog,
  ImageFileButton,
  ImagePlaceholder,
  Notice,
  useToast,
} from '../../components';

/**
 * The member's own profile picture. Uploading needs the share's profile picture setting and its storage connection;
 * removing a picture always works. A replaced or removed picture leaves the storage at once.
 */
export function ProfilePictureSection() {
  const picture = useProfilePicture();
  const upload = useSetProfilePicture();
  const remove = useRemoveProfilePicture();
  const toast = useToast();
  const [progress, setProgress] = useState<number | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [confirming, setConfirming] = useState(false);

  if (picture.isPending || picture.isError) return null;
  const { imageId, available } = picture.data;
  if (!imageId && !available) {
    return (
      <section className="section" aria-labelledby="account-picture-heading">
        <h2 id="account-picture-heading">Profile picture</h2>
        <p className="text-secondary">
          Profile pictures are not available on this share. An Administrator can turn them on once
          the share&apos;s image storage is connected.
        </p>
      </section>
    );
  }

  const send = (file: File) => {
    setProblem(null);
    setProgress(0);
    upload.mutate(
      { file, onProgress: setProgress },
      {
        onSuccess: () =>
          toast.show({
            message: imageId ? 'Your picture was replaced.' : 'Your picture was added.',
          }),
        onError: (error) =>
          setProblem(
            isApiError(error) ? error.message : 'The picture could not be saved. Try again.',
          ),
        onSettled: () => setProgress(null),
      },
    );
  };

  return (
    <section className="section" aria-labelledby="account-picture-heading">
      <h2 id="account-picture-heading">Profile picture</h2>
      <div className="account-picture">
        <span className="account-picture-frame">
          {imageId ? (
            <ArtworkImage
              key={imageId}
              id={imageId}
              variant="full"
              ratio={1}
              fit="cover"
              alt="Your profile picture"
              eager
            />
          ) : (
            <ImagePlaceholder label="No profile picture" />
          )}
        </span>
        <div className="account-picture-text">
          <p className="text-secondary">
            Signed-in members see it wherever you are credited. JPEG, PNG, WebP, or GIF up to 20 MB,
            optimized to at most 400 × 400 pixels.
          </p>
          {!available && (
            <p className="text-meta">
              Uploading is turned off on this share right now. You can still remove your picture.
            </p>
          )}
          <div className="row">
            {available && (
              <ImageFileButton
                size="small"
                icon={<ImageUp />}
                loading={upload.isPending}
                inputLabel="Choose a profile picture"
                onFile={send}
                onRejected={setProblem}
              >
                {imageId ? 'Replace picture' : 'Upload a picture'}
              </ImageFileButton>
            )}
            {imageId && (
              <Button
                size="small"
                variant="quiet"
                icon={<Trash2 />}
                disabled={upload.isPending}
                onClick={() => setConfirming(true)}
              >
                Remove picture
              </Button>
            )}
          </div>
          {progress !== null && (
            <progress max={1} value={progress} aria-label="Picture upload progress" />
          )}
        </div>
      </div>
      {problem && <Notice tone="danger">{problem}</Notice>}
      <ConfirmDialog
        open={confirming}
        title="Remove your profile picture?"
        confirmLabel="Remove picture"
        pending={remove.isPending}
        error={remove.error ? remove.error.message : null}
        onCancel={() => setConfirming(false)}
        onConfirm={() =>
          remove.mutate(undefined, {
            onSuccess: () => {
              setConfirming(false);
              toast.show({ message: 'Your picture was removed.' });
            },
          })
        }
      >
        <p>The picture is deleted from the share&apos;s storage at once.</p>
      </ConfirmDialog>
    </section>
  );
}
