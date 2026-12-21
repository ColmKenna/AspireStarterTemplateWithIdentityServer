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

export interface ApiInfo {
  service: string;
  architecture: string;
  modules: string[];
  serverTimeUtc: string;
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

export type ApiFieldErrors = Record<string, string[]>;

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

export async function parseApiError(response: Response, path: string): Promise<ApiError> {
  const fallbackMessage = `API request to ${path} failed (HTTP ${response.status}).`;

  let text = '';
  try {
    text = await response.text();
  } catch {
    return new ApiError(fallbackMessage, response.status);
  }

  if (!text.trim()) {
    return new ApiError(fallbackMessage, response.status);
  }

  let parsed: unknown;
  try {
    parsed = JSON.parse(text);
  } catch {
    return new ApiError(fallbackMessage, response.status);
  }

  if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) {
    return new ApiError(fallbackMessage, response.status);
  }

  const body = parsed as Record<string, unknown>;
  const title = readNonEmptyString(body.title);
  const detail = readNonEmptyString(body.detail);
  const fieldErrors: ApiFieldErrors = {};

  if (body.errors && typeof body.errors === 'object' && !Array.isArray(body.errors)) {
    for (const [rawKey, rawValue] of Object.entries(body.errors as Record<string, unknown>)) {
      const normalizedKey = normalizeFieldErrorKey(rawKey);
      if (!normalizedKey) continue;

      const messages: string[] = [];
      if (Array.isArray(rawValue)) {
        for (const entry of rawValue) {
          const msg = readNonEmptyString(entry);
          if (msg) messages.push(msg);
        }
      } else {
        const msg = readNonEmptyString(rawValue);
        if (msg) messages.push(msg);
      }

      if (messages.length > 0) {
        const existing = fieldErrors[normalizedKey] ?? [];
        fieldErrors[normalizedKey] = [...existing, ...messages];
      }
    }
  }

  const firstFieldMessage = Object.values(fieldErrors).flat()[0] ?? null;
  const message = detail ?? title ?? firstFieldMessage ?? fallbackMessage;

  return new ApiError(message, response.status, title, detail, fieldErrors);
}

export async function apiFetch<T>(path: string, init?: RequestInit): Promise<T> {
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

  return (await response.json()) as T;
}

export interface CatalogPageOptions {
  limit?: number;
  cursor?: string | null;
  signal?: AbortSignal;
}

export interface CatalogPage {
  items: CatalogItem[];
  nextCursor: string | null;
}

export const DEFAULT_CATALOG_PAGE_LIMIT = 50;

export interface OrdersPageOptions {
  limit?: number;
  cursor?: string | null;
  signal?: AbortSignal;
}

export interface OrdersPage {
  items: OrderSummary[];
  nextCursor: string | null;
}

export const DEFAULT_ORDERS_PAGE_LIMIT = 50;

function buildCatalogPath(options?: CatalogPageOptions): string {
  const params = new URLSearchParams();
  params.set('limit', String(options?.limit ?? DEFAULT_CATALOG_PAGE_LIMIT));
  if (options?.cursor) {
    params.set('cursor', options.cursor);
  }

  return `/api/v1/catalog/items?${params.toString()}`;
}

export async function getCatalogPage(options?: CatalogPageOptions): Promise<CatalogPage> {
  const path = buildCatalogPath(options);
  const headers = new Headers();
  headers.set('X-CSRF', '1');

  const response = await fetch(path, {
    credentials: 'same-origin',
    headers,
    ...(options?.signal ? { signal: options.signal } : {})
  });

  if (!response.ok) {
    throw new Error(`API request to ${path} failed (HTTP ${response.status}).`);
  }

  const items = (await response.json()) as CatalogItem[];
  const nextCursor = response.headers.get('X-Next-Cursor');
  return { items, nextCursor };
}

export async function getCatalogItems(
  optionsOrSignal?: CatalogPageOptions | AbortSignal
): Promise<CatalogItem[]> {
  const options =
    optionsOrSignal instanceof AbortSignal ? { signal: optionsOrSignal } : optionsOrSignal;
  const page = await getCatalogPage(options);
  return page.items;
}

function buildOrdersPath(options?: OrdersPageOptions): string {
  const params = new URLSearchParams();
  params.set('limit', String(options?.limit ?? DEFAULT_ORDERS_PAGE_LIMIT));
  if (options?.cursor) {
    params.set('cursor', options.cursor);
  }

  return `/api/v1/orders?${params.toString()}`;
}

export async function getOrdersPage(options?: OrdersPageOptions): Promise<OrdersPage> {
  const path = buildOrdersPath(options);
  const headers = new Headers();
  headers.set('X-CSRF', '1');

  const response = await fetch(path, {
    credentials: 'same-origin',
    headers,
    ...(options?.signal ? { signal: options.signal } : {})
  });

  if (!response.ok) {
    throw await parseApiError(response, path);
  }

  const items = (await response.json()) as OrderSummary[];
  const nextCursor = response.headers.get('X-Next-Cursor');
  return { items, nextCursor };
}

export async function getOrders(options?: OrdersPageOptions): Promise<OrderSummary[]> {
  const page = await getOrdersPage(options);
  return page.items;
}

export function createOrder(catalogItemId: string, quantity: number): Promise<OrderSummary> {
  return apiFetch<OrderSummary>('/api/v1/orders', {
    method: 'POST',
    body: JSON.stringify({ catalogItemId, quantity })
  });
}
