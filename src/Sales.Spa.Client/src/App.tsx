import { FormEvent, useCallback, useEffect, useRef, useState } from 'react';
import {
  BffUser,
  CatalogItem,
  DEFAULT_CATALOG_PAGE_LIMIT,
  OrderSummary,
  createOrder,
  fetchBffUser,
  getCatalogPage,
  getOrders
} from './api/bffClient';
import { DataTable, DataTableColumn } from './components/DataTable';
import { SkipLink } from './components/SkipLink';

const catalogColumns: readonly DataTableColumn<CatalogItem>[] = [
  { header: 'SKU', cellClassName: 'cell-wrap', render: (item) => item.sku },
  { header: 'Name', cellClassName: 'cell-wrap', render: (item) => item.name },
  { header: 'Unit Price', render: (item) => `$${item.unitPrice.toFixed(2)}` }
];

const orderColumns: readonly DataTableColumn<OrderSummary>[] = [
  { header: 'Item', cellClassName: 'cell-wrap', render: (order) => order.itemName },
  { header: 'Quantity', render: (order) => order.quantity },
  { header: 'Total', render: (order) => `$${order.totalPrice.toFixed(2)}` },
  { header: 'Created (UTC)', render: (order) => new Date(order.createdAtUtc).toISOString() }
];

function isAbortError(err: unknown): boolean {
  return (
    (err instanceof DOMException || err instanceof Error) &&
    err.name === 'AbortError'
  );
}

