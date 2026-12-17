import { useEffect, useId, useRef, type ReactNode } from 'react';
import { X } from 'lucide-react';
import { Button } from './Button';
import { IconButton } from './IconButton';
import { Notice } from './Notice';
import './Dialog.css';

export interface DialogProps {
  open: boolean;
  /** Omit for results that require an explicit Done action. */
  onClose?: () => void;
  title: ReactNode;
  description?: ReactNode;
  children?: ReactNode;
  /** Actions shown at the bottom, usually a cancel and a confirm button. */
  footer?: ReactNode;
  size?: 'small' | 'medium' | 'large';
  /** Navigation opens at the start edge, forms and filters at the end edge. */
  placement?: 'center' | 'start' | 'end';
  /** When false, Escape and the close button are disabled, for example during a request. */
  dismissible?: boolean;
  className?: string;
}

/**
 * A modal dialog built on the native <dialog> element. Focus moves into the dialog on open and
 * returns to the element that opened it on close. Escape closes it unless it is not dismissible.
 */
export function Dialog({ open, ...props }: DialogProps) {
  if (!open) return null;
  return <OpenDialog {...props} />;
}

function OpenDialog({
  onClose,
  title,
  description,
  children,
  footer,
  size = 'medium',
  placement = 'center',
  dismissible = true,
  className,
}: Omit<DialogProps, 'open'>) {
  const ref = useRef<HTMLDialogElement>(null);
  const titleId = useId();
  const descriptionId = useId();
  const onCloseRef = useRef(onClose);
  const dismissibleRef = useRef(dismissible);

  useEffect(() => {
    onCloseRef.current = onClose;
    dismissibleRef.current = dismissible;
  });

  useEffect(() => {
    const dialog = ref.current;
    if (!dialog) return;
    const opener = document.activeElement instanceof HTMLElement ? document.activeElement : null;

    if (typeof dialog.showModal === 'function') {
      if (!dialog.open) dialog.showModal();
    } else {
      dialog.setAttribute('open', '');
    }

    const autofocus = dialog.querySelector<HTMLElement>('[autofocus], [data-autofocus]');
    (autofocus ?? dialog).focus();

    const onCancel = (event: Event) => {
      event.preventDefault();
      if (dismissibleRef.current) onCloseRef.current?.();
    };
    const onKeyDown = (event: KeyboardEvent) => {
      // jsdom and older browsers without native cancel events.
      if (event.key === 'Escape' && typeof dialog.showModal !== 'function') onCancel(event);
    };
    dialog.addEventListener('cancel', onCancel);
    dialog.addEventListener('keydown', onKeyDown);

    return () => {
      dialog.removeEventListener('cancel', onCancel);
      dialog.removeEventListener('keydown', onKeyDown);
      if (typeof dialog.close === 'function' && dialog.open) dialog.close();
      if (opener?.isConnected) opener.focus();
    };
  }, []);

  return (
    <dialog
      ref={ref}
      tabIndex={-1}
      className={['dialog', `dialog-${size}`, `dialog-${placement}`, className]
        .filter(Boolean)
        .join(' ')}
      aria-labelledby={titleId}
      aria-describedby={description ? descriptionId : undefined}
      onClick={(event) => {
        // A click on the backdrop targets the dialog element itself.
        if (event.target === ref.current && dismissible) onClose?.();
      }}
    >
      <div className="dialog-body">
        <div className="dialog-header">
          <h2 id={titleId}>{title}</h2>
          {onClose && (
            <IconButton
              label="Close"
              icon={<X />}
              onClick={onClose}
              disabled={!dismissible}
              tooltip="end"
            />
          )}
        </div>
        {description && (
          <div className="dialog-description" id={descriptionId}>
            {description}
          </div>
        )}
        {children}
        {footer && <div className="dialog-footer">{footer}</div>}
      </div>
    </dialog>
  );
}

export interface ConfirmDialogProps {
  open: boolean;
  title: ReactNode;
  /** The affected names and the consequence of the action. */
  children: ReactNode;
  confirmLabel: string;
  onConfirm: () => void;
  onCancel: () => void;
  pending?: boolean;
  /** An error from the last attempt, shown inside the dialog. */
  error?: string | null;
  tone?: 'danger' | 'primary';
}

/** Confirms a consequential action. The confirm button prevents duplicate submission. */
export function ConfirmDialog({
  open,
  title,
  children,
  confirmLabel,
  onConfirm,
  onCancel,
  pending = false,
  error,
  tone = 'danger',
}: ConfirmDialogProps) {
  return (
    <Dialog
      open={open}
      onClose={onCancel}
      title={title}
      size="small"
      dismissible={!pending}
      footer={
        <>
          <Button variant="secondary" onClick={onCancel} disabled={pending} data-autofocus>
            Cancel
          </Button>
          <Button variant={tone} onClick={onConfirm} loading={pending}>
            {confirmLabel}
          </Button>
        </>
      }
    >
      <div className="dialog-text">{children}</div>
      {error && <Notice tone="danger">{error}</Notice>}
    </Dialog>
  );
}
