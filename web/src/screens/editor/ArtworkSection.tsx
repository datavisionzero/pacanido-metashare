import {
  useEffect,
  useId,
  useRef,
  useState,
  type ClipboardEvent,
  type DragEvent,
  type ReactNode,
} from 'react';
import { ArrowLeft, ArrowRight, ImagePlus, Images, Replace, Star, Trash2, X } from 'lucide-react';
import { useQuery } from '@tanstack/react-query';
import {
  ACCEPTED_IMAGE_TYPES,
  MAX_VIDEO_IMAGES,
  api,
  queryKeys,
  useImageDuplicates,
  type ProposalItem,
  type RecordType,
} from '../../api';
import {
  ArtworkImage,
  Badge,
  Button,
  Dialog,
  IconButton,
  ImagePlaceholder,
  Notice,
  Spinner,
} from '../../components';
import {
  COVER_FIELD,
  GALLERY_FIELD,
  coverOf,
  galleryOf,
  imageFieldsOf,
  imagesOf,
  moveImage,
  singleImageOf,
  withGallery,
  withoutFields,
  type ImageFieldSpec,
  duplicatePositions,
} from '../../lib/artwork';
import { typeLabel } from '../../lib/records';
import { useShare } from '../../app/useSession';
import { LimitNotice } from '../contributions/LimitNotice';
import { LinkPicker } from './LinkPicker';
import { FieldNotes, ItemNotes } from '../contributions/TargetNotes';
import { shownByControl } from './itemNotes';
import { fieldId, sectionId } from './fieldIds';
import { useImageUploads, type PendingUpload } from './useImageUploads';
import './ArtworkSection.css';

export interface ArtworkSectionProps {
  item: ProposalItem;
  onChange: (item: ProposalItem) => void;
  errors: Readonly<Record<string, string>>;
  sections: boolean;
  Heading: 'h2' | 'h3';
}

const ACCEPT = ACCEPTED_IMAGE_TYPES.join(',');

/** The paste handlers of the section's image fields, by field name, in the order the fields render. */
type PasteTargets = { current: Map<string, (files: File[]) => void> };

/**
 * The image files of a paste the artwork section should take: none when another handler took it already or when the
 * member pastes into a text control, such as the search of the published-images dialog.
 */
function pastedImages(event: ClipboardEvent<HTMLElement>): File[] {
  if (event.defaultPrevented) return [];
  const target = event.target as HTMLElement | null;
  if (
    (target instanceof HTMLInputElement && target.type !== 'file') ||
    target instanceof HTMLTextAreaElement ||
    target?.isContentEditable
  ) {
    return [];
  }
  return imageFiles(event.clipboardData.files);
}

/** Registers a field's paste handler with the section, so a paste anywhere in the section reaches a field. */
function usePasteTarget(targets: PasteTargets, name: string, onFiles: (files: File[]) => void) {
  useEffect(() => {
    targets.current.set(name, onFiles);
  });
  useEffect(() => {
    const map = targets.current;
    return () => {
      map.delete(name);
    };
  }, [targets, name]);
}

/** Handles a paste of image files inside one field. */
function pasteInto(event: ClipboardEvent<HTMLElement>, onFiles: (files: File[]) => void) {
  const files = pastedImages(event);
  if (files.length === 0) return;
  event.preventDefault();
  onFiles(files);
}

/** The jump link and section key of the artwork section. */
export const ARTWORK_SECTION = 'artwork';

/** Errors of an image field: the field itself and its items, such as `imageIds[3]`. */
function fieldErrors(errors: Readonly<Record<string, string>>, name: string): string[] {
  return Object.entries(errors)
    .filter(([key]) => key === name || key.startsWith(`${name}[`))
    .map(([, message]) => message);
}

/**
 * The artwork of a record in the editor: a video's gallery and cover, a person's portrait, or a studio's logo. Uploads
 * go to the server one by one and join the draft as image IDs, so autosave and the merge of two tabs treat them like
 * any other field. A refused upload leaves the rest of the draft as it is.
 */
