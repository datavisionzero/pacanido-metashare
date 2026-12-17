import { useEffect, useId, useRef, useState, type KeyboardEvent, type ReactNode } from 'react';
import { Link } from 'react-router';
import './Menu.css';

export interface MenuItem {
  key: string;
  label: ReactNode;
  icon?: ReactNode;
  /** A route to open. */
  to?: string;
  /** An action to run. */
  onSelect?: () => void;
  danger?: boolean;
  disabled?: boolean;
}

interface MenuProps {
  /** The accessible name of the trigger button. */
  label: string;
  /** What the trigger shows, for example an avatar or an icon. */
  trigger: ReactNode;
  items: readonly MenuItem[];
  /** Non-interactive content above the items, such as the signed-in member. */
  header?: ReactNode;
  align?: 'start' | 'end';
  triggerClassName?: string;
}

/** A button that opens a list of actions. Arrow keys move between items; Escape closes. */
export function Menu({
  label,
  trigger,
  items,
  header,
  align = 'end',
  triggerClassName,
}: MenuProps) {
  const [open, setOpen] = useState(false);
  const menuId = useId();
  const rootRef = useRef<HTMLDivElement>(null);
  const triggerRef = useRef<HTMLButtonElement>(null);
  const listRef = useRef<HTMLDivElement>(null);

  const itemElements = () =>
    Array.from(
      listRef.current?.querySelectorAll<HTMLElement>('[role="menuitem"]:not(:disabled)') ?? [],
    );

  useEffect(() => {
    if (!open) return;
    itemElements()[0]?.focus();
    const onPointer = (event: PointerEvent) => {
      if (!rootRef.current?.contains(event.target as Node)) setOpen(false);
    };
    document.addEventListener('pointerdown', onPointer);
    return () => document.removeEventListener('pointerdown', onPointer);
  }, [open]);

  const close = (returnFocus: boolean) => {
    setOpen(false);
    if (returnFocus) triggerRef.current?.focus();
  };

  const onMenuKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    const elements = itemElements();
    const index = elements.indexOf(document.activeElement as HTMLElement);
    const focusAt = (next: number) => {
      const count = elements.length;
      elements[(next + count) % count]?.focus();
    };
    switch (event.key) {
      case 'ArrowDown':
        event.preventDefault();
        focusAt(index + 1);
        break;
      case 'ArrowUp':
        event.preventDefault();
        focusAt(index - 1);
        break;
      case 'Home':
        event.preventDefault();
        focusAt(0);
        break;
      case 'End':
        event.preventDefault();
        focusAt(elements.length - 1);
        break;
      case 'Escape':
        event.preventDefault();
        event.stopPropagation();
        close(true);
        break;
      case 'Tab':
        close(false);
        break;
    }
  };

  return (
    <div className="menu" ref={rootRef}>
      <button
        ref={triggerRef}
        type="button"
        className={['menu-trigger', triggerClassName].filter(Boolean).join(' ')}
        aria-label={label}
        title={label}
        aria-haspopup="menu"
        aria-expanded={open}
        aria-controls={open ? menuId : undefined}
        onClick={() => setOpen((value) => !value)}
        onKeyDown={(event) => {
          if (event.key === 'ArrowDown' && !open) {
            event.preventDefault();
            setOpen(true);
          }
        }}
      >
        {trigger}
      </button>
      {open && (
        <div className={`menu-popover menu-${align}`}>
          {header && <div className="menu-header">{header}</div>}
          <div id={menuId} role="menu" aria-label={label} ref={listRef} onKeyDown={onMenuKeyDown}>
            {items.map((item) => {
              const className = ['menu-item', item.danger && 'menu-item-danger']
                .filter(Boolean)
                .join(' ');
              const content = (
                <>
                  {item.icon}
                  <span>{item.label}</span>
                </>
              );
              return item.to ? (
                <Link
                  key={item.key}
                  to={item.to}
                  role="menuitem"
                  tabIndex={-1}
                  className={className}
                  onClick={() => {
                    item.onSelect?.();
                    close(false);
                  }}
                >
                  {content}
                </Link>
              ) : (
                <button
                  key={item.key}
                  type="button"
                  disabled={item.disabled}
                  role="menuitem"
                  tabIndex={-1}
                  className={className}
                  onClick={() => {
                    close(true);
                    item.onSelect?.();
                  }}
                >
                  {content}
                </button>
              );
            })}
          </div>
        </div>
      )}
    </div>
  );
}
