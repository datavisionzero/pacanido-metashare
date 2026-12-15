import { useState, type ReactNode } from 'react';
import { Link } from 'react-router';
import { Film } from 'lucide-react';
import './RecordCard.css';

interface RecordCardProps {
  to: string;
  /** Router state for the link, for example where "Back to results" returns to. */
  state?: unknown;
  title: string;
  /** Artwork URL. A missing or broken image keeps the card and its title link readable. */
  imageUrl?: string | null;
  /** Secondary context such as studio and release date, joined with dots. */
  meta?: readonly ReactNode[];
  /** A count shown to the right of the title, for example file versions. */
  count?: { value: number; label: string; icon?: ReactNode };
  /** The record shown, as `data-record-id`, so a list can return to it. */
  recordId?: string;
  /** The image frame: wide for video covers, portrait for people, square for studio logos. */
  shape?: 'wide' | 'portrait' | 'square';
  /** The icon shown without an image. */
  placeholder?: ReactNode;
}

/** A compact grid card. The title link covers the card so the whole card is clickable. */
export function RecordCard({
  to,
  state,
  title,
  imageUrl,
  meta = [],
  count,
  recordId,
  shape = 'wide',
  placeholder,
}: RecordCardProps) {
  const [failed, setFailed] = useState(false);
  const showImage = Boolean(imageUrl) && !failed;
  const visibleMeta = meta.filter((item) => item !== null && item !== undefined && item !== '');

  return (
    <article className="record-card" data-record-id={recordId}>
      <div
        className={
          shape === 'wide' ? 'record-card-cover' : `record-card-cover record-card-${shape}`
        }
      >
        {showImage ? (
          <img
            src={imageUrl ?? undefined}
            alt=""
            loading="lazy"
            decoding="async"
            onError={() => setFailed(true)}
          />
        ) : (
          (placeholder ?? <Film aria-hidden="true" className="record-card-placeholder" />)
        )}
      </div>
      <div className="record-card-title-row">
        <h3 className="record-card-title">
          <Link to={to} state={state} className="record-card-link">
            {title}
          </Link>
        </h3>
        {count && (
          <span className="record-card-count" title={count.label} aria-label={count.label}>
            {count.icon}
            {count.value}
          </span>
        )}
      </div>
      {visibleMeta.length > 0 && (
        <p className="record-card-meta">
          {visibleMeta.map((item, index) => (
            <span key={index}>
              {index > 0 && (
                <span className="record-card-dot" aria-hidden="true">
                  ·
                </span>
              )}
              {item}
            </span>
          ))}
        </p>
      )}
    </article>
  );
}

/** The responsive grid for record cards: four columns on desktop, two on phones. */
export function RecordGrid({ children }: { children: ReactNode }) {
  return <div className="record-grid">{children}</div>;
}
