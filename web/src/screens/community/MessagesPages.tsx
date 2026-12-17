import { ScrollFooter, ListCount } from '../../components';
import { PageTitle } from '../../app/shell/PageTitle';
import { useState, type SubmitEvent } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router';
import { ArrowLeft, Lock, Mail, Plus } from 'lucide-react';
import {
  isApiError,
  useConversation,
  useConversations,
  useReply,
  useStartConversation,
  type ConversationSummary,
} from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import {
  Badge,
  ListSearchField,
  Button,
  ButtonLink,
  EmptyState,
  FormPanel,
  LoadingState,
  MemberName,
  Notice,
  ServiceFailureState,
  TextArea,
  TextField,
  useToast,
} from '../../components';
import { formatCount, formatDateTime } from '../../lib/format';
import {
  MESSAGE_BODY_LIMIT,
  MESSAGE_SUBJECT_LIMIT,
  ADMIN_MESSAGES_PATH,
  MESSAGES_PATH,
  communityErrorMessage,
  communityFieldMessage,
  messagePath,
} from './communityText';
import { lengthErrors, tooLong, withoutError, type FieldErrors } from '../../lib/forms';
import './Community.css';

// Private administrative messages (decision record 0028). Administrators start a conversation with one member; the
// member and every Administrator can read and answer it, nobody else. Notices and emails only link here.

function ConversationList({ admin, items }: { admin: boolean; items: ConversationSummary[] }) {
  return (
    <ul className="conversation-list" aria-label="Conversations">
      {items.map((item) => (
        <li key={item.id} className="conversation">
          <div className="conversation-head">
            <Link to={messagePath(admin, item.id)} className="record-link">
              {item.subject}
            </Link>
            {admin && item.lastFromMember && <Badge tone="accent">Member replied</Badge>}
          </div>
          <p className="text-meta">
            {admin && (
              <>
                <MemberName member={item.member} /> ·{' '}
              </>
            )}
            {formatCount(item.messages, 'message')} · last {formatDateTime(item.lastMessageAt)}
          </p>
        </li>
      ))}
    </ul>
  );
}

/** The member's messages from the Administrators. Members answer here but cannot start a conversation. */
export function MessagesPage() {
  useDocumentTitle('Messages');
  const conversations = useConversations(false);
  const items = conversations.data?.items ?? [];
  return (
    <div className="page">
      <PageTitle help="Private messages between you and the Administrators. Nobody else can read them.">
        Messages
      </PageTitle>
      {conversations.data && <ListCount total={conversations.data.total} singular="conversation" />}
      {conversations.isPending ? (
        <LoadingState label="Loading your messages" rows={2} />
      ) : conversations.isError && !conversations.data ? (
        <ServiceFailureState
          error={conversations.error}
          onRetry={() => void conversations.refetch()}
          retrying={conversations.isFetching}
        />
      ) : items.length === 0 ? (
        <EmptyState icon={<Mail />} title="No messages">
          <p>When an Administrator writes to you, the conversation appears here.</p>
        </EmptyState>
      ) : (
        <div className="list-results">
          <ConversationList admin={false} items={items} />
          <ScrollFooter list={conversations} count={conversations.data.items.length} />
        </div>
      )}
    </div>
  );
}

/** Every administrative conversation, for Administrators, with a filter by member and a form to start one. */
export function AdminMessagesPage() {
  useDocumentTitle('Member messages');
  const [params, setParams] = useSearchParams();
  const to = params.get('to') ?? '';
  const [filter, setFilter] = useState(to);
  const [composing, setComposing] = useState(to.length > 0);
  const conversations = useConversations(true, filter.trim());
  const items = conversations.data?.items ?? [];

  return (
    <div className="page">
      <PageTitle help="Private conversations with single members. Every Administrator can read and answer them; Moderators and other members cannot.">
        Member messages
      </PageTitle>
      <div className="list-toolbar">
        <ListSearchField
          id="admin-messages-filter"
          label="Member"
          placeholder="Filter conversations by username…"
          value={filter}
          onChange={(event) => setFilter(event.target.value)}
        />
        <div className="list-actions">
          {conversations.data && (
            <ListCount total={conversations.data.total} singular="conversation" />
          )}
          <Button
            variant="primary"
            icon={<Plus />}
            aria-haspopup="dialog"
            onClick={() => setComposing(true)}
          >
            New message
          </Button>
        </div>
      </div>
      {composing && (
        <StartConversationForm
          initialUsername={to}
          onCancel={() => {
            setComposing(false);
            if (to) setParams({}, { replace: true });
          }}
        />
      )}
      {conversations.isPending ? (
        <LoadingState label="Loading conversations" rows={2} />
      ) : conversations.isError && !conversations.data ? (
        <ServiceFailureState
          error={conversations.error}
          onRetry={() => void conversations.refetch()}
          retrying={conversations.isFetching}
        />
      ) : items.length === 0 ? (
        <EmptyState compact icon={<Mail />} title="No conversations">
          <p>Start one from here or from a member’s page.</p>
        </EmptyState>
      ) : (
        <div className="list-results">
          <ConversationList admin items={items} />
          <ScrollFooter list={conversations} count={conversations.data.items.length} />
        </div>
      )}
    </div>
  );
}