export function ArtworkSection({ item, onChange, errors, sections, Heading }: ArtworkSectionProps) {
  const share = useShare();
  const fields = imageFieldsOf(item.type);
  // The latest item, for uploads that finish after further edits.
  const latest = useRef(item);
  useEffect(() => {
    latest.current = item;
  });
  const pasteTargets = useRef(new Map<string, (files: File[]) => void>());
  if (fields.length === 0) return null;
  const shown = imagesOf(item.type, item.document);
  if (!share.artworkEnabled && shown.length === 0) return null;

  const change = (next: ProposalItem) => {
    latest.current = next;
    onChange(next);
  };
  // A paste anywhere in the section, not only in a drop zone, reaches the first image field; a paste inside a field
  // reaches that field (vision: paste from the clipboard).
  const onPaste = (event: ClipboardEvent<HTMLElement>) => {
    const target = [...pasteTargets.current.values()][0];
    if (share.artworkEnabled && target) pasteInto(event, target);
  };

  const content = !share.artworkEnabled ? (
    <>
      <Notice tone="info" title="Catalog artwork is turned off">
        The images below stay in your draft, but image changes cannot be submitted until an
        Administrator turns artwork on again.
      </Notice>
      <FieldNotes
        recordRef={item.ref}
        field={fields.map((field) => field.name)}
        placed={(field, key) => shownByControl(item, field, key)}
      />
      <ul className="artwork-readonly">
        {shown.map((id) => (
          <li key={id}>
            <ArtworkImage id={id} ratio={fields[0]?.ratio} />
            <ItemNotes recordRef={item.ref} field={GALLERY_FIELD} matches={(key) => key === id} />
          </li>
        ))}
      </ul>
    </>
  ) : item.type === 'video' ? (
    <GalleryField
      item={item}
      latest={latest}
      onChange={change}
      errors={errors}
      paste={pasteTargets}
    />
  ) : (
    fields.map((field) => (
      <SingleImageField
        key={field.name}
        field={field}
        item={item}
        latest={latest}
        onChange={change}
        errors={errors}
        paste={pasteTargets}
      />
    ))
  );

  if (!sections) {
    return (
      <div className="record-form-group" tabIndex={-1} onPaste={onPaste}>
        {content}
      </div>
    );
  }
  return (
    <section
      id={sectionId(item.ref, ARTWORK_SECTION)}
      className="editor-section"
      aria-labelledby={`${sectionId(item.ref, ARTWORK_SECTION)}-h`}
      tabIndex={-1}
      onPaste={onPaste}
    >
      <Heading id={`${sectionId(item.ref, ARTWORK_SECTION)}-h`}>Artwork</Heading>
      {content}
    </section>
  );
}

interface FieldProps {
  item: ProposalItem;
  latest: { current: ProposalItem };
  onChange: (item: ProposalItem) => void;
  errors: Readonly<Record<string, string>>;
  paste: PasteTargets;
}

