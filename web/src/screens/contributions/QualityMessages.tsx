import type { PreviewMessage } from '../../api';
import { Notice } from '../../components';
import { fieldLabel } from '../../lib/records';

interface QualityMessagesProps {
  /** Requirement warnings and other non-blocking messages. */
  warnings?: readonly PreviewMessage[] | null;
  /** Optional ways to make a record more complete. */
  improvements?: readonly PreviewMessage[] | null;
  /** The title of an affected record, by reference. */
  titleOf: (ref: string) => string | null | undefined;
  warningsTitle?: string;
}

/**
 * Requirement warnings and optional improvements, kept apart: a warning names something the share asks for, an
 * improvement only suggests one. Neither blocks publication.
 */
export function QualityMessages({
  warnings,
  improvements,
  titleOf,
  warningsTitle = 'Requirement warnings',
}: QualityMessagesProps) {
  return (
    <>
      {warnings && warnings.length > 0 && (
        <Notice tone="warning" title={warningsTitle}>
          <MessageList messages={warnings} titleOf={titleOf} />
        </Notice>
      )}
      {improvements && improvements.length > 0 && (
        <Notice tone="info" title="Optional improvements">
          <MessageList messages={improvements} titleOf={titleOf} />
          <p className="text-meta">These suggestions never block publication.</p>
        </Notice>
      )}
    </>
  );
}

function MessageList({
  messages,
  titleOf,
}: {
  messages: readonly PreviewMessage[];
  titleOf: (ref: string) => string | null | undefined;
}) {
  return (
    <ul className="message-list">
      {messages.map((message, index) => {
        const title = message.ref ? titleOf(message.ref) : null;
        return (
          <li key={`${message.code}-${message.ref ?? ''}-${message.field ?? ''}-${index}`}>
            {title && <strong>{title}: </strong>}
            {message.field && <span className="text-meta">{fieldLabel(message.field)} · </span>}
            {message.message}
          </li>
        );
      })}
    </ul>
  );
}
