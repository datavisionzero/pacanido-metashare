import { useContext, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { HelpTip } from '../../components';
import { TitleTarget } from './titleContext';

/** Keep the title and its help with the screen that owns them, even in the sticky header. */
export function PageTitle({
  children,
  help,
  action,
}: {
  children: string;
  help?: ReactNode;
  action?: ReactNode;
}) {
  const target = useContext(TitleTarget);
  const title = (
    <>
      <h1 title={children}>{children}</h1>
      {help && <HelpTip label={children}>{help}</HelpTip>}
      {action && <div className="title-action">{action}</div>}
    </>
  );
  return target ? createPortal(title, target) : title;
}