function GalleryField({ item, latest, onChange, errors, paste }: FieldProps) {
  const gallery = galleryOf(item.document);
  const cover = coverOf(item.document);
  const [reusing, setReusing] = useState(false);
  const [dragging, setDragging] = useState<number | null>(null);
  const replaceInput = useRef<HTMLInputElement>(null);
  const [replacing, setReplacing] = useState<string | null>(null);
  const setGallery = (ids: readonly string[], nextCover?: string | null) => {
    const current = latest.current;
    onChange({ ...current, document: withGallery(current.document, ids, nextCover) });
  };
  const uploads = useImageUploads('video', (image, replaces) => {
    const current = latest.current;
    const ids = galleryOf(current.document);
    const currentCover = coverOf(current.document);
    if (replaces && ids.includes(replaces)) {
      setGallery(
        ids.map((id) => (id === replaces ? image.id : id)),
        currentCover === replaces ? image.id : currentCover,
      );
    } else {
      setGallery([...ids, image.id]);
    }
  });
  const room = MAX_VIDEO_IMAGES - gallery.length - uploads.active;
  const full = room <= 0;
  const fullMessage = `A video can have at most ${MAX_VIDEO_IMAGES.toString()} images, including the cover. Remove an image or replace one instead.`;
  const addFiles = (files: readonly File[]) =>
    void uploads.add(files, { room, fullMessage, present: gallery });
  usePasteTarget(paste, GALLERY_FIELD, addFiles);
  const problems = [...fieldErrors(errors, GALLERY_FIELD), ...fieldErrors(errors, COVER_FIELD)];
  const duplicateOf = duplicatePositions(gallery, useImageDuplicates(gallery).data?.groups);
  const limitFailure = uploads.uploads.find((entry) => entry.failure?.code === 'limit_reached');
  const id = fieldId(item.ref, GALLERY_FIELD);

  const drop = (target: number) => {
    if (dragging === null || dragging === target) return;
    setGallery(moveImage(gallery, dragging, target - dragging));
    setDragging(null);
  };

  return (
    <div
      className="artwork-field"
      role="group"
      aria-labelledby={`${id}-label`}
      onPaste={(event) => pasteInto(event, addFiles)}
    >
      <div className="artwork-field-heading">
        <h3 className="artwork-field-label" id={`${id}-label`}>
          Gallery and cover
        </h3>
        <span className="text-meta" aria-live="polite">
          {gallery.length} of {MAX_VIDEO_IMAGES} images
        </span>
      </div>
      <p className="text-secondary editor-tip">
        Up to {MAX_VIDEO_IMAGES} images including the cover. JPEG, PNG, WebP, or GIF up to 20 MB
        each. Metashare optimizes every image; reviewers see the result.
      </p>
      {problems.length > 0 && (
        <ul className="artwork-errors">
          {problems.map((message) => (
            <li key={message} className="field-error">
              {message}
            </li>
          ))}
        </ul>
      )}
      {limitFailure?.failure && <LimitNotice error={limitFailure.failure} />}
      <FieldNotes
        recordRef={item.ref}
        field={[GALLERY_FIELD, COVER_FIELD]}
        placed={(field, key) => shownByControl(item, field, key)}
      />
      {duplicateOf.size > 0 && (
        <Notice tone="warning" title="The gallery shows the same picture more than once">
          <ul className="message-list">
            {[...duplicateOf].map(([imageId, original]) => (
              <li key={imageId}>
                Image {(gallery.indexOf(imageId) + 1).toString()} is the same picture as image{' '}
                {original.toString()}. Remove one of them.
              </li>
            ))}
          </ul>
        </Notice>
      )}
      {(gallery.length > 0 || uploads.uploads.length > 0) && (
        <ol className="gallery-editor" aria-label="Gallery images">
          {gallery.map((imageId, index) => {
            const position = (index + 1).toString();
            const isCover = imageId === cover;
            const original = duplicateOf.get(imageId);
            return (
              <li
                key={imageId}
                className={['gallery-tile', dragging === index && 'gallery-tile-dragging']
                  .filter(Boolean)
                  .join(' ')}
                draggable
                onDragStart={(event) => {
                  setDragging(index);
                  event.dataTransfer.effectAllowed = 'move';
                  event.dataTransfer.setData('text/plain', imageId);
                }}
                onDragEnd={() => setDragging(null)}
                onDragOver={(event) => {
                  if (dragging !== null) event.preventDefault();
                }}
                onDrop={(event) => {
                  if (dragging === null) return;
                  event.preventDefault();
                  event.stopPropagation();
                  drop(index);
                }}
                aria-label={`Image ${position}${isCover ? ', cover' : ''}${original ? `, same picture as image ${original.toString()}` : ''}`}
              >
                <ArtworkImage id={imageId} alt={`Image ${position}`} />
                {(isCover || original) && (
                  <span className="gallery-tile-badge">
                    {isCover && <Badge tone="accent">Cover</Badge>}
                    {original && <Badge tone="warning">Duplicate</Badge>}
                  </span>
                )}
                <div className="gallery-tile-actions">
                  <IconButton
                    size="small"
                    label={
                      isCover
                        ? `Image ${position} is the cover`
                        : `Make image ${position} the cover`
                    }
                    icon={<Star />}
                    aria-pressed={isCover}
                    className={isCover ? 'gallery-cover-chosen' : undefined}
                    onClick={() => setGallery(gallery, imageId)}
                  />
                  <IconButton
                    size="small"
                    label={`Move image ${position} earlier`}
                    icon={<ArrowLeft />}
                    disabled={index === 0}
                    onClick={() => setGallery(moveImage(gallery, index, -1))}
                  />
                  <IconButton
                    size="small"
                    label={`Move image ${position} later`}
                    icon={<ArrowRight />}
                    disabled={index === gallery.length - 1}
                    onClick={() => setGallery(moveImage(gallery, index, 1))}
                  />
                  <IconButton
                    size="small"
                    label={`Replace image ${position}`}
                    icon={<Replace />}
                    onClick={() => {
                      setReplacing(imageId);
                      replaceInput.current?.click();
                    }}
                  />
                  <IconButton
                    size="small"
                    label={`Remove image ${position}`}
                    icon={<Trash2 />}
                    onClick={() => setGallery(gallery.filter((entry) => entry !== imageId))}
                  />
                </div>
                <ItemNotes
                  recordRef={item.ref}
                  field={GALLERY_FIELD}
                  matches={(key) => key === imageId}
                />
              </li>
            );
          })}
          {uploads.uploads.map((upload) => (
            <UploadTile key={upload.key} upload={upload} onDismiss={uploads.dismiss} />
          ))}
        </ol>
      )}
      <input
        ref={replaceInput}
        type="file"
        accept={ACCEPT}
        hidden
        aria-label="Choose a replacement image"
        onChange={(event) => {
          const file = event.target.files?.[0];
          event.target.value = '';
          if (file && replacing)
            void uploads.add([file], { replaces: replacing, present: gallery });
          setReplacing(null);
        }}
      />
      <DropZone
        id={id}
        multiple
        disabled={full}
        label="Choose images"
        disabledText={fullMessage}
        onFiles={addFiles}
      >
        <Button size="small" variant="quiet" icon={<Images />} onClick={() => setReusing(true)}>
          Use published images
        </Button>
      </DropZone>
      <ReuseImagesDialog
        open={reusing}
        type="video"
        field={GALLERY_FIELD}
        exclude={gallery}
        room={room}
        onClose={() => setReusing(false)}
        onAdd={(ids) => {
          setReusing(false);
          const current = galleryOf(latest.current.document);
          setGallery([...current, ...ids.filter((entry) => !current.includes(entry))]);
        }}
      />
    </div>
  );
}

