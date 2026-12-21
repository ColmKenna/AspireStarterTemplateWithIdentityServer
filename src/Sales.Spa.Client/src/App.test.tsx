import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import App from './App';
import {
  type BffUser,
  type CatalogItem,
  type OrderSummary,
  fetchBffUser,
  getCatalogItems,
  getCatalogPage,
  getOrders
} from './api/bffClient';

function createDeferred<T>() {
  let resolve!: (value: T | PromiseLike<T>) => void;
  let reject!: (reason?: unknown) => void;
  const promise = new Promise<T>((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

function jsonResponse(body: unknown, status = 200, extraHeaders?: Record<string, string>): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json', ...extraHeaders }
  });
}

const authenticatedUser: BffUser = {
  isAuthenticated: true,
  sub: 'user-1',
  name: 'Alice Demo',
  roles: ['Customer'],
  loginUrl: '/bff/login',
  logoutUrl: '/bff/logout',
  csrfToken: 'csrf-token'
};

const anonymousUser: BffUser = {
  isAuthenticated: false,
  sub: null,
  name: null,
  roles: [],
  loginUrl: '/bff/login',
  logoutUrl: '/bff/logout',
  csrfToken: 'csrf-token'
};

const sampleCatalog: CatalogItem[] = [
  { id: 'item-1', sku: 'SKU-100', name: 'Widget Pro', unitPrice: 29.99 },
  { id: 'item-2', sku: 'SKU-200', name: 'Gadget Plus', unitPrice: 49.5 }
];

const sampleOrders: OrderSummary[] = [
  {
    id: 'order-1',
    customerSubjectId: 'user-1',
    catalogItemId: 'item-1',
    itemName: 'Widget Pro',
    quantity: 2,
    unitPrice: 29.99,
    totalPrice: 59.98,
    createdAtUtc: '2026-12-18T12:00:00.000Z'
  }
];

