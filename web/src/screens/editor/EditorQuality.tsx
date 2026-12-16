import type { PreviewMessage, ProposalItem } from '../../api';
import { itemTitle } from '../../lib/proposal';
import { QualityMessages } from '../contributions/QualityMessages';

interface EditorQualityProps {
  /** The last check of the proposal, or nothing before the first one. */
  quality?: {
    warnings?: readonly PreviewMessage[] | null;
    improvements?: readonly PreviewMessage[] | null;
  } | null;
  items: readonly ProposalItem[];
}

/**
 * Requirement warnings and optional improvements in the editor while the member works, not only after Preview
 * (vision: "Warnings are visible in the editor, API preview, and review comparison"). They follow the last saved or
 * checked content and never block saving.
 */
export function EditorQuality({ quality, items }: EditorQualityProps) {
  const warnings = quality?.warnings ?? [];
  const improvements = quality?.improvements ?? [];
  const titleOf = (ref: string) => {
    const item = items.find((entry) => entry.ref === ref);
    return item ? itemTitle(item) || 'Untitled' : null;
  };
  return (
    <div className="editor-quality stack" aria-live="polite">
      {(warnings.length > 0 || improvements.length > 0) && (
        <QualityMessages warnings={warnings} improvements={improvements} titleOf={titleOf} />
      )}
    </div>
  );
}