function SingleImageField({
  field,
  item,
  latest,
  onChange,
  errors,
  paste,
}: FieldProps & { field: ImageFieldSpec }) {
  const value = singleImageOf(item.document, field.name);
  const [reusing, setReusing] = useState(false);
  const set = (id: string | null) => {
    const current = latest.current;
    const document = id
      ? { ...current.document, [field.name]: id }
      : withoutFields(current.document, [field.name]);
    onChange({ ...current, document });
  };
  const uploads = useImageUploads(field.purpose, (image) => set(image.id));
  const problems = fieldErrors(errors, field.name);
  const limitFailure = uploads.uploads.find((entry) => entry.failure?.code === 'limit_reached');
  const id = fieldId(item.ref, field.name);
  const noun = field.label.toLowerCase();
  const busy = uploads.active > 0;
  const replaceInput = useRef<HTMLInputElement>(null);
  // A pasted image fills the field, or replaces the image it holds.
  const pasteFiles = (files: File[]) => void uploads.add(files.slice(0, 1));
  usePasteTarget(paste, field.name, pasteFiles);

  return (
    <div
      className="artwork-field"
      role="group"
      aria-labelledby={`${id}-label`}
      onPaste={(event) => pasteInto(event, pasteFiles)}
    >
      <div className="artwork-field-heading">
        <h3 className="artwork-field-label" id={`${id}-label`}>
          {field.label}
        </h3>
      </div>
      {problems.length > 0 && (
        <ul className="artwork-errors">
          {problems.map((message) => (
            <li key={message} className="field-error">
              {message}
            </li>
          ))}
        </ul>
      )}
      {limitFailure?.failure && <LimitNotice error={limitFailure.failure} />}
      <FieldNotes recordRef={item.ref} field={field.name} />
      <div className="single-image">
        {(value || uploads.uploads.length > 0) && (
          <ol className="gallery-editor single-image-tiles" aria-label={field.label}>
            {value && !busy && (
              <li className="gallery-tile single-image-tile" aria-label={field.label}>
                <ArtworkImage id={value} alt={field.label} ratio={field.ratio} />
                <div className="gallery-tile-actions">
                  <IconButton
                    size="small"
                    label={`Replace the ${noun}`}
                    icon={<Replace />}
                    onClick={() => replaceInput.current?.click()}
                  />
                  <IconButton
                    size="small"
                    label={`Remove the ${noun}`}
                    icon={<Trash2 />}
                    onClick={() => set(null)}
                  />
                </div>
              </li>
            )}
            {uploads.uploads.map((upload) => (
              <UploadTile
                key={upload.key}
                upload={upload}
                ratio={field.ratio}
                onDismiss={uploads.dismiss}
              />
            ))}
          </ol>
        )}
        <input
          ref={replaceInput}
          type="file"
          accept={ACCEPT}
          hidden
          aria-label={`Choose a new ${noun}`}
          onChange={(event) => {
            const file = event.target.files?.[0];
            event.target.value = '';
            if (file) void uploads.add([file]);
          }}
        />
        {!value && !busy && (
          <DropZone
            id={id}
            multiple={false}
            label={`Choose a ${noun}`}
            onFiles={(files) => void uploads.add(files.slice(0, 1))}
          >
            <Button size="small" variant="quiet" icon={<Images />} onClick={() => setReusing(true)}>
              Use a published {noun}
            </Button>
          </DropZone>
        )}
      </div>
      <p className="text-meta">
        JPEG, PNG, WebP, or GIF up to 20 MB. Metashare optimizes the image; reviewers see the
        result.
      </p>
      <ReuseImagesDialog
        open={reusing}
        type={item.type}
        field={field.name}
        exclude={value ? [value] : []}
        room={1}
        onClose={() => setReusing(false)}
        onAdd={(ids) => {
          setReusing(false);
          if (ids[0]) set(ids[0]);
        }}
      />
    </div>
  );
}

