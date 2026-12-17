import { useEffect, useId, useRef, useState, type ReactNode, type SubmitEvent } from 'react';
import { Button } from './Button';
import { ConfirmDialog, Dialog } from './Dialog';

interface FormPanelProps {
  title: string;
  children: ReactNode;
  submitLabel: string;
  pending: boolean;
  /** Committed changes from controls outside the form, such as a date popover. */
  hasChanges?: boolean;
  onSubmit: (event: SubmitEvent) => void;
  onClose: () => void;
}

/** Mount for one editing session. Closing a changed form requires an explicit discard. */
export function FormPanel({
  title,
  children,
  submitLabel,
  pending,
  hasChanges = false,
  onSubmit,
  onClose,
}: FormPanelProps) {
  const formId = useId();
  const form = useRef<HTMLFormElement>(null);
  const [changed, setChanged] = useState(false);
  const [confirming, setConfirming] = useState(false);
  const close = () => (changed || hasChanges ? setConfirming(true) : onClose());

  // The submit button stays visible even when the server rejects an offscreen field.
  useEffect(() => {
    if (pending) return;
    const error = form.current?.querySelector('.field-error, [role="alert"]');
    if (typeof error?.scrollIntoView === 'function') error.scrollIntoView({ block: 'center' });
  }, [pending]);

  return (
    <>
      <Dialog
        open
        title={title}
        placement="end"
        onClose={close}
        dismissible={!pending}
        footer={
          <>
            <Button onClick={close} disabled={pending}>
              Cancel
            </Button>
            <Button variant="primary" type="submit" form={formId} loading={pending}>
              {submitLabel}
            </Button>
          </>
        }
      >
        <form
          ref={form}
          id={formId}
          className="panel-content"
          inert={pending}
          noValidate
          onChange={() => setChanged(true)}
          onSubmit={onSubmit}
        >
          {children}
        </form>
      </Dialog>
      <ConfirmDialog
        open={confirming}
        title="Discard changes?"
        confirmLabel="Discard"
        onConfirm={onClose}
        onCancel={() => setConfirming(false)}
      >
        Your changes to “{title}” will be lost.
      </ConfirmDialog>
    </>
  );
}

/** One-time results stay visible until Done, even after Escape or a backdrop click. */
export function OneTimePanel({
  title,
  children,
  onDone,
}: {
  title: string;
  children: ReactNode;
  onDone: () => void;
}) {
  return (
    <Dialog
      open
      placement="end"
      title={title}
      footer={
        <Button variant="primary" onClick={onDone}>
          Done
        </Button>
      }
    >
      <div className="panel-content">{children}</div>
    </Dialog>
  );
}
