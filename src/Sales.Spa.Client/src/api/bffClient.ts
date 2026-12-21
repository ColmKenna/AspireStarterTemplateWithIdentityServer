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
    throw new Error(`API request to ${path} failed (HTTP ${response.status}).`);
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
    throw new Error(`API request to ${path} failed (HTTP ${response.status}).`);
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