function UploadTile({
  upload,
  ratio = 16 / 9,
  onDismiss,
}: {
  upload: PendingUpload;
  ratio?: number;
  onDismiss: (key: string) => void;
}) {
  const failed = upload.status === 'failed';
  return (
    <li
      className={['gallery-tile', 'upload-tile', failed && 'upload-tile-failed']
        .filter(Boolean)
        .join(' ')}
      aria-label={failed ? `${upload.name} was not added` : `Uploading ${upload.name}`}
    >
      <span className="artwork" style={{ '--artwork-ratio': ratio.toString() } as never}>
        {upload.previewUrl && !failed ? (
          <img src={upload.previewUrl} alt="" className="upload-preview" />
        ) : (
          <ImagePlaceholder />
        )}
      </span>
      <div className="upload-tile-body">
        <span className="upload-tile-name" title={upload.name}>
          {upload.name}
        </span>
        {failed ? (
          <span className="field-error" role="alert">
            {upload.error}
          </span>
        ) : (
          <span className="upload-progress">
            {upload.status === 'waiting' ? (
              <span className="text-meta">Waiting…</span>
            ) : (
              <>
                <progress
                  max={1}
                  value={upload.progress}
                  aria-label={`Upload progress of ${upload.name}`}
                />
                {upload.progress >= 1 && (
                  <span className="text-meta row">
                    <Spinner size={14} /> Optimizing…
                  </span>
                )}
              </>
            )}
          </span>
        )}
      </div>
      <div className="gallery-tile-actions">
        <IconButton
          size="small"
          label={failed ? `Dismiss ${upload.name}` : `Cancel the upload of ${upload.name}`}
          icon={<X />}
          onClick={() => onDismiss(upload.key)}
        />
      </div>
    </li>
  );
}

function imageFiles(list: FileList | null | undefined): File[] {
  return list ? Array.from(list) : [];
}

/** Select or drop image files. Pasting is handled by the field and the whole artwork section around it. */
function DropZone({
  id,
  multiple,
  label,
  disabled = false,
  disabledText,
  onFiles,
  children,
}: {
  id: string;
  multiple: boolean;
  label: string;
  disabled?: boolean;
  disabledText?: string;
  onFiles: (files: File[]) => void;
  children?: ReactNode;
}) {
  const input = useRef<HTMLInputElement>(null);
  const [over, setOver] = useState(false);
  const hintId = useId();
  const onDrop = (event: DragEvent<HTMLDivElement>) => {
    event.preventDefault();
    setOver(false);
    if (disabled) return;
    const files = imageFiles(event.dataTransfer.files);
    if (files.length > 0) onFiles(files);
  };
  return (
    <div
      id={id}
      className={['drop-zone', over && 'drop-zone-over', disabled && 'drop-zone-disabled']
        .filter(Boolean)
        .join(' ')}
      tabIndex={-1}
      onDragOver={(event) => {
        if (!event.dataTransfer.types.includes('Files')) return;
        event.preventDefault();
        setOver(true);
      }}
      onDragLeave={() => setOver(false)}
      onDrop={onDrop}
      aria-describedby={hintId}
    >
      <ImagePlus aria-hidden="true" className="drop-zone-icon" />
      <p id={hintId} className="drop-zone-text">
        {disabled && disabledText
          ? disabledText
          : `Drop ${multiple ? 'images' : 'an image'} here or paste from the clipboard.`}
      </p>
      <div className="drop-zone-actions">
        <Button
          size="small"
          variant="secondary"
          icon={<ImagePlus />}
          disabled={disabled}
          onClick={() => input.current?.click()}
        >
          {label}
        </Button>
        {!disabled && children}
      </div>
      <input
        ref={input}
        type="file"
        accept={ACCEPT}
        multiple={multiple}
        hidden
        aria-label={label}
        onChange={(event) => {
          const files = imageFiles(event.target.files);
          event.target.value = '';
          if (files.length > 0) onFiles(files);
        }}
      />
    </div>
  );
}

