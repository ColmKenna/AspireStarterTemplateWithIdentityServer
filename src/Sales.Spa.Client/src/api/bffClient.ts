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

export async function fetchBffUser(): Promise<BffUser> {
  const response = await fetch('/bff/user', {
    credentials: 'same-origin',
    cache: 'no-store'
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

export function getCatalogItems(): Promise<CatalogItem[]> {
  return apiFetch<CatalogItem[]>('/api/v1/catalog/items');
}

export function getOrders(): Promise<OrderSummary[]> {
  return apiFetch<OrderSummary[]>('/api/v1/orders');
}

export function createOrder(catalogItemId: string, quantity: number): Promise<OrderSummary> {
  return apiFetch<OrderSummary>('/api/v1/orders', {
    method: 'POST',
    body: JSON.stringify({ catalogItemId, quantity })
  });
}
