import type { ErrorBody, FieldError } from './types';

export const CSRF_HEADER = 'X-Metashare-CSRF';

const SAFE_METHODS = new Set(['GET', 'HEAD', 'OPTIONS']);

export type HttpMethod = 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE';

/** A failed request. `code` is a stable snake_case identifier from the server or the client. */
export class ApiError extends Error {
  readonly status: number;
  readonly code: string;
  readonly fields: FieldError[];
  /** Seconds from the Retry-After header, when the server sent one. */
  readonly retryAfter: number | null;
  /** Extra facts the server attached to some errors, for example `draftId` or `currentVersion`. */
  readonly details: Record<string, unknown>;

  constructor(
    status: number,
    code: string,
    message: string,
    fields: FieldError[] = [],
    retryAfter: number | null = null,
    details: Record<string, unknown> = {},
  ) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.code = code;
    this.fields = fields;
    this.retryAfter = retryAfter;
    this.details = details;
  }

  /** A string detail, or null when the server did not send it as text. */
  detail(key: string): string | null {
    const value = this.details[key];
    return typeof value === 'string' ? value : null;
  }
}

export function isApiError(error: unknown): error is ApiError {
  return error instanceof ApiError;
}

// The forgery token lives only in memory. It comes from the bootstrap response or a new session.
let csrfToken: string | null = null;

export function setCsrfToken(token: string | null): void {
  csrfToken = token;
}

export function getCsrfToken(): string | null {
  return csrfToken;
}

export interface RequestOptions {
  body?: unknown;
  signal?: AbortSignal;
  /** Skip the forgery header for endpoints that run before a session exists. */
  anonymous?: boolean;
}

function parseRetryAfter(value: string | null): number | null {
  if (!value) return null;
  const seconds = Number(value);
  if (Number.isFinite(seconds) && seconds >= 0) return Math.ceil(seconds);
  const date = Date.parse(value);
  if (Number.isNaN(date)) return null;
  return Math.max(0, Math.ceil((date - Date.now()) / 1000));
}

function isErrorBody(value: unknown): value is ErrorBody {
  if (typeof value !== 'object' || value === null) return false;
  const candidate = value as Record<string, unknown>;
  return typeof candidate.code === 'string' && typeof candidate.message === 'string';
}

async function readJson(response: Response): Promise<unknown> {
  const text = await response.text();
  if (!text) return undefined;
  try {
    return JSON.parse(text) as unknown;
  } catch {
    return undefined;
  }
}

/**
 * Sends a JSON request to the Metashare server with the session cookie.
 * Unsafe methods carry the forgery header unless the request is anonymous.
 */
export async function apiRequest<T>(
  method: HttpMethod,
  path: string,
  options: RequestOptions = {},
): Promise<T> {
  const headers: Record<string, string> = { Accept: 'application/json' };
  if (options.body !== undefined) headers['Content-Type'] = 'application/json';
  if (!SAFE_METHODS.has(method) && !options.anonymous && csrfToken) {
    headers[CSRF_HEADER] = csrfToken;
  }

  let response: Response;
  try {
    response = await fetch(path, {
      method,
      headers,
      credentials: 'same-origin',
      body: options.body === undefined ? undefined : JSON.stringify(options.body),
      signal: options.signal,
    });
  } catch (error) {
    if (error instanceof DOMException && error.name === 'AbortError') throw error;
    throw new ApiError(
      0,
      'network_error',
      'The server could not be reached. Check your connection and try again.',
    );
  }

  const data = await readJson(response);

  if (!response.ok) {
    const retryAfter = parseRetryAfter(response.headers.get('Retry-After'));
    if (isErrorBody(data)) {
      const raw: unknown = data.details;
      const details =
        typeof raw === 'object' && raw !== null && !Array.isArray(raw)
          ? (raw as Record<string, unknown>)
          : {};
      throw new ApiError(
        response.status,
        data.code,
        data.message,
        data.fields ?? [],
        retryAfter,
        details,
      );
    }
    throw new ApiError(
      response.status,
      response.status >= 500 ? 'service_unavailable' : 'unexpected_response',
      response.status >= 500
        ? 'The service is temporarily unavailable. Try again in a moment.'
        : 'The server returned an unexpected response.',
      [],
      retryAfter,
    );
  }

  return data as T;
}

/** Maps server field errors to a record keyed by the server's field path. */
export function fieldErrorMap(error: unknown): Record<string, string> {
  if (!isApiError(error)) return {};
  const result: Record<string, string> = {};
  for (const field of error.fields) {
    result[field.field] ??= field.message;
  }
  return result;
}
