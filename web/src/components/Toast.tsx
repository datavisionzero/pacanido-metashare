import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { X } from 'lucide-react';
import { IconButton } from './IconButton';
import { ToastContext, type ToastOptions } from './toastContext';
import './Toast.css';

interface ToastEntry extends Required<Pick<ToastOptions, 'message' | 'tone'>> {
  id: number;
}

const TOAST_DURATION_MS = 6000;
const MAX_TOASTS = 3;

/**
 * Provides useToast(). Toasts confirm completed actions and disappear after a few seconds; errors that need action stay
 * inline, and an error shown as a toast stays until dismissed.
 */
export function ToastProvider({ children }: { children: ReactNode }) {
  const [toasts, setToasts] = useState<ToastEntry[]>([]);
  const nextId = useRef(1);

  const dismiss = useCallback((id: number) => {
    setToasts((current) => current.filter((toast) => toast.id !== id));
  }, []);

  const show = useCallback((options: ToastOptions) => {
    const id = nextId.current++;
    setToasts((current) => {
      // At most three at a time. Confirmations make room first, so a new toast never pushes an error out of sight.
      const next = [...current, { id, message: options.message, tone: options.tone ?? 'success' }];
      while (next.length > MAX_TOASTS) {
        const confirmation = next.findIndex((toast) => toast.tone !== 'danger');
        next.splice(confirmation === -1 ? 0 : confirmation, 1);
      }
      return next;
    });
  }, []);

  const value = useMemo(() => ({ show }), [show]);

  return (
    <ToastContext.Provider value={value}>
      {children}
      <div className="toast-region" aria-live="polite" aria-relevant="additions">
        {toasts.map((toast) => (
          <ToastItem key={toast.id} toast={toast} onDismiss={dismiss} />
        ))}
      </div>
    </ToastContext.Provider>
  );
}

function ToastItem({ toast, onDismiss }: { toast: ToastEntry; onDismiss: (id: number) => void }) {
  // Confirmations fade out; an error stays until the member dismisses it (vision: "Keep errors and decisions visible
  // until resolved or dismissed").
  const persistent = toast.tone === 'danger';
  useEffect(() => {
    if (persistent) return undefined;
    const timer = window.setTimeout(() => onDismiss(toast.id), TOAST_DURATION_MS);
    return () => window.clearTimeout(timer);
  }, [toast.id, onDismiss, persistent]);

  return (
    <div className={`toast toast-${toast.tone}`}>
      <span className="toast-message">{toast.message}</span>
      <IconButton
        label="Dismiss"
        icon={<X />}
        size="small"
        tooltip="top"
        onClick={() => onDismiss(toast.id)}
      />
    </div>
  );
}