describe('App startup loading', () => {
  const fetchMock = vi.fn<typeof fetch>();

  beforeEach(() => {
    fetchMock.mockReset();
    vi.stubGlobal('fetch', fetchMock);
  });

  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('starts and renders orders before catalog settles for signed-in users', async () => {
    const userDeferred = createDeferred<Response>();
    const catalogDeferred = createDeferred<Response>();
    const ordersDeferred = createDeferred<Response>();

    fetchMock.mockImplementation((input) => {
      const url = String(input);
      if (url === '/bff/user') return userDeferred.promise;
      if (url === '/api/v1/catalog/items?limit=50') return catalogDeferred.promise;
      if (url === '/api/v1/orders?limit=50') return ordersDeferred.promise;
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);

    // Both session and catalog start immediately on mount.
    expect(fetchMock).toHaveBeenCalledWith(
      '/bff/user',
      expect.objectContaining({
        credentials: 'same-origin',
        cache: 'no-store',
        signal: expect.any(AbortSignal)
      })
    );
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/v1/catalog/items?limit=50',
      expect.objectContaining({
        credentials: 'same-origin',
        signal: expect.any(AbortSignal)
      })
    );

    // Resolve /bff/user while catalog is still pending.
    userDeferred.resolve(jsonResponse(authenticatedUser));

    // Regression assertion: /api/v1/orders MUST start before catalog resolves.
    await waitFor(() => {
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/v1/orders?limit=50',
        expect.objectContaining({
          credentials: 'same-origin',
          signal: expect.any(AbortSignal)
        })
      );
    });

    // Orders render while catalog is still in flight.
    ordersDeferred.resolve(jsonResponse(sampleOrders));
    await screen.findByText('$59.98');
    expect(screen.queryByText('SKU-100')).toBeNull();

    // Catalog resolves later and selects the first item by default.
    catalogDeferred.resolve(jsonResponse(sampleCatalog));
    await screen.findByText('SKU-100');
    const select = screen.getByLabelText('Catalog Item') as HTMLSelectElement;
    expect(select.value).toBe('item-1');
  });

  it('overlaps orders with slow catalog loading under controlled async delays', async () => {
    const delay = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));
    const startedAt = performance.now();
    let ordersStartedAt = 0;
    let catalogEndedAt = 0;
    let ordersEndedAt = 0;

    fetchMock.mockImplementation(async (input) => {
      const url = String(input);
      if (url === '/bff/user') {
        await delay(10);
        return jsonResponse(authenticatedUser);
      }
      if (url === '/api/v1/catalog/items?limit=50') {
        await delay(300);
        catalogEndedAt = performance.now() - startedAt;
        return jsonResponse(sampleCatalog);
      }
      if (url === '/api/v1/orders?limit=50') {
        ordersStartedAt = performance.now() - startedAt;
        await delay(200);
        ordersEndedAt = performance.now() - startedAt;
        return jsonResponse(sampleOrders);
      }
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);

    await screen.findByText('$59.98');
    await screen.findByText('SKU-100');

    // Orders must start before catalog finishes and finish well before sequential (~500 ms).
    expect(ordersStartedAt).toBeGreaterThan(0);
    expect(ordersStartedAt).toBeLessThan(catalogEndedAt);
    expect(ordersEndedAt).toBeLessThan(350);
  });

  it('never calls /api/v1/orders for anonymous users', async () => {
    fetchMock.mockImplementation(async (input) => {
      const url = String(input);
      if (url === '/bff/user') return jsonResponse(anonymousUser);
      if (url === '/api/v1/catalog/items?limit=50') return jsonResponse(sampleCatalog);
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);

    await screen.findByText('SKU-100');
    await screen.findByText('Sign in to view your orders or place a new order.');

    const requestedUrls = fetchMock.mock.calls.map(([input]) => String(input));
    expect(requestedUrls).toEqual(
      expect.arrayContaining(['/bff/user', '/api/v1/catalog/items?limit=50'])
    );
    expect(requestedUrls.some((url) => url.startsWith('/api/v1/orders'))).toBe(false);
  });

  it('renders orders and error alert when catalog request fails', async () => {
    fetchMock.mockImplementation(async (input) => {
      const url = String(input);
      if (url === '/bff/user') return jsonResponse(authenticatedUser);
      if (url === '/api/v1/orders?limit=50') return jsonResponse(sampleOrders);
      if (url === '/api/v1/catalog/items?limit=50') return jsonResponse({ error: 'boom' }, 503);
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);

    await screen.findByText('$59.98');
    const alert = await screen.findByRole('alert');
    expect(alert.textContent).toContain('/api/v1/catalog/items?limit=50');
  });

  it('renders catalog and error alert when orders request fails', async () => {
    fetchMock.mockImplementation(async (input) => {
      const url = String(input);
      if (url === '/bff/user') return jsonResponse(authenticatedUser);
      if (url === '/api/v1/catalog/items?limit=50') return jsonResponse(sampleCatalog);
      if (url === '/api/v1/orders?limit=50') return jsonResponse({ error: 'boom' }, 500);
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);

    await screen.findByText('SKU-100');
    const alert = await screen.findByRole('alert');
    expect(alert.textContent).toContain('/api/v1/orders');
  });

  it('aborts in-flight startup requests on unmount without surfacing an error', async () => {
    const signals: AbortSignal[] = [];

    fetchMock.mockImplementation((_input, init) => {
      const signal = init?.signal;
      if (signal) {
        signals.push(signal);
      }
      return new Promise<Response>((_resolve, reject) => {
        signal?.addEventListener('abort', () => {
          reject(new DOMException('The operation was aborted.', 'AbortError'));
        });
      });
    });

    const { unmount } = render(<App />);

    expect(signals).toHaveLength(2);
    expect(signals.every((s) => !s.aborted)).toBe(true);

    unmount();

    expect(signals.every((s) => s.aborted)).toBe(true);
    // Allow microtasks for abort rejection handlers to settle without unhandled rejections.
    await Promise.resolve();
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('renders bounded initial catalog page and loads next page on demand via X-Next-Cursor', async () => {
    const page2Catalog: CatalogItem[] = [
      { id: 'item-3', sku: 'SKU-300', name: 'Enterprise Pack', unitPrice: 199.0 }
    ];

    fetchMock.mockImplementation(async (input) => {
      const url = String(input);
      if (url === '/bff/user') return jsonResponse(authenticatedUser);
      if (url === '/api/v1/orders?limit=50') return jsonResponse(sampleOrders);
      if (url === '/api/v1/catalog/items?limit=50') {
        return jsonResponse(sampleCatalog, 200, { 'X-Next-Cursor': 'cursor-page-2' });
      }
      if (url === '/api/v1/catalog/items?limit=50&cursor=cursor-page-2') {
        return jsonResponse(page2Catalog);
      }
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);

    await screen.findByText('SKU-100');
    expect(screen.queryByText('SKU-300')).toBeNull();

    const select = screen.getByLabelText('Catalog Item') as HTMLSelectElement;
    expect(select.options).toHaveLength(2);

    const loadMoreBtn = screen.getByRole('button', { name: 'Load more catalog items' });
    fireEvent.click(loadMoreBtn);

    await screen.findByText('SKU-300');
    expect(select.options).toHaveLength(3);
    expect(screen.queryByRole('button', { name: 'Load more catalog items' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Load more items' })).toBeNull();
  });
});

describe('bffClient request contracts', () => {
  const fetchMock = vi.fn<typeof fetch>();

  beforeEach(() => {
    fetchMock.mockReset();
    vi.stubGlobal('fetch', fetchMock);
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('preserves cache: no-store on /bff/user and X-CSRF: 1 on API requests with AbortSignal', async () => {
    const controller = new AbortController();

    fetchMock.mockImplementation(async (input) => {
      const url = String(input);
      if (url === '/bff/user') return jsonResponse(anonymousUser);
      if (url === '/api/v1/catalog/items?limit=50') {
        return jsonResponse(sampleCatalog, 200, { 'X-Next-Cursor': 'next-token' });
      }
      if (url === '/api/v1/catalog/items?limit=25&cursor=next-token') {
        return jsonResponse(sampleCatalog);
      }
      if (url === '/api/v1/orders?limit=50') return jsonResponse(sampleOrders);
      throw new Error(`Unexpected URL: ${url}`);
    });

    await fetchBffUser(controller.signal);
    await getCatalogItems(controller.signal);
    const secondPage = await getCatalogPage({ limit: 25, cursor: 'next-token', signal: controller.signal });
    await getOrders({ signal: controller.signal });

    expect(fetchMock).toHaveBeenNthCalledWith(1, '/bff/user', {
      credentials: 'same-origin',
      cache: 'no-store',
      signal: controller.signal
    });

    const catalogInit = fetchMock.mock.calls[1]?.[1];
    expect(catalogInit?.signal).toBe(controller.signal);
    expect(new Headers(catalogInit?.headers).get('X-CSRF')).toBe('1');

    expect(secondPage.items).toHaveLength(2);
    expect(secondPage.nextCursor).toBeNull();

    const ordersInit = fetchMock.mock.calls[3]?.[1];
    expect(ordersInit?.signal).toBe(controller.signal);
    expect(new Headers(ordersInit?.headers).get('X-CSRF')).toBe('1');
  });
});
