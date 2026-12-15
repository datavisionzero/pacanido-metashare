import { useEffect, useRef, useState, type DragEvent, type ReactNode } from 'react';
import { FileVideo } from 'lucide-react';
import { Button } from '../../components';
import {
  computeOshash,
  OSHASH_MIN_BYTES,
  OshashError,
  readLocalDetails,
  type LocalFileDetails,
} from '../../lib/oshash';
import './Identify.css';

export interface LocalFileResult {
  oshash: string;
  details: LocalFileDetails;
}

/**
 * Fills a file version from a local file: the browser calculates the OSHash and reads what it can
 * of size, resolution, and duration. Nothing is sent; the caller decides what to keep. Files can
 * also be dropped on the wrapped area.
 */
export function LocalFileHash({
  onResult,
  children,
  label = 'Read from a file',
}: {
  onResult: (result: LocalFileResult) => void;
  /** The area that also accepts a dropped file, usually the version's fields. */
  children?: ReactNode;
  label?: string;
}) {
  const input = useRef<HTMLInputElement>(null);
  const controller = useRef<AbortController | null>(null);
  const [state, setState] = useState<'idle' | 'reading' | 'too_small' | 'unreadable'>('idle');

  useEffect(() => () => controller.current?.abort(), []);

  const read = (file: File) => {
    controller.current?.abort();
    const current = new AbortController();
    controller.current = current;
    setState('reading');
    void (async () => {
      try {
        const oshash = await computeOshash(file, { signal: current.signal });
        const details = await readLocalDetails(file);
        if (current.signal.aborted) return;
        setState('idle');
        onResult({ oshash, details });
      } catch (error) {
        if (current.signal.aborted) return;
        setState(error instanceof OshashError ? error.reason : 'unreadable');
      }
    })();
  };

  const drop = (event: DragEvent<HTMLDivElement>) => {
    const file = event.dataTransfer.files[0];
    if (!file) return;
    event.preventDefault();
    read(file);
  };

  return (
    <div
      className="local-file-hash"
      onDragOver={(event) => {
        if (event.dataTransfer.types.includes('Files')) event.preventDefault();
      }}
      onDrop={drop}
    >
      {children}
      <div className="local-file-hash-action">
        <Button
          size="small"
          variant="secondary"
          icon={<FileVideo />}
          loading={state === 'reading'}
          onClick={() => input.current?.click()}
        >
          {label}
        </Button>
        <input
          ref={input}
          type="file"
          accept="video/*,.mkv,.avi,.mp4,.m4v,.mov,.wmv,.webm,.ts,.mpg,.mpeg"
          className="visually-hidden"
          tabIndex={-1}
          aria-label={`${label}: video file`}
          onChange={(event) => {
            const file = event.target.files?.[0];
            event.target.value = '';
            if (file) read(file);
          }}
        />
        <span className="text-meta" role="status">
          {state === 'reading'
            ? 'Calculating…'
            : state === 'too_small'
              ? `The file is smaller than ${OSHASH_MIN_BYTES.toLocaleString('en-US')} bytes, so it has no OSHash.`
              : state === 'unreadable'
                ? 'The file could not be read. Try another copy.'
                : 'The file stays on this device. Only its fingerprint is used.'}
        </span>
      </div>
    </div>
  );
}
