import { useId, useLayoutEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { CalendarDays, ChevronDown, ChevronLeft, ChevronRight, X } from 'lucide-react';
import {
  addDays,
  calendarGrid,
  calendarToday,
  dateError,
  describeDates,
  isDay,
  monthStart,
  parseDay,
  shortcuts,
  type DateRange,
} from '../lib/calendar';
import { formatCalendarDate } from '../lib/format';
import { Button } from './Button';
import { FormField, type FormFieldProps } from './Field';
import './DateField.css';

type DateFieldProps = Omit<FormFieldProps, 'children' | 'id' | 'label' | 'counter'> & {
  id?: string;
  label: string;
  utc?: boolean;
} & (
    | { range: true; value: DateRange; onChange: (value: DateRange) => void }
    | {
        range?: false;
        value: string;
        onChange: (value: string) => void;
        min?: 'today' | 'tomorrow';
        required?: boolean;
      }
  );

export function DateField(props: DateFieldProps) {
  const generated = useId();
  const { id = generated, label, optional, hint, error, help, className, utc } = props;
  const [picker, setPicker] = useState<{ anchor: HTMLButtonElement; draft: DateRange } | null>(
    null,
  );
  const value = props.range ? props.value : { from: props.value, until: '' };
  const preview = picker && !dateError(picker.draft, '', false) ? picker.draft : value;
  const description = [hint && id + '-hint', error && id + '-error'].filter(Boolean).join(' ');
  return (
    <FormField
      id={id}
      label={label}
      optional={optional}
      hint={hint}
      help={help}
      error={error}
      className={className}
    >
      <button
        type="button"
        className="input date-trigger"
        id={id}
        aria-haspopup="dialog"
        aria-expanded={!!picker}
        aria-invalid={!!error}
        aria-describedby={description || undefined}
        onClick={(event) => setPicker({ anchor: event.currentTarget, draft: value })}
      >
        <CalendarDays aria-hidden="true" />
        <span>{describeDates(preview, !!props.range)}</span>
        {utc && <small>UTC</small>}
        <ChevronDown aria-hidden="true" />
      </button>
      {picker &&
        createPortal(
          <DatePopover
            anchor={picker.anchor}
            field={props}
            draft={picker.draft}
            setDraft={(draft) => setPicker({ ...picker, draft })}
            close={() => setPicker(null)}
          />,
          document.body,
        )}
    </FormField>
  );
}

// The browser's top layer keeps the picker above scrolling filter panels and other dialogs.
function useAnchoredDialog(anchor: HTMLButtonElement) {
  const ref = useRef<HTMLDialogElement>(null);
  useLayoutEffect(() => {
    const dialog = ref.current;
    if (!dialog) return;
    if (typeof dialog.showModal === 'function') dialog.showModal();
    else dialog.open = true;
    const position = () => {
      const rect = anchor.getBoundingClientRect();
      const { width, height } = dialog.getBoundingClientRect();
      const gap = 8;
      const right = window.innerWidth - width - gap;
      const bottom = window.innerHeight - height - gap;
      const x = rect.left <= right ? rect.left : rect.right - width;
      const y =
        rect.bottom + gap <= bottom || rect.top < height + gap * 2
          ? rect.bottom + gap
          : rect.top - height - gap;
      dialog.style.left = `${Math.max(gap, Math.min(x, right))}px`;
      dialog.style.top = `${Math.max(gap, Math.min(y, bottom))}px`;
    };
    position();
    dialog.focus({ preventScroll: true });
    const observer = typeof ResizeObserver === 'function' ? new ResizeObserver(position) : null;
    observer?.observe(dialog);
    window.addEventListener('resize', position);
    window.addEventListener('scroll', position, true);
    return () => {
      observer?.disconnect();
      window.removeEventListener('resize', position);
      window.removeEventListener('scroll', position, true);
      if (typeof dialog.close === 'function') dialog.close();
      anchor.focus({ preventScroll: true });
    };
  }, [anchor]);
  return ref;
}

function DatePopover({
  anchor,
  field,
  draft,
  setDraft,
  close,
}: {
  anchor: HTMLButtonElement;
  field: DateFieldProps;
  draft: DateRange;
  setDraft: (draft: DateRange) => void;
  close: () => void;
}) {
  const ref = useAnchoredDialog(anchor);
  const [today] = useState(() => calendarToday(field.utc));
  const [active, setActive] = useState<keyof DateRange>('from');
  const range = !!field.range;
  const required = !field.range && !!field.required;
  const limit = field.range ? undefined : field.min;
  const min = limit === 'tomorrow' ? addDays(today, 1) : limit ? today : '';
  const [month, setMonth] = useState(() =>
    monthStart([draft.from, draft.until].find(isDay) ?? (min || today)),
  );
  const error = dateError(draft, min, required);
  const options = shortcuts(today, range, !!min).filter((option) => option.from >= min);
  const selected = options.find(
    (option) => option.from === draft.from && option.until === draft.until,
  );
  const commit = () => {
    if (error) return;
    if (field.range) field.onChange(draft);
    else field.onChange(draft.from);
    close();
  };
  const edit = (key: keyof DateRange, value: string) => {
    setDraft({ ...draft, [key]: value });
    setActive(key);
    if (isDay(value) && value >= min) setMonth(monthStart(value));
  };
  const choose = (day: string) => {
    // A click after the old end starts a fresh range. Never silently reorder typed bounds.
    if (range && active === 'from' && day > draft.until) setDraft({ from: day, until: '' });
    else setDraft({ ...draft, [active]: day });
    setMonth(monthStart(day));
    if (range) setActive(active === 'from' ? 'until' : 'from');
  };
  const exact = (key: keyof DateRange, label: string) => (
    <div className="date-exact">
      <label htmlFor={anchor.id + '-' + key}>{label}</label>
      <div className={active === key ? 'date-slot date-active' : 'date-slot'}>
        <input
          id={anchor.id + '-' + key}
          value={draft[key]}
          placeholder="YYYY-MM-DD"
          autoComplete="off"
          onFocus={() => {
            setActive(key);
            if (isDay(draft[key]) && draft[key] >= min) setMonth(monthStart(draft[key]));
          }}
          onChange={(event) => edit(key, event.target.value)}
          onKeyDown={(event) => {
            if (event.key === 'Enter') {
              event.preventDefault();
              commit();
            }
          }}
        />
        {range && draft[key] && (
          <button type="button" aria-label={'Clear ' + label} onClick={() => edit(key, '')}>
            <X />
          </button>
        )}
      </div>
    </div>
  );
  return (
    <dialog
      ref={ref}
      className="date-popover"
      tabIndex={-1}
      aria-label={field.label}
      onChange={(event) => event.stopPropagation()}
      onCancel={(event) => {
        event.preventDefault();
        close();
      }}
      onKeyDown={(event) => {
        if (event.key === 'Escape') {
          event.preventDefault();
          event.stopPropagation();
          close();
        }
      }}
      onClick={(event) => {
        if (event.target === event.currentTarget) close();
      }}
    >
      <div className="date-body">
        <div className="date-presets">
          {options.map((option) => (
            <button
              type="button"
              key={option.label}
              aria-pressed={option === selected}
              aria-label={option.label}
              onClick={() => {
                setDraft({ from: option.from, until: option.until });
                setMonth(monthStart(option.until || option.from));
                setActive('from');
              }}
            >
              {option.label}
              <small>{describeDates(option, range)}</small>
            </button>
          ))}
        </div>
        <div className="date-details">
          <div className="date-inputs">
            {exact('from', range ? 'From' : 'Exact date')}
            {range && exact('until', 'Until')}
          </div>
          <Calendar
            month={month}
            today={today}
            min={min}
            draft={draft}
            choose={choose}
            setMonth={setMonth}
          />
        </div>
      </div>
      <div className="date-actions">
        {error && (
          <span className="field-error" role="alert">
            {error}
          </span>
        )}
        {!required && (
          <Button
            variant="quiet"
            size="small"
            onClick={() => {
              setDraft({ from: '', until: '' });
              setMonth(monthStart(min || today));
              setActive('from');
            }}
          >
            {range ? 'Clear dates' : 'Clear date'}
          </Button>
        )}
        {!error && (
          <span className="date-summary" aria-live="polite">
            {summary(draft, range)}
          </span>
        )}
        <Button size="small" onClick={close}>
          Cancel
        </Button>
        <Button variant="primary" size="small" disabled={!!error} onClick={commit}>
          Done
        </Button>
      </div>
    </dialog>
  );
}

function summary({ from, until }: DateRange, range: boolean) {
  if (!range)
    return from
      ? parseDay(from).toLocaleDateString('en', { weekday: 'long', timeZone: 'UTC' })
      : 'No date';
  if (!from || !until) return from ? 'No end date' : until ? 'No start date' : 'Any date';
  const count = (parseDay(until).getTime() - parseDay(from).getTime()) / 86400000 + 1;
  return count === 1 ? '1 day' : `${count} days`;
}

interface CalendarProps {
  month: string;
  today: string;
  min: string;
  draft: DateRange;
  choose: (day: string) => void;
  setMonth: (day: string) => void;
}

function Calendar({ month, today, min, draft: { from, until }, choose, setMonth }: CalendarProps) {
  return (
    <>
      <div className="date-month">
        <button
          type="button"
          aria-label="Previous month"
          disabled={month === '0001-01-01' || month.slice(0, 7) <= min.slice(0, 7)}
          onClick={() => setMonth(monthStart(month, -1))}
        >
          <ChevronLeft />
        </button>
        <strong aria-live="polite">
          {parseDay(month).toLocaleDateString('en', {
            month: 'long',
            year: 'numeric',
            timeZone: 'UTC',
          })}
        </strong>
        <button
          type="button"
          aria-label="Next month"
          disabled={month === '9999-12-01'}
          onClick={() => setMonth(monthStart(month, 1))}
        >
          <ChevronRight />
        </button>
      </div>
      <div className="date-grid">
        {['Mo', 'Tu', 'We', 'Th', 'Fr', 'Sa', 'Su'].map((day) => (
          <span key={day}>{day}</span>
        ))}
        {calendarGrid(month).map((day) =>
          !isDay(day) ? (
            <span key={day} />
          ) : (
            <button
              key={day}
              type="button"
              className={[
                day.slice(0, 7) !== month.slice(0, 7) && 'date-adjacent',
                from && from < day && day < until && 'date-between',
              ]
                .filter(Boolean)
                .join(' ')}
              disabled={day < min}
              aria-label={formatCalendarDate(day)}
              aria-pressed={day === from || day === until}
              aria-current={day === today ? 'date' : undefined}
              onClick={() => choose(day)}
            >
              {Number(day.slice(-2))}
            </button>
          ),
        )}
      </div>
    </>
  );
}
