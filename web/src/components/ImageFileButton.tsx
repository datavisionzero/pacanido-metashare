import { useRef, type ReactNode } from 'react';
import { ACCEPTED_IMAGE_TYPES, checkImageFile } from '../api/images';
import { Button, type ButtonProps } from './Button';

export interface ImageFileButtonProps extends Omit<ButtonProps, 'onClick' | 'children'> {
  children: ReactNode;
  /** A file that passed the client-side checks. The server still decides. */
  onFile: (file: File) => void;
  /** A file refused before sending, with the reason. */
  onRejected: (message: string) => void;
  /** The accessible name of the hidden file input. */
  inputLabel: string;
}

/** A button that chooses one image file and checks its type and size before anything is sent. */
export function ImageFileButton({
  children,
  onFile,
  onRejected,
  inputLabel,
  ...button
}: ImageFileButtonProps) {
  const input = useRef<HTMLInputElement>(null);
  return (
    <>
      <Button {...button} onClick={() => input.current?.click()}>
        {children}
      </Button>
      <input
        ref={input}
        type="file"
        accept={ACCEPTED_IMAGE_TYPES.join(',')}
        hidden
        aria-label={inputLabel}
        onChange={(event) => {
          const file = event.target.files?.[0];
          event.target.value = '';
          if (!file) return;
          const problem = checkImageFile(file);
          if (problem) onRejected(problem);
          else onFile(file);
        }}
      />
    </>
  );
}
