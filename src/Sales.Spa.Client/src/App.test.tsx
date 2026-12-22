import { createElement, memo, type ComponentType } from 'react';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import App from './App';
import {
  ApiHttpError,
  ApiError,
  type BffUser,
  type CatalogItem,
  type OrderSummary,
  createOrder,
  fetchBffUser,
  getCatalogPage,
  getOrders,
  getOrdersPage,
  parseApiError
} from './api/bffClient';
import type { DataTableProps } from './components/DataTable';

const dataTableRenderCounts = new Map<string, number>();

vi.mock('./components/DataTable', async (importOriginal) => {
  const actual = await importOriginal<typeof import('./components/DataTable')>();
  const Original = actual.DataTable as unknown as {
    $$typeof?: symbol;
    type?: ComponentType<DataTableProps<unknown>>;
  } & ComponentType<DataTableProps<unknown>>;

  const isMemo = Original.$$typeof === Symbol.for('react.memo') && typeof Original.type === 'function';
  const Inner = isMemo ? Original.type! : Original;

  const TrackedInner = (props: DataTableProps<unknown>) => {
    dataTableRenderCounts.set(props.caption, (dataTableRenderCounts.get(props.caption) ?? 0) + 1);
    return createElement(Inner, props);
  };

  return {
    ...actual,
    DataTable: isMemo ? memo(TrackedInner) : TrackedInner
  };
});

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
      '/api/v1/catalog/items?limit=50',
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

  it.each(['catalog', 'session'])('starts orders while %s is still pending', async (pending) => {
    const blocked = createDeferred<Response>();
    fetchMock.mockImplementation(async (input) => {
      const url = String(input);
      if (url === '/bff/user') {
        return pending === 'session' ? blocked.promise : jsonResponse(authenticatedUser);
      }
      if (url === '/api/v1/catalog/items?limit=50') {
        return pending === 'catalog' ? blocked.promise : jsonResponse(sampleCatalog);
      }
      if (url === '/api/v1/orders?limit=50') return jsonResponse(sampleOrders);
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);

    // The independent request must finish without waiting for the blocked response.
    await screen.findByText(pending === 'catalog' ? '$59.98' : 'SKU-100');
    expect(fetchMock).toHaveBeenCalledWith('/api/v1/orders?limit=50', expect.anything());
    expect(screen.queryByText(pending === 'catalog' ? 'SKU-100' : '$59.98')).toBeNull();

    blocked.resolve(jsonResponse(pending === 'catalog' ? sampleCatalog : authenticatedUser));
    await screen.findByText('SKU-100');
    await screen.findByText('$59.98');
  });

  it('keeps orders loading until /bff/user settles when orders resolves first', async () => {
    const userDeferred = createDeferred<Response>();
    const ordersDeferred = createDeferred<Response>();

    fetchMock.mockImplementation((input) => {
      const url = String(input);
      if (url === '/bff/user') return userDeferred.promise;
      if (url === '/api/v1/catalog/items?limit=50') return Promise.resolve(jsonResponse(sampleCatalog));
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
    expect(screen.getByRole('alert').textContent).toBe('');
  });

  it('ignores 401 from /api/v1/orders for anonymous users', async () => {
    fetchMock.mockImplementation(async (input) => {
      const url = String(input);
      if (url === '/bff/user') return jsonResponse(anonymousUser);
      if (url === '/api/v1/catalog/items?limit=50') return jsonResponse(sampleCatalog);
      if (url === '/api/v1/orders?limit=50') return jsonResponse({ error: 'unauthorized' }, 401);
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);

    await screen.findByText('SKU-100');
    await screen.findByText('Sign in to view your orders or place a new order.');

    const requestedUrls = fetchMock.mock.calls.map(([input]) => String(input));
    expect(requestedUrls).toEqual(
      expect.arrayContaining(['/bff/user', '/api/v1/catalog/items?limit=50', '/api/v1/orders?limit=50'])
    );
    expect(screen.getByRole('alert').textContent).toBe('');
  });

  it('surfaces error alert when /api/v1/orders returns 401 for an authenticated session', async () => {
    fetchMock.mockImplementation(async (input) => {
      const url = String(input);
      if (url === '/bff/user') return jsonResponse(authenticatedUser);
      if (url === '/api/v1/catalog/items?limit=50') return jsonResponse(sampleCatalog);
      if (url === '/api/v1/orders?limit=50') return jsonResponse({ error: 'unauthorized' }, 401);
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);

    await screen.findByText('SKU-100');
    const alert = screen.getByRole('alert');
    await waitFor(() => expect(alert.textContent).not.toBe(''));
    expect(alert.textContent).toContain('/api/v1/orders');
    expect(alert.textContent).toContain('401');
  });

  it('surfaces session error rather than masking it with an orders 401 when /bff/user fails', async () => {
    fetchMock.mockImplementation(async (input) => {
      const url = String(input);
      if (url === '/bff/user') return jsonResponse({ error: 'session error' }, 500);
      if (url === '/api/v1/catalog/items?limit=50') return jsonResponse(sampleCatalog);
      if (url === '/api/v1/orders?limit=50') return jsonResponse({ error: 'unauthorized' }, 401);
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);

    await screen.findByText('SKU-100');
    const alert = screen.getByRole('alert');
    await waitFor(() => expect(alert.textContent).not.toBe(''));
    expect(alert.textContent).toContain('Failed to fetch session state (HTTP 500).');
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

    const persistentAlert = screen.getByRole('alert');
    expect(persistentAlert.className).toBe('visually-hidden');
    expect(persistentAlert.getAttribute('aria-atomic')).toBe('true');

    await screen.findByText('$59.98');
    await waitFor(() => {
      expect(screen.getByRole('alert').textContent).toContain('/api/v1/catalog/items?limit=50');
    });
    expect(screen.getByRole('alert')).toBe(persistentAlert);
    expect(persistentAlert.className).toBe('alert-error');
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
    await waitFor(() => {
      expect(screen.getByRole('alert').textContent).toContain('/api/v1/orders');
    });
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
    expect(select.options).toHaveLength(3);

    const loadMoreBtn = screen.getByRole('button', { name: 'Load more catalog items' });
    fireEvent.click(loadMoreBtn);

    await screen.findByText('SKU-300');
    expect(select.options).toHaveLength(4);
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
    await getCatalogPage({ signal: controller.signal });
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

  it('passes cursor query parameters, headers, and parses X-Next-Cursor in getOrdersPage', async () => {
    const controller = new AbortController();

    fetchMock.mockImplementation(async (input) => {
      const url = String(input);
      if (url === '/api/v1/orders?limit=15&cursor=orders-cursor-1') {
        return jsonResponse(sampleOrders, 200, { 'X-Next-Cursor': 'orders-cursor-2' });
      }
      if (url === '/api/v1/orders?limit=50') {
        return jsonResponse(sampleOrders);
      }
      throw new Error(`Unexpected URL: ${url}`);
    });

    const firstPage = await getOrdersPage({
      limit: 15,
      cursor: 'orders-cursor-1',
      signal: controller.signal
    });
    const defaultPage = await getOrdersPage({ cursor: '' });

    expect(firstPage).toEqual({
      items: sampleOrders,
      nextCursor: 'orders-cursor-2'
    });
    const firstInit = fetchMock.mock.calls[0]?.[1];
    expect(firstInit?.credentials).toBe('same-origin');
    expect(firstInit?.signal).toBe(controller.signal);
    expect(new Headers(firstInit?.headers).get('X-CSRF')).toBe('1');

    expect(defaultPage).toEqual({
      items: sampleOrders,
      nextCursor: null
    });
    const secondInit = fetchMock.mock.calls[1]?.[1];
    expect(secondInit?.credentials).toBe('same-origin');
    expect('signal' in (secondInit ?? {})).toBe(false);
    expect(new Headers(secondInit?.headers).get('X-CSRF')).toBe('1');
  });

  it('rejects with ApiError when getCatalogPage receives a non-OK response', async () => {
    fetchMock.mockResolvedValueOnce(
      jsonResponse(
        {
          title: 'Service Unavailable',
          detail: 'Catalog backend is temporarily unavailable.'
        },
        503
      )
    );

    await expect(getCatalogPage({ limit: 20, cursor: 'page-2' })).rejects.toSatisfy(
      (err: unknown) => {
        return (
          err instanceof ApiError &&
          err instanceof ApiHttpError &&
          err.status === 503 &&
          err.title === 'Service Unavailable' &&
          err.detail === 'Catalog backend is temporarily unavailable.' &&
          err.message === 'Catalog backend is temporarily unavailable.'
        );
      }
    );

    fetchMock.mockResolvedValueOnce(jsonResponse({ error: 'failed' }, 500));

    await expect(getCatalogPage()).rejects.toSatisfy((err: unknown) => {
      return (
        err instanceof ApiError &&
        err instanceof ApiHttpError &&
        err.status === 500 &&
        err.message === 'API request to /api/v1/catalog/items?limit=50 failed (HTTP 500).'
      );
    });
  });
  it('parses RFC 9457 Problem Details and normalizes field error keys case-insensitively', async () => {
    const response = jsonResponse(
      {
        type: 'https://tools.ietf.org/html/rfc9110#section-15.5.1',
        title: 'One or more validation errors occurred.',
        status: 400,
        errors: {
          CatalogItemId: ["Catalog item 'missing' was not found."],
          Quantity: ['Quantity must be between 1 and 1000.']
        }
      },
      400
    );

    const apiError = await parseApiError(response, '/api/v1/orders');

    expect(apiError).toBeInstanceOf(ApiError);
    expect(apiError.status).toBe(400);
    expect(apiError.title).toBe('One or more validation errors occurred.');
    expect(apiError.detail).toBeNull();
    expect(apiError.message).toBe('One or more validation errors occurred.');
    expect(apiError.fieldErrors).toEqual({
      catalogItemId: ["Catalog item 'missing' was not found."],
      quantity: ['Quantity must be between 1 and 1000.']
    });
  });

  it('falls back to HTTP status message for non-JSON and non-Problem-Details error bodies', async () => {
    const htmlResponse = new Response('<html><body>502 Bad Gateway</body></html>', {
      status: 502,
      headers: { 'Content-Type': 'text/html' }
    });
    const htmlError = await parseApiError(htmlResponse, '/api/v1/orders');
    expect(htmlError).toBeInstanceOf(ApiError);
    expect(htmlError.status).toBe(502);
    expect(htmlError.message).toBe('API request to /api/v1/orders failed (HTTP 502).');
    expect(htmlError.fieldErrors).toEqual({});

    const plainJsonResponse = jsonResponse({ error: 'boom' }, 500);
    const plainJsonError = await parseApiError(plainJsonResponse, '/api/v1/orders');
    expect(plainJsonError.message).toBe('API request to /api/v1/orders failed (HTTP 500).');
    expect(plainJsonError.fieldErrors).toEqual({});
  });

  it('falls back to HTTP status message for empty, whitespace, and non-object JSON error bodies', async () => {
    const emptyResponse = new Response('', { status: 500 });
    const emptyError = await parseApiError(emptyResponse, '/api/v1/orders');
    expect(emptyError.message).toBe('API request to /api/v1/orders failed (HTTP 500).');
    expect(emptyError.title).toBeNull();
    expect(emptyError.detail).toBeNull();
    expect(emptyError.fieldErrors).toEqual({});

    const whitespaceResponse = new Response('   \n\t  ', { status: 503 });
    const whitespaceError = await parseApiError(whitespaceResponse, '/api/v1/orders');
    expect(whitespaceError.message).toBe('API request to /api/v1/orders failed (HTTP 503).');

    for (const payload of [['error-a'], 'plain string', null, 42]) {
      const nonObjectResponse = jsonResponse(payload, 400);
      const nonObjectError = await parseApiError(nonObjectResponse, '/api/v1/orders');
      expect(nonObjectError.message).toBe('API request to /api/v1/orders failed (HTTP 400).');
      expect(nonObjectError.fieldErrors).toEqual({});
    }
  });

  it('parses single-string errors, ignores blank entries, and merges duplicate normalized keys', async () => {
    const response = jsonResponse(
      {
        errors: {
          '   ': ['Ignored blank key'],
          Quantity: 'Quantity must be positive.',
          ' quantity ': ['  ', 123, 'Quantity must not exceed 1000.'],
          CatalogItemId: ['  Item is required.  '],
          catalogitemid: 'Item was not found.'
        }
      },
      400
    );

    const apiError = await parseApiError(response, '/api/v1/orders');

    expect(apiError.title).toBeNull();
    expect(apiError.detail).toBeNull();
    expect(apiError.message).toBe('Quantity must be positive.');
    expect(apiError.fieldErrors).toEqual({
      quantity: ['Quantity must be positive.', 'Quantity must not exceed 1000.'],
      catalogItemId: ['Item is required.', 'Item was not found.']
    });
  });

  it('applies detail > title > firstFieldMessage > HTTP fallback message precedence', async () => {
    const detailWins = await parseApiError(
      jsonResponse(
        {
          title: 'Validation Failed',
          detail: 'Detailed explanation.',
          errors: { Quantity: ['Field message.'] }
        },
        400
      ),
      '/api/v1/orders'
    );
    expect(detailWins.message).toBe('Detailed explanation.');

    const titleWins = await parseApiError(
      jsonResponse(
        {
          title: 'Validation Failed',
          detail: '   ',
          errors: { Quantity: ['Field message.'] }
        },
        400
      ),
      '/api/v1/orders'
    );
    expect(titleWins.message).toBe('Validation Failed');
    expect(titleWins.detail).toBeNull();

    const fieldWins = await parseApiError(
      jsonResponse(
        {
          errors: { Quantity: ['Field message.'] }
        },
        400
      ),
      '/api/v1/orders'
    );
    expect(fieldWins.message).toBe('Field message.');
    expect(fieldWins.title).toBeNull();
    expect(fieldWins.detail).toBeNull();
  });

  it('throws ApiError from createOrder on HTTP 400 validation problem', async () => {
    fetchMock.mockResolvedValueOnce(
      jsonResponse(
        {
          title: 'One or more validation errors occurred.',
          detail: 'Please check your order input.',
          errors: {
            QUANTITY: ['Quantity must be between 1 and 1000.']
          }
        },
        400
      )
    );

    await expect(createOrder('item-1', 0)).rejects.toMatchObject({
      name: 'ApiError',
      status: 400,
      title: 'One or more validation errors occurred.',
      detail: 'Please check your order input.',
      message: 'Please check your order input.',
      fieldErrors: {
        quantity: ['Quantity must be between 1 and 1000.']
      }
    });

    const createInit = fetchMock.mock.calls[0]?.[1];
    expect(createInit?.credentials).toBe('same-origin');
    expect(createInit?.method).toBe('POST');
    expect(new Headers(createInit?.headers).get('X-CSRF')).toBe('1');
    expect(new Headers(createInit?.headers).get('Content-Type')).toBe('application/json');
  });
});

describe('Order form validation and alerts', () => {
  const fetchMock = vi.fn<typeof fetch>();

  beforeEach(() => {
    fetchMock.mockReset();
    vi.stubGlobal('fetch', fetchMock);
  });

  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  async function renderSignedInApp(options?: {
    catalog?: CatalogItem[];
    onCreateOrder?: () => Promise<Response> | Response;
  }) {
    const catalog = options?.catalog ?? sampleCatalog;
    fetchMock.mockImplementation(async (input, init) => {
      const url = String(input);
      if (url === '/bff/user') return jsonResponse(authenticatedUser);
      if (url === '/api/v1/catalog/items?limit=50') return jsonResponse(catalog);
      if (url === '/api/v1/orders?limit=50') return jsonResponse(sampleOrders);
      if (url === '/api/v1/orders' && init?.method === 'POST') {
        if (options?.onCreateOrder) {
          return options.onCreateOrder();
        }
        return jsonResponse(sampleOrders[0], 201);
      }
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);
    await screen.findByLabelText('Catalog Item');
    if (catalog.length > 0) {
      await screen.findByText('SKU-100');
    } else {
      await screen.findByText('No catalog items available.');
    }
  }

  it('validates empty catalog selection, sets ARIA error attributes, moves focus, and clears on change', async () => {
    await renderSignedInApp({ catalog: sampleCatalog });

    const select = screen.getByLabelText('Catalog Item') as HTMLSelectElement;
    expect(select.required).toBe(true);
    expect(select.getAttribute('aria-required')).toBe('true');

    fireEvent.change(select, { target: { value: '' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create Order' }));

    const inlineError = document.getElementById('catalog-select-error');
    expect(inlineError?.textContent).toContain('Select a catalog item');
    expect(select.getAttribute('aria-invalid')).toBe('true');
    expect(select.getAttribute('aria-describedby')).toBe('catalog-select-error');
    expect(document.activeElement).toBe(select);

    await waitFor(() => {
      expect(screen.getByRole('status').textContent).toBe(
        'Please fix the highlighted order form errors before submitting (1 error): Select a catalog item before placing an order.'
      );
    });

    // Did not POST to /api/v1/orders
    expect(
      fetchMock.mock.calls.some(([url, init]) => String(url) === '/api/v1/orders' && init?.method === 'POST')
    ).toBe(false);

    // Clearing the error on edit
    fireEvent.change(select, { target: { value: 'item-2' } });
    expect(document.getElementById('catalog-select-error')).toBeNull();
    expect(select.getAttribute('aria-invalid')).toBeNull();
  });

  it('keeps cleared quantity empty and validates cleared or out-of-range quantities', async () => {
    await renderSignedInApp({ catalog: sampleCatalog });

    const qtyInput = screen.getByLabelText('Quantity') as HTMLInputElement;
    expect(qtyInput.required).toBe(true);
    expect(qtyInput.getAttribute('aria-required')).toBe('true');

    // Clearing input stays empty instead of coercing to 0
    fireEvent.change(qtyInput, { target: { value: '' } });
    expect(qtyInput.value).toBe('');

    fireEvent.click(screen.getByRole('button', { name: 'Create Order' }));

    const clearedError = document.getElementById('qty-input-error');
    expect(clearedError?.textContent).toContain('Enter a quantity between 1 and 1000');
    expect(qtyInput.getAttribute('aria-invalid')).toBe('true');
    expect(qtyInput.getAttribute('aria-describedby')).toBe('qty-input-error');
    expect(document.activeElement).toBe(qtyInput);

    // Out-of-range value
    fireEvent.change(qtyInput, { target: { value: '1001' } });
    expect(document.getElementById('qty-input-error')).toBeNull();

    fireEvent.click(screen.getByRole('button', { name: 'Create Order' }));
    const rangeError = document.getElementById('qty-input-error');
    expect(rangeError?.textContent).toContain('Quantity must be a whole number between 1 and 1000');
    expect(document.activeElement).toBe(qtyInput);

    // Fractional value
    fireEvent.change(qtyInput, { target: { value: '2.5' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create Order' }));
    expect(document.getElementById('qty-input-error')?.textContent).toContain('whole number');
  });

  it('announces multi-field client-side validation summary via status live region while keeping focus on first invalid field', async () => {
    await renderSignedInApp({ catalog: sampleCatalog });

    const select = screen.getByLabelText('Catalog Item') as HTMLSelectElement;
    const qtyInput = screen.getByLabelText('Quantity') as HTMLInputElement;

    fireEvent.change(select, { target: { value: '' } });
    fireEvent.change(qtyInput, { target: { value: '' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create Order' }));

    expect(document.activeElement).toBe(select);
    expect(document.getElementById('catalog-select-error')?.textContent).toContain('Select a catalog item');
    expect(document.getElementById('qty-input-error')?.textContent).toContain('Enter a quantity between 1 and 1000');

    await waitFor(() => {
      expect(screen.getByRole('status').textContent).toBe(
        'Please fix the highlighted order form errors before submitting (2 errors): Select a catalog item before placing an order. Enter a quantity between 1 and 1000.'
      );
    });
  });

  it('maps HTTP 400 Problem Details field errors to inline field errors and focuses first invalid field', async () => {
    await renderSignedInApp({
      catalog: sampleCatalog,
      onCreateOrder: () =>
        jsonResponse(
          {
            title: 'One or more validation errors occurred.',
            status: 400,
            errors: {
              CatalogItemId: ["Catalog item 'item-1' was not found."]
            }
          },
          400
        )
    });

    const select = screen.getByLabelText('Catalog Item') as HTMLSelectElement;
    fireEvent.click(screen.getByRole('button', { name: 'Create Order' }));

    await waitFor(() => {
      expect(document.getElementById('catalog-select-error')?.textContent).toBe(
        "Catalog item 'item-1' was not found."
      );
    });

    expect(select.getAttribute('aria-invalid')).toBe('true');
    expect(select.getAttribute('aria-describedby')).toBe('catalog-select-error');
    expect(document.activeElement).toBe(select);
    expect(screen.getByText('One or more validation errors occurred.')).toBeTruthy();

    await waitFor(() => {
      expect(screen.getByRole('status').textContent).toBe(
        "One or more validation errors occurred (1 error): Catalog item 'item-1' was not found."
      );
    });
  });

  it('announces HTTP 400 multi-field Problem Details errors via status live region while keeping focus on first invalid field', async () => {
    await renderSignedInApp({
      catalog: sampleCatalog,
      onCreateOrder: () =>
        jsonResponse(
          {
            title: 'One or more validation errors occurred.',
            status: 400,
            errors: {
              CatalogItemId: ["Catalog item 'item-1' was not found."],
              Quantity: ['Quantity must be between 1 and 1000.']
            }
          },
          400
        )
    });

    const select = screen.getByLabelText('Catalog Item') as HTMLSelectElement;
    fireEvent.click(screen.getByRole('button', { name: 'Create Order' }));

    await waitFor(() => {
      expect(document.getElementById('catalog-select-error')?.textContent).toBe(
        "Catalog item 'item-1' was not found."
      );
      expect(document.getElementById('qty-input-error')?.textContent).toBe(
        'Quantity must be between 1 and 1000.'
      );
    });

    expect(document.activeElement).toBe(select);
    await waitFor(() => {
      expect(screen.getByRole('status').textContent).toBe(
        "One or more validation errors occurred (2 errors): Catalog item 'item-1' was not found. Quantity must be between 1 and 1000."
      );
    });
  });

  it('shows fallback message in order error summary and focuses summary for non-Problem-Details failures', async () => {
    await renderSignedInApp({
      catalog: sampleCatalog,
      onCreateOrder: () =>
        new Response('<html><body>Bad Gateway</body></html>', {
          status: 502,
          headers: { 'Content-Type': 'text/html' }
        })
    });

    fireEvent.click(screen.getByRole('button', { name: 'Create Order' }));

    const summaryText = await screen.findByText(
      'API request to /api/v1/orders failed (HTTP 502).'
    );
    const summaryContainer = summaryText.closest('.order-error-summary') as HTMLElement;
    expect(summaryContainer).toBeTruthy();
    expect(summaryContainer.getAttribute('tabindex')).toBe('-1');
    expect(document.activeElement).toBe(summaryContainer);

    await waitFor(() => {
      expect(screen.getByRole('status').textContent).toBe('');
    });
  });
});

describe('App render isolation and DataTable memoization', () => {
  const fetchMock = vi.fn<typeof fetch>();

  beforeEach(() => {
    fetchMock.mockReset();
    dataTableRenderCounts.clear();
    vi.stubGlobal('fetch', fetchMock);
  });

  afterEach(() => {
    cleanup();
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
  });

  it('causes zero DataTable re-renders on form input and status announcements, and only re-renders orders table on order creation', async () => {
    const createOrderDeferred = createDeferred<Response>();
    const pendingFrames = new Map<number, FrameRequestCallback>();
    let nextFrameId = 1;

    vi.spyOn(window, 'requestAnimationFrame').mockImplementation((cb) => {
      const id = nextFrameId++;
      pendingFrames.set(id, cb);
      return id;
    });
    vi.spyOn(window, 'cancelAnimationFrame').mockImplementation((id) => {
      pendingFrames.delete(id);
    });

    const flushAnimationFrames = () => {
      const callbacks = Array.from(pendingFrames.values());
      pendingFrames.clear();
      act(() => {
        for (const cb of callbacks) {
          cb(performance.now());
        }
      });
    };

    fetchMock.mockImplementation(async (input, init) => {
      const url = String(input);
      if (url === '/bff/user') return jsonResponse(authenticatedUser);
      if (url === '/api/v1/catalog/items?limit=50') return jsonResponse(sampleCatalog);
      if (url === '/api/v1/orders?limit=50') return jsonResponse(sampleOrders);
      if (url === '/api/v1/orders' && init?.method === 'POST') {
        return createOrderDeferred.promise;
      }
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);

    await screen.findByText('SKU-100');
    await screen.findByText('$59.98');
    flushAnimationFrames();

    const catalogBefore = dataTableRenderCounts.get('Public catalog items') ?? 0;
    const ordersBefore = dataTableRenderCounts.get('Your orders') ?? 0;

    expect(catalogBefore).toBeGreaterThan(0);
    expect(ordersBefore).toBeGreaterThan(0);

    // 1. Changing #catalog-select should not re-render either DataTable.
    const select = screen.getByLabelText('Catalog Item') as HTMLSelectElement;
    fireEvent.change(select, { target: { value: 'item-2' } });
    expect(select.value).toBe('item-2');

    // 2. Editing #qty-input multiple times should not re-render either DataTable.
    const qtyInput = screen.getByLabelText('Quantity') as HTMLInputElement;
    fireEvent.change(qtyInput, { target: { value: '' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create Order' }));
    flushAnimationFrames();
    expect(screen.getByRole('status').textContent).toBe(
      'Please fix the highlighted order form errors before submitting (1 error): Enter a quantity between 1 and 1000.'
    );
    expect(dataTableRenderCounts.get('Public catalog items')).toBe(catalogBefore);
    expect(dataTableRenderCounts.get('Your orders')).toBe(ordersBefore);

    // Repeating an identical invalid submission clears then re-announces on the next animation frame.
    fireEvent.click(screen.getByRole('button', { name: 'Create Order' }));
    expect(screen.getByRole('status').textContent).toBe('');
    flushAnimationFrames();
    expect(screen.getByRole('status').textContent).toBe(
      'Please fix the highlighted order form errors before submitting (1 error): Enter a quantity between 1 and 1000.'
    );
    expect(dataTableRenderCounts.get('Public catalog items')).toBe(catalogBefore);
    expect(dataTableRenderCounts.get('Your orders')).toBe(ordersBefore);

    fireEvent.change(qtyInput, { target: { value: '3' } });
    fireEvent.change(qtyInput, { target: { value: '5' } });
    expect(qtyInput.value).toBe('5');

    expect(dataTableRenderCounts.get('Public catalog items')).toBe(catalogBefore);
    expect(dataTableRenderCounts.get('Your orders')).toBe(ordersBefore);

    // 3. Submitting starts order creation and announces status without re-rendering either DataTable.
    const submitButton = screen.getByRole('button', { name: 'Create Order' }) as HTMLButtonElement;
    fireEvent.click(submitButton);
    expect(submitButton.disabled).toBe(false);
    expect(submitButton.getAttribute('aria-disabled')).toBe('true');
    expect(submitButton.textContent).toBe('Placing...');

    flushAnimationFrames();
    expect(screen.getByRole('status').textContent).toBe('Placing order...');
    expect(dataTableRenderCounts.get('Public catalog items')).toBe(catalogBefore);
    expect(dataTableRenderCounts.get('Your orders')).toBe(ordersBefore);

    // 4. Completing order creation re-renders ONLY the orders DataTable, not the catalog DataTable.
    const createdOrder: OrderSummary = {
      id: 'order-2',
      customerSubjectId: 'user-1',
      catalogItemId: 'item-2',
      itemName: 'Gadget Plus',
      quantity: 5,
      unitPrice: 49.5,
      totalPrice: 247.5,
      createdAtUtc: '2026-12-21T10:00:00.000Z'
    };

    createOrderDeferred.resolve(jsonResponse(createdOrder, 201));

    await screen.findByText('$247.50');
    flushAnimationFrames();

    expect(screen.getByRole('status').textContent).toBe('Order placed for 5 Gadget Plus.');
    expect(dataTableRenderCounts.get('Public catalog items')).toBe(catalogBefore);
    expect(dataTableRenderCounts.get('Your orders')).toBe(ordersBefore + 1);
  });

  it('cancels pending requestAnimationFrame when unmounted during status announcement', () => {
    const rafSpy = vi.spyOn(window, 'requestAnimationFrame').mockReturnValue(42);
    const cancelSpy = vi.spyOn(window, 'cancelAnimationFrame').mockImplementation(() => {});

    fetchMock.mockImplementation(() => new Promise<Response>(() => {}));

    const { unmount } = render(<App />);
    expect(rafSpy).toHaveBeenCalled();

    unmount();
    expect(cancelSpy).toHaveBeenCalledWith(42);
  });
});

describe('AsyncActionButton keyboard focus management', () => {
  const fetchMock = vi.fn<typeof fetch>();

  beforeEach(() => {
    fetchMock.mockReset();
    vi.stubGlobal('fetch', fetchMock);
  });

  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('keeps focus on Create Order during and after success and blocks duplicate submissions', async () => {
    const createOrderDeferred = createDeferred<Response>();

    fetchMock.mockImplementation((input, init) => {
      const url = String(input);
      if (url === '/bff/user') return Promise.resolve(jsonResponse(authenticatedUser));
      if (url === '/api/v1/catalog/items?limit=50') return Promise.resolve(jsonResponse(sampleCatalog));
      if (url === '/api/v1/orders?limit=50') return Promise.resolve(jsonResponse(sampleOrders));
      if (url === '/api/v1/orders' && init?.method === 'POST') {
        return createOrderDeferred.promise;
      }
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);
    await screen.findByText('SKU-100');

    const submitButton = screen.getByRole('button', { name: 'Create Order' }) as HTMLButtonElement;
    submitButton.focus();
    expect(document.activeElement).toBe(submitButton);

    fireEvent.click(submitButton);

    expect(submitButton.disabled).toBe(false);
    expect(submitButton.getAttribute('aria-disabled')).toBe('true');
    expect(submitButton.textContent).toBe('Placing...');
    expect(document.activeElement).toBe(submitButton);

    // Second click and direct form submit while pending must not trigger another POST.
    fireEvent.click(submitButton);
    fireEvent.submit(submitButton.closest('form') as HTMLFormElement);

    const postCalls = fetchMock.mock.calls.filter(
      ([url, init]) => String(url) === '/api/v1/orders' && init?.method === 'POST'
    );
    expect(postCalls).toHaveLength(1);
    expect(document.activeElement).toBe(submitButton);

    const createdOrder: OrderSummary = {
      id: 'order-99',
      customerSubjectId: 'user-1',
      catalogItemId: 'item-1',
      itemName: 'Widget Pro',
      quantity: 1,
      unitPrice: 29.99,
      totalPrice: 29.99,
      createdAtUtc: '2026-12-21T11:00:00.000Z'
    };
    createOrderDeferred.resolve(jsonResponse(createdOrder, 201));

    await screen.findByText('$29.99');
    expect(submitButton.getAttribute('aria-disabled')).toBeNull();
    expect(submitButton.textContent).toBe('Create Order');
    expect(document.activeElement).toBe(submitButton);
  });

  it('keeps focus on Load more catalog items across intermediate pages and blocks duplicate clicks', async () => {
    const page2Deferred = createDeferred<Response>();
    const page2Catalog: CatalogItem[] = [
      { id: 'item-3', sku: 'SKU-300', name: 'Enterprise Pack', unitPrice: 199.0 }
    ];

    fetchMock.mockImplementation((input) => {
      const url = String(input);
      if (url === '/bff/user') return Promise.resolve(jsonResponse(authenticatedUser));
      if (url === '/api/v1/orders?limit=50') return Promise.resolve(jsonResponse(sampleOrders));
      if (url === '/api/v1/catalog/items?limit=50') {
        return Promise.resolve(jsonResponse(sampleCatalog, 200, { 'X-Next-Cursor': 'cursor-page-2' }));
      }
      if (url === '/api/v1/catalog/items?limit=50&cursor=cursor-page-2') {
        return page2Deferred.promise;
      }
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);
    await screen.findByText('SKU-100');

    const loadMoreBtn = screen.getByRole('button', {
      name: 'Load more catalog items'
    }) as HTMLButtonElement;
    loadMoreBtn.focus();
    expect(document.activeElement).toBe(loadMoreBtn);

    fireEvent.click(loadMoreBtn);
    expect(loadMoreBtn.disabled).toBe(false);
    expect(loadMoreBtn.getAttribute('aria-disabled')).toBe('true');
    expect(loadMoreBtn.textContent).toBe('Loading more...');
    expect(document.activeElement).toBe(loadMoreBtn);

    // Duplicate click while pending must be ignored.
    fireEvent.click(loadMoreBtn);
    const page2Calls = fetchMock.mock.calls.filter(
      ([url]) => String(url) === '/api/v1/catalog/items?limit=50&cursor=cursor-page-2'
    );
    expect(page2Calls).toHaveLength(1);

    page2Deferred.resolve(jsonResponse(page2Catalog, 200, { 'X-Next-Cursor': 'cursor-page-3' }));
    await screen.findByText('SKU-300');

    expect(loadMoreBtn.getAttribute('aria-disabled')).toBeNull();
    expect(loadMoreBtn.textContent).toBe('Load more catalog items');
    expect(document.activeElement).toBe(loadMoreBtn);
  });

  it('keeps focus on OrderForm Load more items across intermediate pages', async () => {
    const page2Deferred = createDeferred<Response>();
    const page2Catalog: CatalogItem[] = [
      { id: 'item-3', sku: 'SKU-300', name: 'Enterprise Pack', unitPrice: 199.0 }
    ];

    fetchMock.mockImplementation((input) => {
      const url = String(input);
      if (url === '/bff/user') return Promise.resolve(jsonResponse(authenticatedUser));
      if (url === '/api/v1/orders?limit=50') return Promise.resolve(jsonResponse(sampleOrders));
      if (url === '/api/v1/catalog/items?limit=50') {
        return Promise.resolve(jsonResponse(sampleCatalog, 200, { 'X-Next-Cursor': 'cursor-page-2' }));
      }
      if (url === '/api/v1/catalog/items?limit=50&cursor=cursor-page-2') {
        return page2Deferred.promise;
      }
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);
    await screen.findByText('SKU-100');

    const formLoadMoreBtn = screen.getByRole('button', {
      name: 'Load more items'
    }) as HTMLButtonElement;
    formLoadMoreBtn.focus();
    expect(document.activeElement).toBe(formLoadMoreBtn);

    fireEvent.click(formLoadMoreBtn);
    expect(formLoadMoreBtn.disabled).toBe(false);
    expect(formLoadMoreBtn.getAttribute('aria-disabled')).toBe('true');
    expect(document.activeElement).toBe(formLoadMoreBtn);

    page2Deferred.resolve(jsonResponse(page2Catalog, 200, { 'X-Next-Cursor': 'cursor-page-3' }));
    await screen.findByText('SKU-300');

    expect(formLoadMoreBtn.getAttribute('aria-disabled')).toBeNull();
    expect(document.activeElement).toBe(formLoadMoreBtn);
  });

  it('hands off focus to the first newly appended catalog row when Load more catalog items unmounts on final page', async () => {
    const finalPageCatalog: CatalogItem[] = [
      { id: 'item-3', sku: 'SKU-300', name: 'Enterprise Pack', unitPrice: 199.0 },
      { id: 'item-4', sku: 'SKU-400', name: 'Starter Kit', unitPrice: 19.0 }
    ];

    fetchMock.mockImplementation(async (input) => {
      const url = String(input);
      if (url === '/bff/user') return jsonResponse(authenticatedUser);
      if (url === '/api/v1/orders?limit=50') return jsonResponse(sampleOrders);
      if (url === '/api/v1/catalog/items?limit=50') {
        return jsonResponse(sampleCatalog, 200, { 'X-Next-Cursor': 'cursor-final' });
      }
      if (url === '/api/v1/catalog/items?limit=50&cursor=cursor-final') {
        return jsonResponse(finalPageCatalog);
      }
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);
    await screen.findByText('SKU-100');

    const loadMoreBtn = screen.getByRole('button', { name: 'Load more catalog items' });
    loadMoreBtn.focus();
    fireEvent.click(loadMoreBtn);

    await screen.findByText('SKU-300');
    expect(screen.queryByRole('button', { name: 'Load more catalog items' })).toBeNull();

    const firstNewRow = screen.getByText('SKU-300').closest('tr');
    expect(firstNewRow).toBeTruthy();
    expect(firstNewRow?.getAttribute('tabindex')).toBe('-1');
    await waitFor(() => {
      expect(document.activeElement).toBe(firstNewRow);
    });
  });

  it('hands off focus to the Public Catalog DataTable region when final page adds zero new rows', async () => {
    fetchMock.mockImplementation(async (input) => {
      const url = String(input);
      if (url === '/bff/user') return jsonResponse(authenticatedUser);
      if (url === '/api/v1/orders?limit=50') return jsonResponse(sampleOrders);
      if (url === '/api/v1/catalog/items?limit=50') {
        return jsonResponse(sampleCatalog, 200, { 'X-Next-Cursor': 'cursor-empty' });
      }
      if (url === '/api/v1/catalog/items?limit=50&cursor=cursor-empty') {
        return jsonResponse([]);
      }
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);
    await screen.findByText('SKU-100');

    const loadMoreBtn = screen.getByRole('button', { name: 'Load more catalog items' });
    loadMoreBtn.focus();
    fireEvent.click(loadMoreBtn);

    await waitFor(() => {
      expect(screen.queryByRole('button', { name: 'Load more catalog items' })).toBeNull();
    });

    const catalogRegion = screen.getByRole('region', { name: 'Public Catalog' });
    await waitFor(() => {
      expect(document.activeElement).toBe(catalogRegion);
    });
  });

  it('hands off focus to #catalog-select when OrderForm Load more items unmounts on final page', async () => {
    const finalPageCatalog: CatalogItem[] = [
      { id: 'item-3', sku: 'SKU-300', name: 'Enterprise Pack', unitPrice: 199.0 }
    ];

    fetchMock.mockImplementation(async (input) => {
      const url = String(input);
      if (url === '/bff/user') return jsonResponse(authenticatedUser);
      if (url === '/api/v1/orders?limit=50') return jsonResponse(sampleOrders);
      if (url === '/api/v1/catalog/items?limit=50') {
        return jsonResponse(sampleCatalog, 200, { 'X-Next-Cursor': 'cursor-final' });
      }
      if (url === '/api/v1/catalog/items?limit=50&cursor=cursor-final') {
        return jsonResponse(finalPageCatalog);
      }
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);
    await screen.findByText('SKU-100');

    const formLoadMoreBtn = screen.getByRole('button', { name: 'Load more items' });
    formLoadMoreBtn.focus();
    fireEvent.click(formLoadMoreBtn);

    await screen.findByText('SKU-300');
    expect(screen.queryByRole('button', { name: 'Load more items' })).toBeNull();

    const catalogSelect = screen.getByLabelText('Catalog Item');
    await waitFor(() => {
      expect(document.activeElement).toBe(catalogSelect);
    });
  });

  it('does not steal focus if the user tabs to another control while a pagination request is pending', async () => {
    const finalPageDeferred = createDeferred<Response>();
    const finalPageCatalog: CatalogItem[] = [
      { id: 'item-3', sku: 'SKU-300', name: 'Enterprise Pack', unitPrice: 199.0 }
    ];

    fetchMock.mockImplementation((input) => {
      const url = String(input);
      if (url === '/bff/user') return Promise.resolve(jsonResponse(authenticatedUser));
      if (url === '/api/v1/orders?limit=50') return Promise.resolve(jsonResponse(sampleOrders));
      if (url === '/api/v1/catalog/items?limit=50') {
        return Promise.resolve(jsonResponse(sampleCatalog, 200, { 'X-Next-Cursor': 'cursor-final' }));
      }
      if (url === '/api/v1/catalog/items?limit=50&cursor=cursor-final') {
        return finalPageDeferred.promise;
      }
      throw new Error(`Unexpected fetch URL: ${url}`);
    });

    render(<App />);
    await screen.findByText('SKU-100');

    const loadMoreBtn = screen.getByRole('button', { name: 'Load more catalog items' });
    loadMoreBtn.focus();
    fireEvent.click(loadMoreBtn);

    // User moves focus away to Quantity input while request is in flight.
    const qtyInput = screen.getByLabelText('Quantity');
    qtyInput.focus();
    expect(document.activeElement).toBe(qtyInput);

    finalPageDeferred.resolve(jsonResponse(finalPageCatalog));
    await screen.findByText('SKU-300');
    expect(screen.queryByRole('button', { name: 'Load more catalog items' })).toBeNull();

    // Allow microtasks to flush and confirm focus was not stolen.
    await Promise.resolve();
    expect(document.activeElement).toBe(qtyInput);
  });
});
