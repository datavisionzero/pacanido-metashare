import { useCallback, useEffect, useRef, useState } from 'react';

/** The default delay after the last change before the editor saves on its own. */
export const AUTOSAVE_DELAY_MS = 5_000;

/**
 * What the member sees: `idle` before anything is saved or changed, `unsaved` while changes wait,
 * `saving` during a request, `saved` once the server confirmed the latest content, `failed` after
 * a failed save, and `paused` while a conflict with another tab needs attention.
 */
export type SaveStatus = 'idle' | 'unsaved' | 'saving' | 'saved' | 'failed' | 'paused';

export interface AutosaveOptions {
  /** The current content, serialized. Every change of this value restarts the timer. */
  content: string;
  /** Whether the content differs from what the server last confirmed and is worth saving. */
  dirty: boolean;
  /** Whether the server has confirmed any content yet. */
  everSaved: boolean;
  /**
   * Saves the current content. Resolves true when the server confirmed it, false when the save
   * failed or was set aside (for example by a conflict that pauses autosave).
   */
  save: () => Promise<boolean>;
  /** Stops automatic saves, for example while a conflict is open. Manual saves still run. */
  paused?: boolean;
  delayMs?: number;
}

export interface Autosave {
  status: SaveStatus;
  /** Saves now, for Save as Draft and Ctrl+S. Resolves like `save`. */
  saveNow: () => Promise<boolean>;
  /** Whether a save request is in flight. */
  saving: boolean;
}

/**
 * Saves automatically five seconds after the last change. Each change restarts the timer. A save
 * requested while another is in flight runs right after it. The status reads `saved` only when
 * the confirmed content is the latest content, so a change made during a save stays `unsaved`.
 */
export function useAutosave({
  content,
  dirty,
  everSaved,
  save,
  paused = false,
  delayMs = AUTOSAVE_DELAY_MS,
}: AutosaveOptions): Autosave {
  const [saving, setSaving] = useState(false);
  const [failedContent, setFailedContent] = useState<string | null>(null);
  const inFlight = useRef<Promise<boolean> | null>(null);
  const queued = useRef(false);
  const saveRef = useRef(save);
  const dirtyRef = useRef(dirty);
  const pausedRef = useRef(paused);
  useEffect(() => {
    saveRef.current = save;
    dirtyRef.current = dirty;
    pausedRef.current = paused;
  });

  const run = useCallback((): Promise<boolean> => {
    if (inFlight.current) {
      // Save again once the current request is done, with whatever the content is by then.
      queued.current = true;
      return inFlight.current.then(() => run());
    }
    queued.current = false;
    setSaving(true);
    setFailedContent(null);
    const contentAtStart = contentRef.current;
    const request = saveRef.current().then(
      (confirmed) => {
        if (!confirmed) setFailedContent(contentAtStart);
        return confirmed;
      },
      () => {
        setFailedContent(contentAtStart);
        return false;
      },
    );
    inFlight.current = request;
    void request.finally(() => {
      inFlight.current = null;
      setSaving(false);
    });
    return request;
  }, []);

  const contentRef = useRef(content);
  useEffect(() => {
    contentRef.current = content;
  });

  // Restart the timer on every change while there is something to save.
  useEffect(() => {
    if (!dirty || paused) return;
    const timer = setTimeout(() => {
      if (dirtyRef.current && !pausedRef.current) void run();
    }, delayMs);
    return () => clearTimeout(timer);
  }, [content, dirty, paused, delayMs, run]);

  let status: SaveStatus;
  if (paused) status = 'paused';
  else if (saving) status = 'saving';
  else if (failedContent !== null && failedContent === content && dirty) status = 'failed';
  else if (dirty) status = 'unsaved';
  else if (everSaved) status = 'saved';
  else status = 'idle';

  return { status, saveNow: run, saving };
}
