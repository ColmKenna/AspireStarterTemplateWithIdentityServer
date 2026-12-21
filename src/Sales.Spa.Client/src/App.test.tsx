import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import App from './App';
import {
  ApiHttpError,
  type BffUser,
  type CatalogItem,
  type OrderSummary,
  fetchBffUser,
  getCatalogItems,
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

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' }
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
      if (url === '/api/v1/catalog/items') return catalogDeferred.promise;
      if (url === '/api/v1/orders?limit=50') return ordersDeferred.promise;
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);

    // Session, catalog, and orders all start immediately on mount.
    expect(fetchMock).toHaveBeenCalledWith(
      '/bff/user',
      expect.objectContaining({
        credentials: 'same-origin',
        cache: 'no-store',
        signal: expect.any(AbortSignal)
      })
    );
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/v1/catalog/items',
      expect.objectContaining({
        credentials: 'same-origin',
        signal: expect.any(AbortSignal)
      })
    );
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/v1/orders?limit=50',
      expect.objectContaining({
        credentials: 'same-origin',
        signal: expect.any(AbortSignal)
      })
    );

    // Resolve /bff/user and /api/v1/orders while catalog is still pending.
    userDeferred.resolve(jsonResponse(authenticatedUser));
    ordersDeferred.resolve(jsonResponse(sampleOrders));

    // Orders render while catalog is still in flight.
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
      if (url === '/api/v1/catalog/items') {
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
    expect(ordersStartedAt).toBeGreaterThanOrEqual(0);
    expect(ordersStartedAt).toBeLessThan(catalogEndedAt);
    expect(ordersEndedAt).toBeLessThan(350);
  });

  it('fetches /bff/user and /api/v1/orders in parallel under controlled async delays', async () => {
    const delay = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));
    const startedAt = performance.now();
    let userEndedAt = 0;
    let ordersStartedAt = 0;

    fetchMock.mockImplementation(async (input) => {
      const url = String(input);
      if (url === '/bff/user') {
        await delay(250);
        userEndedAt = performance.now() - startedAt;
        return jsonResponse(authenticatedUser);
      }
      if (url === '/api/v1/catalog/items') {
        return jsonResponse(sampleCatalog);
      }
      if (url === '/api/v1/orders?limit=50') {
        ordersStartedAt = performance.now() - startedAt;
        await delay(200);
        return jsonResponse(sampleOrders);
      }
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);

    await screen.findByText('$59.98');
    const totalElapsedMs = performance.now() - startedAt;

    // Orders must start before /bff/user resolves, and total elapsed time must be well below
    // their ~450 ms sequential sum.
    expect(ordersStartedAt).toBeLessThan(userEndedAt);
    expect(totalElapsedMs).toBeLessThan(400);
  });

  it('keeps orders loading until /bff/user settles when orders resolves first', async () => {
    const userDeferred = createDeferred<Response>();
    const ordersDeferred = createDeferred<Response>();

    fetchMock.mockImplementation((input) => {
      const url = String(input);
      if (url === '/bff/user') return userDeferred.promise;
      if (url === '/api/v1/catalog/items') return Promise.resolve(jsonResponse(sampleCatalog));
      if (url === '/api/v1/orders?limit=50') return ordersDeferred.promise;
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);
    await screen.findByText('SKU-100');

    // Resolve orders before /bff/user settles.
    ordersDeferred.resolve(jsonResponse(sampleOrders));
    await Promise.resolve();

    // Must still show loading state and must not flash the anonymous sign-in message.
    expect(screen.getByText('Loading orders...')).toBeTruthy();
    expect(screen.queryByText('Sign in to view your orders or place a new order.')).toBeNull();

    // Once /bff/user settles as authenticated, orders render without error.
    userDeferred.resolve(jsonResponse(authenticatedUser));
    await screen.findByText('$59.98');
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('ignores 401 from /api/v1/orders for anonymous users', async () => {
    fetchMock.mockImplementation(async (input) => {
      const url = String(input);
      if (url === '/bff/user') return jsonResponse(anonymousUser);
      if (url === '/api/v1/catalog/items') return jsonResponse(sampleCatalog);
      if (url === '/api/v1/orders?limit=50') return jsonResponse({ error: 'unauthorized' }, 401);
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);

    await screen.findByText('SKU-100');
    await screen.findByText('Sign in to view your orders or place a new order.');

    const requestedUrls = fetchMock.mock.calls.map(([input]) => String(input));
    expect(requestedUrls).toEqual(
      expect.arrayContaining(['/bff/user', '/api/v1/catalog/items', '/api/v1/orders?limit=50'])
    );
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('surfaces error alert when /api/v1/orders returns 401 for an authenticated session', async () => {
    fetchMock.mockImplementation(async (input) => {
      const url = String(input);
      if (url === '/bff/user') return jsonResponse(authenticatedUser);
      if (url === '/api/v1/catalog/items') return jsonResponse(sampleCatalog);
      if (url === '/api/v1/orders?limit=50') return jsonResponse({ error: 'unauthorized' }, 401);
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);

    await screen.findByText('SKU-100');
    const alert = await screen.findByRole('alert');
    expect(alert.textContent).toContain('/api/v1/orders');
    expect(alert.textContent).toContain('401');
  });

  it('surfaces session error rather than masking it with an orders 401 when /bff/user fails', async () => {
    fetchMock.mockImplementation(async (input) => {
      const url = String(input);
      if (url === '/bff/user') return jsonResponse({ error: 'session error' }, 500);
      if (url === '/api/v1/catalog/items') return jsonResponse(sampleCatalog);
      if (url === '/api/v1/orders?limit=50') return jsonResponse({ error: 'unauthorized' }, 401);
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);

    await screen.findByText('SKU-100');
    const alert = await screen.findByRole('alert');
    expect(alert.textContent).toContain('Failed to fetch session state (HTTP 500).');
  });

  it('renders orders and error alert when catalog request fails', async () => {
    fetchMock.mockImplementation(async (input) => {
      const url = String(input);
      if (url === '/bff/user') return jsonResponse(authenticatedUser);
      if (url === '/api/v1/orders?limit=50') return jsonResponse(sampleOrders);
      if (url === '/api/v1/catalog/items') return jsonResponse({ error: 'boom' }, 503);
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);

    await screen.findByText('$59.98');
    const alert = await screen.findByRole('alert');
    expect(alert.textContent).toContain('/api/v1/catalog/items');
  });

  it('renders catalog and error alert when orders request fails', async () => {
    fetchMock.mockImplementation(async (input) => {
      const url = String(input);
      if (url === '/bff/user') return jsonResponse(authenticatedUser);
      if (url === '/api/v1/catalog/items') return jsonResponse(sampleCatalog);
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

    expect(signals).toHaveLength(3);
    expect(signals.every((s) => !s.aborted)).toBe(true);

    unmount();

    expect(signals.every((s) => s.aborted)).toBe(true);
    // Allow microtasks for abort rejection handlers to settle without unhandled rejections.
    await Promise.resolve();
    expect(screen.queryByRole('alert')).toBeNull();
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
      if (url === '/api/v1/catalog/items') return jsonResponse(sampleCatalog);
      if (url === '/api/v1/orders?limit=50') return jsonResponse(sampleOrders);
      throw new Error(`Unexpected URL: ${url}`);
    });

    await fetchBffUser(controller.signal);
    await getCatalogItems(controller.signal);
    await getOrders({ signal: controller.signal });

    expect(fetchMock).toHaveBeenNthCalledWith(1, '/bff/user', {
      credentials: 'same-origin',
      cache: 'no-store',
      signal: controller.signal
    });

    const catalogInit = fetchMock.mock.calls[1]?.[1];
    expect(catalogInit?.signal).toBe(controller.signal);
    expect(new Headers(catalogInit?.headers).get('X-CSRF')).toBe('1');

    const ordersInit = fetchMock.mock.calls[2]?.[1];
    expect(ordersInit?.signal).toBe(controller.signal);
    expect(new Headers(ordersInit?.headers).get('X-CSRF')).toBe('1');
  });

  it('throws ApiHttpError with HTTP status when getOrders receives a non-OK response', async () => {
    fetchMock.mockResolvedValueOnce(jsonResponse({ error: 'unauthorized' }, 401));

    await expect(getOrders()).rejects.toSatisfy((err: unknown) => {
      return (
        err instanceof ApiHttpError &&
        err.status === 401 &&
        err.message === 'API request to /api/v1/orders?limit=50 failed (HTTP 401).'
      );
    });
  });
});
