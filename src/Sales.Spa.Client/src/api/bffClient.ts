export class ApiHttpError extends Error {
  readonly status: number;

  constructor(status: number, message: string) {
    super(message);
    this.name = 'ApiHttpError';
    this.status = status;
  }
}

export interface BffUser {
  isAuthenticated: boolean;
  sub: string | null;
  name: string | null;
  roles: string[];
  loginUrl: string;
  logoutUrl: string;
  csrfToken: string;
}

export interface CatalogItem {
  id: string;
  sku: string;
  name: string;
  unitPrice: number;
}

export interface OrderSummary {
  id: string;
  customerSubjectId: string;
  catalogItemId: string;
  itemName: string;
  quantity: number;
  unitPrice: number;
  totalPrice: number;
  createdAtUtc: string;
}

export async function fetchBffUser(signal?: AbortSignal): Promise<BffUser> {
  const response = await fetch('/bff/user', {
    credentials: 'same-origin',
    cache: 'no-store',
    ...(signal ? { signal } : {})
  });

  if (!response.ok) {
    throw new Error(`Failed to fetch session state (HTTP ${response.status}).`);
  }

  return (await response.json()) as BffUser;
}

type ApiFieldErrors = Record<string, string[]>;

export class ApiError extends ApiHttpError {
  readonly title: string | null;
  readonly detail: string | null;
  readonly fieldErrors: ApiFieldErrors;

  constructor(
    message: string,
    status: number,
    title: string | null = null,
    detail: string | null = null,
    fieldErrors: ApiFieldErrors = {}
  ) {
    super(status, message);
    this.name = 'ApiError';
    this.title = title;
    this.detail = detail;
    this.fieldErrors = fieldErrors;
  }
}

function normalizeFieldErrorKey(key: string): string {
  const trimmed = key.trim();
  const lower = trimmed.toLowerCase();
  if (lower === 'catalogitemid') return 'catalogItemId';
  if (lower === 'quantity') return 'quantity';
  return trimmed;
}

function readNonEmptyString(value: unknown): string | null {
  if (typeof value !== 'string') return null;
  const trimmed = value.trim();
  return trimmed.length > 0 ? trimmed : null;
}

async function readErrorBodyObject(response: Response): Promise<Record<string, unknown> | null> {
  let text = '';
  try {
    text = await response.text();
  } catch {
    return null;
  }

  if (!text.trim()) {
    return null;
  }

  let parsed: unknown;
  try {
    parsed = JSON.parse(text);
  } catch {
    return null;
  }

  if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) {
    return null;
  }

  return parsed as Record<string, unknown>;
}

function extractFieldErrorMessages(rawValue: unknown): string[] {
  if (Array.isArray(rawValue)) {
    return rawValue
      .map(readNonEmptyString)
      .filter((msg): msg is string => msg !== null);
  }

  const msg = readNonEmptyString(rawValue);
  return msg ? [msg] : [];
}

function extractFieldErrors(rawErrors: unknown): ApiFieldErrors {
  if (!rawErrors || typeof rawErrors !== 'object' || Array.isArray(rawErrors)) {
    return {};
  }

  const fieldErrors: ApiFieldErrors = {};
  for (const [rawKey, rawValue] of Object.entries(rawErrors as Record<string, unknown>)) {
    const normalizedKey = normalizeFieldErrorKey(rawKey);
    if (!normalizedKey) continue;

    const messages = extractFieldErrorMessages(rawValue);
    if (messages.length === 0) continue;

    const existing = fieldErrors[normalizedKey] ?? [];
    fieldErrors[normalizedKey] = [...existing, ...messages];
  }

  return fieldErrors;
}

export async function parseApiError(response: Response, path: string): Promise<ApiError> {
  const fallbackMessage = `API request to ${path} failed (HTTP ${response.status}).`;
  const body = await readErrorBodyObject(response);
  if (!body) {
    return new ApiError(fallbackMessage, response.status);
  }

  const title = readNonEmptyString(body.title);
  const detail = readNonEmptyString(body.detail);
  const fieldErrors = extractFieldErrors(body.errors);
  const firstFieldMessage = Object.values(fieldErrors).flat()[0] ?? null;
  const message = detail ?? title ?? firstFieldMessage ?? fallbackMessage;

  return new ApiError(message, response.status, title, detail, fieldErrors);
}

async function fetchBffResponse(path: string, init?: RequestInit): Promise<Response> {
  const headers = new Headers(init?.headers);
  headers.set('X-CSRF', '1');
  if (init?.body && !headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json');
  }

  const response = await fetch(path, {
    ...init,
    credentials: 'same-origin',
    headers
  });

  if (!response.ok) {
    throw await parseApiError(response, path);
  }

  return response;
}

interface CursorPageOptions {
  limit?: number;
  cursor?: string | null;
  signal?: AbortSignal;
}

interface CursorPage<T> {
  items: T[];
  nextCursor: string | null;
}

export const DEFAULT_CATALOG_PAGE_LIMIT = 50;
const DEFAULT_ORDERS_PAGE_LIMIT = 50;

function buildCursorPagePath(
  basePath: string,
  defaultLimit: number,
  options?: CursorPageOptions
): string {
  const params = new URLSearchParams();
  params.set('limit', String(options?.limit ?? defaultLimit));
  if (options?.cursor) {
    params.set('cursor', options.cursor);
  }

  return `${basePath}?${params.toString()}`;
}

async function fetchCursorPage<T>(
  basePath: string,
  defaultLimit: number,
  options?: CursorPageOptions
): Promise<CursorPage<T>> {
  const path = buildCursorPagePath(basePath, defaultLimit, options);
  const response = await fetchBffResponse(
    path,
    options?.signal ? { signal: options.signal } : undefined
  );

  const items = (await response.json()) as T[];
  const nextCursor = response.headers.get('X-Next-Cursor');
  return { items, nextCursor };
}

export function getCatalogPage(options?: CursorPageOptions): Promise<CursorPage<CatalogItem>> {
  return fetchCursorPage<CatalogItem>('/api/v1/catalog/items', DEFAULT_CATALOG_PAGE_LIMIT, options);
}

export function getOrdersPage(options?: CursorPageOptions): Promise<CursorPage<OrderSummary>> {
  return fetchCursorPage<OrderSummary>('/api/v1/orders', DEFAULT_ORDERS_PAGE_LIMIT, options);
}

export async function getOrders(options?: CursorPageOptions): Promise<OrderSummary[]> {
  const page = await getOrdersPage(options);
  return page.items;
}

export async function createOrder(catalogItemId: string, quantity: number): Promise<OrderSummary> {
  const response = await fetchBffResponse('/api/v1/orders', {
    method: 'POST',
    body: JSON.stringify({ catalogItemId, quantity })
  });
  return (await response.json()) as OrderSummary;
}
