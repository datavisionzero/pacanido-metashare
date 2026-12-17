import { PageTitle } from '../../app/shell/PageTitle';
import { useState, type SubmitEvent } from 'react';
import { Link, useNavigate, useParams } from 'react-router';
import { ArrowLeft, Megaphone, Pencil, Plus, Trash2 } from 'lucide-react';
import {
  isApiError,
  useAnnouncement,
  useAnnouncements,
  useDeleteAnnouncement,
  usePublishAnnouncement,
  useUpdateAnnouncement,
  type Announcement,
  type AnnouncementInput,
} from '../../api';
import { useDocumentTitle, useSignedInMember } from '../../app/useSession';
import {
  Button,
  ButtonLink,
  EmptyState,
  LoadingState,
  Markdown,
  MemberName,
  Notice,
  ServiceFailureState,
  TextArea,
  TextField,
  useToast,
} from '../../components';
import { formatDateTime } from '../../lib/format';
import { lengthErrors, withoutError, type FieldErrors } from '../../lib/forms';
import {
  ANNOUNCEMENT_BODY_LIMIT,
  ANNOUNCEMENT_TITLE_LIMIT,
  ANNOUNCEMENTS_PATH,
  announcementPath,
  communityErrorMessage,
  communityFieldMessage,
} from './communityText';
import './Community.css';

function Byline({ announcement }: { announcement: Announcement }) {
  return (
    <p className="text-meta announcement-byline">
      <MemberName member={announcement.author} /> · {formatDateTime(announcement.publishedAt)}
      {announcement.updatedAt && ` · edited ${formatDateTime(announcement.updatedAt)}`}
    </p>
  );
}