export default function App() {
  const [user, setUser] = useState<BffUser | null>(null);
  const [catalog, setCatalog] = useState<CatalogItem[]>([]);
  const [catalogNextCursor, setCatalogNextCursor] = useState<string | null>(null);
  const [loadingMoreCatalog, setLoadingMoreCatalog] = useState<boolean>(false);
  const [orders, setOrders] = useState<OrderSummary[]>([]);
  const [selectedItemId, setSelectedItemId] = useState<string>('');
  const [quantity, setQuantity] = useState<number>(1);
  const [error, setError] = useState<string | null>(null);
  const [catalogLoading, setCatalogLoading] = useState<boolean>(true);
  const [ordersLoading, setOrdersLoading] = useState<boolean>(true);
  const [submitting, setSubmitting] = useState<boolean>(false);
  const [statusMessage, setStatusMessage] = useState<string>('');
  const statusFrameRef = useRef<number | null>(null);
  const loadMoreAbortRef = useRef<AbortController | null>(null);

  const announceStatus = useCallback((message: string) => {
    if (statusFrameRef.current !== null) {
      window.cancelAnimationFrame(statusFrameRef.current);
      statusFrameRef.current = null;
    }

    setStatusMessage('');
    if (!message) {
      return;
    }

    statusFrameRef.current = window.requestAnimationFrame(() => {
      statusFrameRef.current = null;
      setStatusMessage(message);
    });
  }, []);

  useEffect(() => {
    return () => {
      if (statusFrameRef.current !== null) {
        window.cancelAnimationFrame(statusFrameRef.current);
        statusFrameRef.current = null;
      }
      loadMoreAbortRef.current?.abort();
      loadMoreAbortRef.current = null;
    };
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    let remaining = 2;

    const markDone = () => {
      remaining -= 1;
      if (remaining === 0 && !signal.aborted) {
        announceStatus('');
      }
    };

    announceStatus('Loading catalog and orders...');

    async function loadCatalog() {
      try {
        const page = await getCatalogPage({ limit: DEFAULT_CATALOG_PAGE_LIMIT, signal });
        if (signal.aborted) return;

        setCatalog(page.items);
        setCatalogNextCursor(page.nextCursor);
        if (page.items.length > 0) {
          setSelectedItemId((current) => current || page.items[0].id);
        }
      } catch (err) {
        if (!signal.aborted && !isAbortError(err)) {
          setError(err instanceof Error ? err.message : 'Unable to load application data.');
        }
      } finally {
        if (!signal.aborted) {
          setCatalogLoading(false);
        }
        markDone();
      }
    }

    async function loadSessionAndOrders() {
      try {
        const sessionUser = await fetchBffUser(signal);
        if (signal.aborted) return;

        setUser(sessionUser);

        if (sessionUser.isAuthenticated) {
          const userOrders = await getOrders({ signal });
          if (!signal.aborted) {
            setOrders(userOrders);
          }
        }
      } catch (err) {
        if (!signal.aborted && !isAbortError(err)) {
          setError(err instanceof Error ? err.message : 'Unable to load application data.');
        }
      } finally {
        if (!signal.aborted) {
          setOrdersLoading(false);
        }
        markDone();
      }
    }

    void loadCatalog();
    void loadSessionAndOrders();

    return () => {
      controller.abort();
    };
  }, [announceStatus]);

  async function handleLoadMoreCatalog() {
    if (!catalogNextCursor || loadingMoreCatalog) return;

    loadMoreAbortRef.current?.abort();
    const controller = new AbortController();
    loadMoreAbortRef.current = controller;

    setLoadingMoreCatalog(true);
    setError(null);
    announceStatus('Loading more catalog items...');
    try {
      const page = await getCatalogPage({
        limit: DEFAULT_CATALOG_PAGE_LIMIT,
        cursor: catalogNextCursor,
        signal: controller.signal
      });
      if (controller.signal.aborted) return;

      setCatalog((prev) => {
        const existingIds = new Set(prev.map((item) => item.id));
        const nextItems = page.items.filter((item) => !existingIds.has(item.id));
        return nextItems.length === 0 ? prev : [...prev, ...nextItems];
      });
      setCatalogNextCursor(page.nextCursor);
      announceStatus(`Loaded ${page.items.length} more catalog items.`);
    } catch (err) {
      if (!controller.signal.aborted && !isAbortError(err)) {
        setError(err instanceof Error ? err.message : 'Unable to load more catalog items.');
        announceStatus('');
      }
    } finally {
      if (loadMoreAbortRef.current === controller) {
        loadMoreAbortRef.current = null;
      }
      if (!controller.signal.aborted) {
        setLoadingMoreCatalog(false);
      }
    }
  }

  async function handleOrderSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!selectedItemId) return;

    setSubmitting(true);
    setError(null);
    announceStatus('Placing order...');
    try {
      const created = await createOrder(selectedItemId, quantity);
      setOrders((prev) => [created, ...prev]);
      announceStatus(`Order placed for ${created.quantity} ${created.itemName}.`);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Order creation failed.');
      announceStatus('');
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <>
      <SkipLink />
      <header className="site-header">
        <div className="container header-row">
          <span className="brand">Sales SPA (React + TypeScript + BFF)</span>
          <div className="auth-controls">
            {user?.isAuthenticated ? (
              <>
                <span className="user-badge">{user.name ?? user.sub ?? 'Signed in'}</span>
                <form method="post" action={user.logoutUrl}>
                  <input type="hidden" name="__RequestVerificationToken" value={user.csrfToken} />
                  <button type="submit" className="btn btn-secondary">
                    Sign out
                  </button>
                </form>
              </>
            ) : (
              <a className="btn btn-primary" href="/bff/login?returnUrl=/">
                Sign in
              </a>
            )}
          </div>
        </div>
      </header>

      <main id="main-content" className="container main-content" tabIndex={-1}>
        <div className="visually-hidden" role="status" aria-live="polite" aria-atomic="true">
          {statusMessage}
        </div>
        {error && (
          <div className="alert-error" role="alert">
            {error}
          </div>
        )}

        <section className="card" aria-busy={catalogLoading}>
          <h1 id="catalog-heading">Public Catalog</h1>
          <p>Loaded through the YARP BFF (`/api/v1/catalog/items`) with zero tokens in the browser.</p>
          {catalogLoading ? (
            <p>Loading catalog...</p>
          ) : catalog.length === 0 ? (
            <p>No catalog items available.</p>
          ) : (
            <>
              <DataTable
                caption="Public catalog items"
                ariaLabelledBy="catalog-heading"
                columns={catalogColumns}
                rows={catalog}
                getRowKey={(item) => item.id}
              />
              {catalogNextCursor && (
                <div className="pagination">
                  <button
                    type="button"
                    className="btn btn-secondary"
                    onClick={() => void handleLoadMoreCatalog()}
                    disabled={loadingMoreCatalog}
                  >
                    {loadingMoreCatalog ? 'Loading more...' : 'Load more catalog items'}
                  </button>
                </div>
              )}
            </>
          )}
        </section>

        <section className="card" aria-busy={ordersLoading}>
          <h2 id="orders-heading">Orders</h2>
          {ordersLoading ? (
            <p>Loading orders...</p>
          ) : !user?.isAuthenticated ? (
            <p>Sign in to view your orders or place a new order.</p>
          ) : (
            <>
              <form onSubmit={handleOrderSubmit} className="form-row">
                <div className="field">
                  <label htmlFor="catalog-select">Catalog Item</label>
                  <select
                    id="catalog-select"
                    value={selectedItemId}
                    onChange={(e) => setSelectedItemId(e.target.value)}
                  >
                    {catalog.map((item) => (
                      <option key={item.id} value={item.id}>
                        {item.sku} - {item.name} (${item.unitPrice.toFixed(2)})
                      </option>
                    ))}
                  </select>
                </div>
                <div className="field">
                  <label htmlFor="qty-input">Quantity</label>
                  <input
                    id="qty-input"
                    type="number"
                    min={1}
                    max={1000}
                    value={quantity}
                    onChange={(e) => setQuantity(Number(e.target.value))}
                  />
                </div>
                <button type="submit" className="btn btn-primary" disabled={submitting}>
                  {submitting ? 'Placing...' : 'Create Order'}
                </button>
                {catalogNextCursor && (
                  <button
                    type="button"
                    className="btn btn-secondary"
                    onClick={() => void handleLoadMoreCatalog()}
                    disabled={loadingMoreCatalog}
                  >
                    {loadingMoreCatalog ? 'Loading more...' : 'Load more items'}
                  </button>
                )}
              </form>

              {orders.length === 0 ? (
                <p>No orders placed yet.</p>
              ) : (
                <DataTable
                  caption="Your orders"
                  ariaLabelledBy="orders-heading"
                  columns={orderColumns}
                  rows={orders}
                  getRowKey={(order) => order.id}
                />
              )}
            </>
          )}
        </section>
      </main>
    </>
  );
}
