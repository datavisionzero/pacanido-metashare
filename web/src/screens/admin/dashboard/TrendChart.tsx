import { useEffect, useRef, useState, type PointerEvent } from 'react';
import { formatCalendarDate } from '../../../lib/format';
import { niceMax } from './dashboardFormat';

export interface TrendChartProps {
  /** Short heading above the chart, such as "API requests". */
  title: string;
  /** The headline: a total or the latest value, already formatted. */
  headline: string;
  /** What the headline means, such as "in 30 days". */
  headlineNote?: string;
  /** UTC calendar days (YYYY-MM-DD), oldest first. */
  days: readonly string[];
  /** One value per day; null leaves a gap (no data for that day). */
  values: readonly (number | null)[];
  format: (value: number) => string;
  /** Bars for daily counts, a line for running totals and rates. Bars become a line beyond 31 days. */
  kind: 'bar' | 'line';
  /** The upper end of the value axis, for example 1 for a rate. */
  max?: number;
}

const HEIGHT = 132;
const PAD_TOP = 10;
const PAD_BOTTOM = 22;
const PAD_LEFT = 44;
const PAD_RIGHT = 8;

function useWidth<T extends HTMLElement>() {
  const ref = useRef<T>(null);
  const [width, setWidth] = useState(560);
  useEffect(() => {
    const element = ref.current;
    if (!element || typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(([entry]) => {
      if (entry) setWidth(Math.max(200, Math.round(entry.contentRect.width)));
    });
    observer.observe(element);
    return () => observer.disconnect();
  }, []);
  return [ref, width] as const;
}

/**
 * A small single-series chart of one measure per UTC day, in plain SVG. Each chart has its own axis; measures of
 * different scale go into separate charts. Hovering shows the day and its value. The dashboard offers a table of the
 * same numbers.
 */
export function TrendChart({
  title,
  headline,
  headlineNote,
  days,
  values,
  format,
  kind,
  max,
}: TrendChartProps) {
  const [ref, width] = useWidth<HTMLDivElement>();
  const [hover, setHover] = useState<number | null>(null);
  const count = values.length;
  const present = values.filter((v): v is number => v !== null);
  const top = max ?? niceMax(Math.max(0, ...present));
  const plotWidth = width - PAD_LEFT - PAD_RIGHT;
  const plotHeight = HEIGHT - PAD_TOP - PAD_BOTTOM;
  const bars = kind === 'bar' && count <= 31;
  const slot = plotWidth / Math.max(1, count);
  const x = (i: number) =>
    PAD_LEFT +
    (bars ? slot * (i + 0.5) : count <= 1 ? plotWidth / 2 : (plotWidth * i) / (count - 1));
  const y = (v: number) => PAD_TOP + plotHeight - (Math.min(v, top) / top) * plotHeight;
  const baseline = PAD_TOP + plotHeight;

  // Line segments break at days without data.
  const segments: string[] = [];
  let current = '';
  values.forEach((v, i) => {
    if (v === null) {
      if (current) segments.push(current);
      current = '';
      return;
    }
    current += `${current ? 'L' : 'M'}${x(i).toFixed(1)},${y(v).toFixed(1)}`;
  });
  if (current) segments.push(current);

  const onPointerMove = (event: PointerEvent<SVGSVGElement>) => {
    const box = event.currentTarget.getBoundingClientRect();
    const px = event.clientX - box.left - PAD_LEFT;
    const index = bars
      ? Math.floor(px / slot)
      : Math.round((px / Math.max(1, plotWidth)) * (count - 1));
    setHover(Math.min(count - 1, Math.max(0, index)));
  };

  const hoverValue = hover === null ? undefined : values[hover];
  const barWidth = Math.max(2, Math.min(24, slot - 2));
  const ticks = [0, top / 2, top];

  return (
    <figure className="trend-chart">
      <figcaption className="trend-chart-heading">
        <span className="trend-chart-title">{title}</span>
        <span className="trend-chart-headline">
          {headline}
          {headlineNote && <span className="text-meta"> {headlineNote}</span>}
        </span>
      </figcaption>
      <div className="trend-chart-plot" ref={ref}>
        <svg
          width={width}
          height={HEIGHT}
          role="img"
          aria-label={`${title}: ${headline}${headlineNote ? ` ${headlineNote}` : ''}`}
          onPointerMove={onPointerMove}
          onPointerLeave={() => setHover(null)}
        >
          {ticks.map((tick) => (
            <g key={tick}>
              <line
                className="trend-chart-grid"
                x1={PAD_LEFT}
                x2={width - PAD_RIGHT}
                y1={y(tick)}
                y2={y(tick)}
              />
              <text className="trend-chart-axis" x={PAD_LEFT - 6} y={y(tick) + 4} textAnchor="end">
                {format(tick)}
              </text>
            </g>
          ))}
          {bars
            ? values.map((v, i) =>
                v === null || v <= 0 ? null : (
                  <path
                    key={days[i]}
                    className={hover === i ? 'trend-chart-bar is-active' : 'trend-chart-bar'}
                    d={barPath(x(i) - barWidth / 2, y(v), barWidth, baseline)}
                  />
                ),
              )
            : segments.map((d) => <path key={d} className="trend-chart-line" d={d} />)}
          {!bars &&
            values.map((v, i) =>
              // A day whose neighbours have no data draws no line, so it gets a dot of its own.
              v !== null && (values[i - 1] ?? null) === null && (values[i + 1] ?? null) === null ? (
                <circle
                  key={days[i]}
                  className="trend-chart-dot"
                  data-testid="trend-chart-point"
                  cx={x(i)}
                  cy={y(v)}
                  r={4}
                />
              ) : null,
            )}
          {hover !== null && (
            <g>
              <line
                className="trend-chart-crosshair"
                x1={x(hover)}
                x2={x(hover)}
                y1={PAD_TOP}
                y2={baseline}
              />
              {!bars && hoverValue !== null && hoverValue !== undefined && (
                <circle className="trend-chart-dot" cx={x(hover)} cy={y(hoverValue)} r={4} />
              )}
            </g>
          )}
          <text className="trend-chart-axis" x={PAD_LEFT} y={HEIGHT - 6}>
            {formatCalendarDate(days[0])}
          </text>
          <text className="trend-chart-axis" x={width - PAD_RIGHT} y={HEIGHT - 6} textAnchor="end">
            {formatCalendarDate(days[count - 1])}
          </text>
        </svg>
        {hover !== null && (
          <div
            className="trend-chart-tooltip"
            role="status"
            style={{ left: Math.min(Math.max(x(hover), 70), width - 70) }}
          >
            <span className="text-meta">{formatCalendarDate(days[hover])}</span>
            <strong>
              {hoverValue === null || hoverValue === undefined ? 'No data' : format(hoverValue)}
            </strong>
          </div>
        )}
      </div>
    </figure>
  );
}

/** A bar with a 4 px rounded top anchored to the baseline. */
function barPath(left: number, top: number, width: number, baseline: number): string {
  const r = Math.min(4, width / 2, (baseline - top) / 2);
  return `M${left},${baseline}V${top + r}Q${left},${top} ${left + r},${top}H${left + width - r}Q${left + width},${top} ${left + width},${top + r}V${baseline}Z`;
}