/**
 * Adds images that a published record of the same type already shows, so the same optimized file is used again
 * without uploading it; review still decides the change. Publication gives the edited record its own use of the image,
 * so a report about it on one record leaves the other record as it is.
 */
function ReuseImagesDialog({
  open,
  type,
  field,
  exclude,
  room,
  onClose,
  onAdd,
}: {
  open: boolean;
  type: RecordType;
  field: string;
  exclude: readonly string[];
  room: number;
  onClose: () => void;
  onAdd: (ids: string[]) => void;
}) {
  return (
    <Dialog
      open={open}
      onClose={onClose}
      title={
        type === 'video'
          ? 'Use published images'
          : `Use a published ${field === 'logoImageId' ? 'logo' : 'portrait'}`
      }
      description={`Choose a published ${typeLabel(type).toLowerCase()} and pick from its images.`}
      size="medium"
    >
      <ReusePicker
        type={type}
        field={field}
        exclude={exclude}
        room={room}
        onCancel={onClose}
        onAdd={onAdd}
      />
    </Dialog>
  );
}

function ReusePicker({
  type,
  field,
  exclude,
  room,
  onCancel,
  onAdd,
}: {
  type: RecordType;
  field: string;
  exclude: readonly string[];
  room: number;
  onCancel: () => void;
  onAdd: (ids: string[]) => void;
}) {
  const [source, setSource] = useState<{ id: string; name: string } | null>(null);
  const [chosen, setChosen] = useState<string[]>([]);
  const record = useQuery({
    queryKey: queryKeys.record(source?.id ?? ''),
    queryFn: ({ signal }) => api.getRecord(source?.id ?? '', signal),
    enabled: source !== null,
  });
  const pickerId = useId();
  const candidates =
    source && record.data
      ? field === GALLERY_FIELD
        ? galleryOf(record.data.document)
        : [singleImageOf(record.data.document, field)].filter((id): id is string => Boolean(id))
      : [];
  const single = room <= 1 && field !== GALLERY_FIELD;
  const toggle = (id: string) =>
    setChosen((current) =>
      current.includes(id)
        ? current.filter((entry) => entry !== id)
        : single
          ? [id]
          : current.length >= room
            ? current
            : [...current, id],
    );
  return (
    <div className="reuse-picker">
      {source ? (
        <p className="row">
          <strong>{source.name}</strong>
          <Button
            size="small"
            variant="quiet"
            onClick={() => {
              setSource(null);
              setChosen([]);
            }}
          >
            Choose another
          </Button>
        </p>
      ) : (
        <LinkPicker
          id={pickerId}
          label={`Search published ${typeLabel(type).toLowerCase()} records`}
          type={type}
          onSelect={(id, name) => setSource({ id, name })}
        />
      )}
      {source && record.isPending && <Spinner size={20} />}
      {source && record.data && candidates.length === 0 && (
        <p className="text-secondary">This record has no published images to use.</p>
      )}
      {candidates.length > 0 && (
        <ul className="reuse-grid" aria-label="Published images">
          {candidates.map((id, index) => {
            const already = exclude.includes(id);
            const selected = chosen.includes(id);
            return (
              <li key={id}>
                <button
                  type="button"
                  className={['reuse-choice', selected && 'reuse-choice-selected']
                    .filter(Boolean)
                    .join(' ')}
                  aria-pressed={selected}
                  disabled={already}
                  onClick={() => toggle(id)}
                  aria-label={`Published image ${(index + 1).toString()}${already ? ', already added' : ''}`}
                >
                  <ArtworkImage
                    id={id}
                    ratio={type === 'video' ? 16 / 9 : type === 'person' ? 3 / 4 : 1}
                  />
                </button>
              </li>
            );
          })}
        </ul>
      )}
      {room <= 0 && field === GALLERY_FIELD && (
        <Notice tone="info">The gallery is full. Remove an image first.</Notice>
      )}
      <div className="dialog-actions-inline">
        <Button variant="secondary" onClick={onCancel}>
          Cancel
        </Button>
        <Button variant="primary" disabled={chosen.length === 0} onClick={() => onAdd(chosen)}>
          {chosen.length > 1 ? `Add ${chosen.length.toString()} images` : 'Add image'}
        </Button>
      </div>
    </div>
  );
}
