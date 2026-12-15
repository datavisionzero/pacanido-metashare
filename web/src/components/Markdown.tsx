import type { ComponentPropsWithoutRef } from 'react';
import ReactMarkdown, { type Components } from 'react-markdown';
import remarkGfm from 'remark-gfm';
import './Markdown.css';

// Community documents are Markdown written by Administrators. react-markdown builds React elements
// and never injects HTML: raw HTML in the text appears as text, and unsafe link protocols such as
// javascript: are removed. Images are shown as links so that reading a document never loads content
// from another server.

type HeadingProps = ComponentPropsWithoutRef<'h2'>;

/** react-markdown passes its syntax tree node to every component; it must not reach the DOM. */
function withoutNode<T extends { node?: unknown }>(props: T): Omit<T, 'node'> {
  const rest = { ...props };
  delete rest.node;
  return rest;
}

/** Moves document headings one level down, below the page's own heading. */
function shifted(level: 2 | 3 | 4 | 5 | 6) {
  const Tag = `h${level}` as const;
  return function Heading(props: HeadingProps & { node?: unknown }) {
    return <Tag {...withoutNode(props)} />;
  };
}

const COMPONENTS: Components = {
  h1: shifted(2),
  h2: shifted(3),
  h3: shifted(4),
  h4: shifted(5),
  h5: shifted(6),
  h6: shifted(6),
  a: (props) => {
    const { href, children, ...rest } = withoutNode(props);
    const external = href ? /^(https?:)?\/\//i.test(href) : false;
    return (
      <a
        {...rest}
        href={href}
        {...(external ? { target: '_blank', rel: 'noopener noreferrer nofollow' } : {})}
      >
        {children}
      </a>
    );
  },
  img: ({ src, alt }) => {
    const url = typeof src === 'string' ? src : '';
    const label = alt?.trim() || 'Image';
    return url ? (
      <a href={url} target="_blank" rel="noopener noreferrer nofollow">
        {label}
      </a>
    ) : (
      <span>{label}</span>
    );
  },
};

interface MarkdownProps {
  children: string;
  className?: string;
}

/** Renders Markdown safely with GitHub-style tables, task lists, and autolinks. */
export function Markdown({ children, className }: MarkdownProps) {
  return (
    <div className={['markdown', className].filter(Boolean).join(' ')}>
      <ReactMarkdown remarkPlugins={[remarkGfm]} components={COMPONENTS}>
        {children}
      </ReactMarkdown>
    </div>
  );
}