function StartConversationForm({
  initialUsername,
  onCancel,
}: {
  initialUsername: string;
  onCancel: () => void;
}) {
  const start = useStartConversation();
  const navigate = useNavigate();
  const [username, setUsername] = useState(initialUsername);
  const [subject, setSubject] = useState('');
  const [body, setBody] = useState('');
  const [tooLongErrors, setTooLongErrors] = useState<FieldErrors>({});
  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const found = lengthErrors({
      subject: [subject, MESSAGE_SUBJECT_LIMIT],
      body: [body, MESSAGE_BODY_LIMIT],
    });
    setTooLongErrors(found);
    if (Object.keys(found).length > 0) {
      document.getElementById(found.subject ? 'message-subject' : 'message-body')?.focus();
      return;
    }
    start.mutate(
      { username: username.trim(), subject: subject.trim(), body: body.trim() },
      { onSuccess: (conversation) => void navigate(messagePath(true, conversation.id)) },
    );
  };
  const errors = {
    username: communityFieldMessage(start.error, 'username'),
    subject: tooLongErrors.subject ?? communityFieldMessage(start.error, 'subject'),
    body: tooLongErrors.body ?? communityFieldMessage(start.error, 'body'),
  };
  return (
    <FormPanel
      title="New message"
      submitLabel="Send"
      onClose={onCancel}
      pending={start.isPending}
      onSubmit={submit}
    >
      <TextField
        id="message-username"
        data-autofocus={!initialUsername || undefined}
        label="To (username)"
        value={username}
        onChange={(event) => setUsername(event.target.value)}
        error={errors.username}
        autoComplete="off"
      />
      <TextField
        id="message-subject"
        data-autofocus={!!initialUsername || undefined}
        label="Subject"
        limit={MESSAGE_SUBJECT_LIMIT}
        value={subject}
        onChange={(event) => {
          setSubject(event.target.value);
          setTooLongErrors((current) => withoutError(current, 'subject'));
        }}
        error={errors.subject}
      />
      <TextArea
        id="message-body"
        label="Message"
        rows={5}
        limit={MESSAGE_BODY_LIMIT}
        hint="The member gets a notice. An email, if they chose one, only links here."
        value={body}
        onChange={(event) => {
          setBody(event.target.value);
          setTooLongErrors((current) => withoutError(current, 'body'));
        }}
        error={errors.body}
      />
      {start.isError && !errors.username && !errors.subject && !errors.body && (
        <Notice tone="danger">{communityErrorMessage(start.error)}</Notice>
      )}
    </FormPanel>
  );
}

/** One conversation with its messages, oldest first, and a reply form. */
export function ConversationPage({ admin }: { admin: boolean }) {
  const { conversationId = '' } = useParams();
  const conversation = useConversation(admin, conversationId);
  const back = admin ? ADMIN_MESSAGES_PATH : MESSAGES_PATH;
  const backLabel = admin ? 'Member messages' : 'Messages';
  useDocumentTitle(conversation.data?.subject ?? 'Message');

  if (conversation.isPending) return <LoadingState label="Loading the conversation" />;
  if (conversation.isError) {
    if (isApiError(conversation.error) && conversation.error.status === 404) {
      return (
        <EmptyState
          icon={<Mail />}
          headingLevel={1}
          title="This conversation is not available"
          actions={
            <ButtonLink to={back} variant="secondary">
              {backLabel}
            </ButtonLink>
          }
        >
          <p>It may belong to another member, or it was removed with an account.</p>
        </EmptyState>
      );
    }
    return (
      <ServiceFailureState
        headingLevel={1}
        error={conversation.error}
        onRetry={() => void conversation.refetch()}
        retrying={conversation.isFetching}
      />
    );
  }
  const data = conversation.data;
  return (
    <div className="page page-narrow">
      <Link to={back} className="back-link">
        <ArrowLeft aria-hidden="true" />
        {backLabel}
      </Link>
      <div className="page-heading">
        <PageTitle>{data.subject}</PageTitle>
        <p>
          <Lock aria-hidden="true" className="community-inline-icon" />
          {admin ? (
            <>
              Private conversation with <MemberName member={data.member} /> and the Administrators.
            </>
          ) : (
            'Only you and the Administrators can read this conversation.'
          )}
        </p>
      </div>
      <ol className="admin-message-list" aria-label="Messages">
        {data.messages.map((message) => (
          <li
            key={message.id}
            className={`message ${message.fromMember ? 'message-member' : 'message-admin'}`}
          >
            <p className="text-meta">
              <MemberName member={message.author} strong />
              {!message.fromMember && ' · Administrator'} · {formatDateTime(message.createdAt)}
            </p>
            <p className="community-text">{message.body}</p>
          </li>
        ))}
      </ol>
      <ReplyForm admin={admin} id={data.id} />
    </div>
  );
}

function ReplyForm({ admin, id }: { admin: boolean; id: string }) {
  const reply = useReply(admin, id);
  const toast = useToast();
  const [body, setBody] = useState('');
  const [lengthError, setLengthError] = useState<string | null>(null);
  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const problem = tooLong(body, MESSAGE_BODY_LIMIT);
    setLengthError(problem);
    if (problem) {
      document.getElementById('message-reply')?.focus();
      return;
    }
    reply.mutate(body.trim(), {
      onSuccess: () => {
        setBody('');
        toast.show({ message: 'Your reply was sent.', tone: 'success' });
      },
    });
  };
  const error = lengthError ?? communityFieldMessage(reply.error, 'body');
  return (
    <form noValidate onSubmit={submit} className="stack">
      <TextArea
        id="message-reply"
        label="Reply"
        rows={4}
        limit={MESSAGE_BODY_LIMIT}
        value={body}
        onChange={(event) => {
          setBody(event.target.value);
          setLengthError(null);
        }}
        error={error}
      />
      {reply.isError && !error && (
        <Notice tone="danger">{communityErrorMessage(reply.error)}</Notice>
      )}
      <div className="row">
        <Button type="submit" variant="primary" loading={reply.isPending}>
          Send reply
        </Button>
      </div>
    </form>
  );
}