/** Announcements for every signed-in member, newest first. Administrators publish, edit, and delete them here. */
export function AnnouncementsPage() {
  useDocumentTitle('Announcements');
  const member = useSignedInMember();
  const isAdministrator = member.role === 'administrator';
  const announcements = useAnnouncements();
  const [composing, setComposing] = useState(false);
  const [editing, setEditing] = useState<string | null>(null);
  const items = announcements.data?.items ?? [];

  return (
    <div className="page page-narrow">
      <PageTitle>Announcements</PageTitle>
      {isAdministrator && !composing && (
        <Button
          className="compose-button"
          variant="primary"
          icon={<Plus />}
          onClick={() => setComposing(true)}
        >
          New announcement
        </Button>
      )}
      {composing && (
        <AnnouncementForm
          onDone={() => setComposing(false)}
          submitLabel="Publish"
          hint="Every member gets a notice. Members who chose email receive a link, not the text."
        />
      )}
      {announcements.isPending ? (
        <LoadingState label="Loading announcements" rows={3} />
      ) : announcements.isError ? (
        <ServiceFailureState
          error={announcements.error}
          onRetry={() => void announcements.refetch()}
          retrying={announcements.isFetching}
        />
      ) : items.length === 0 ? (
        <EmptyState icon={<Megaphone />} title="No announcements yet">
          <p>When Administrators post news, it appears here and in your notifications.</p>
        </EmptyState>
      ) : (
        <ul className="announcement-list" aria-label="Announcements">
          {items.map((item) => (
            <li key={item.id} className="announcement">
              {editing === item.id ? (
                <AnnouncementForm
                  announcement={item}
                  submitLabel="Save changes"
                  onDone={() => setEditing(null)}
                />
              ) : (
                <>
                  <div className="announcement-head">
                    <h2>
                      <Link to={announcementPath(item.id)} className="record-link">
                        {item.title}
                      </Link>
                    </h2>
                    {isAdministrator && (
                      <AdminActions announcement={item} onEdit={() => setEditing(item.id)} />
                    )}
                  </div>
                  <Byline announcement={item} />
                  <Markdown className="announcement-body">{item.body}</Markdown>
                </>
              )}
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

function AdminActions({
  announcement,
  onEdit,
  onDeleted,
}: {
  announcement: Announcement;
  onEdit?: () => void;
  onDeleted?: () => void;
}) {
  const remove = useDeleteAnnouncement();
  const toast = useToast();
  const [confirming, setConfirming] = useState(false);
  if (confirming) {
    return (
      <div className="row">
        <span className="text-secondary">Delete it and its notices?</span>
        <Button
          variant="danger"
          size="small"
          loading={remove.isPending}
          onClick={() =>
            remove.mutate(announcement.id, {
              onSuccess: () => {
                toast.show({ message: 'The announcement was deleted.', tone: 'success' });
                onDeleted?.();
              },
              onError: (error) =>
                toast.show({ message: communityErrorMessage(error), tone: 'danger' }),
            })
          }
        >
          Delete
        </Button>
        <Button variant="quiet" size="small" onClick={() => setConfirming(false)}>
          Keep
        </Button>
      </div>
    );
  }
  return (
    <div className="row">
      {onEdit && (
        <Button variant="quiet" size="small" icon={<Pencil />} onClick={onEdit}>
          Edit
        </Button>
      )}
      <Button variant="quiet" size="small" icon={<Trash2 />} onClick={() => setConfirming(true)}>
        Delete
      </Button>
    </div>
  );
}

function AnnouncementForm({
  announcement,
  submitLabel,
  hint,
  onDone,
}: {
  announcement?: Announcement;
  submitLabel: string;
  hint?: string;
  onDone: () => void;
}) {
  const publish = usePublishAnnouncement();
  const update = useUpdateAnnouncement();
  const toast = useToast();
  const [title, setTitle] = useState(announcement?.title ?? '');
  const [body, setBody] = useState(announcement?.body ?? '');
  const mutation = announcement ? update : publish;
  const [tooLongErrors, setTooLongErrors] = useState<FieldErrors>({});

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const found = lengthErrors({
      title: [title, ANNOUNCEMENT_TITLE_LIMIT],
      body: [body, ANNOUNCEMENT_BODY_LIMIT],
    });
    setTooLongErrors(found);
    if (Object.keys(found).length > 0) {
      document.getElementById(found.title ? 'announcement-title' : 'announcement-body')?.focus();
      return;
    }
    const input: AnnouncementInput = { title: title.trim(), body: body.trim() };
    const done = {
      onSuccess: () => {
        toast.show({
          message: announcement
            ? 'The announcement was updated.'
            : 'The announcement was published.',
          tone: 'success',
        });
        onDone();
      },
    };
    if (announcement) update.mutate({ id: announcement.id, input }, done);
    else publish.mutate(input, done);
  };

  const titleError = tooLongErrors.title ?? communityFieldMessage(mutation.error, 'title');
  const bodyError = tooLongErrors.body ?? communityFieldMessage(mutation.error, 'body');
  return (
    <form noValidate onSubmit={submit} className="stack announcement-form">
      <TextField
        id="announcement-title"
        label="Title"
        limit={ANNOUNCEMENT_TITLE_LIMIT}
        value={title}
        onChange={(event) => {
          setTitle(event.target.value);
          setTooLongErrors((current) => withoutError(current, 'title'));
        }}
        error={titleError}
      />
      <TextArea
        id="announcement-body"
        label="Text"
        rows={6}
        limit={ANNOUNCEMENT_BODY_LIMIT}
        hint={hint ?? 'Markdown works for links, lists, and emphasis.'}
        value={body}
        onChange={(event) => {
          setBody(event.target.value);
          setTooLongErrors((current) => withoutError(current, 'body'));
        }}
        error={bodyError}
      />
      {mutation.isError && !titleError && !bodyError && (
        <Notice tone="danger">{communityErrorMessage(mutation.error)}</Notice>
      )}
      <div className="row">
        <Button type="submit" variant="primary" loading={mutation.isPending}>
          {submitLabel}
        </Button>
        <Button variant="quiet" onClick={onDone} disabled={mutation.isPending}>
          Cancel
        </Button>
      </div>
    </form>
  );
}

/** One announcement, the page its notice opens. */
export function AnnouncementPage() {
  const { announcementId = '' } = useParams();
  const member = useSignedInMember();
  const navigate = useNavigate();
  const announcement = useAnnouncement(announcementId);
  useDocumentTitle(announcement.data?.title ?? 'Announcement');

  if (announcement.isPending) return <LoadingState label="Loading the announcement" />;
  if (announcement.isError) {
    if (isApiError(announcement.error) && announcement.error.status === 404) {
      return (
        <EmptyState
          icon={<Megaphone />}
          headingLevel={1}
          title="This announcement is no longer available"
          actions={
            <ButtonLink to={ANNOUNCEMENTS_PATH} variant="secondary">
              All announcements
            </ButtonLink>
          }
        >
          <p>An Administrator may have deleted it.</p>
        </EmptyState>
      );
    }
    return (
      <ServiceFailureState
        headingLevel={1}
        error={announcement.error}
        onRetry={() => void announcement.refetch()}
        retrying={announcement.isFetching}
      />
    );
  }
  const data = announcement.data;
  return (
    <div className="page page-narrow">
      <Link to={ANNOUNCEMENTS_PATH} className="back-link">
        <ArrowLeft aria-hidden="true" />
        Announcements
      </Link>
      <article className="stack">
        <div className="announcement-head">
          <h1>{data.title}</h1>
          {member.role === 'administrator' && (
            <AdminActions announcement={data} onDeleted={() => void navigate(ANNOUNCEMENTS_PATH)} />
          )}
        </div>
        <Byline announcement={data} />
        <Markdown className="announcement-body">{data.body}</Markdown>
      </article>
    </div>
  );
}
