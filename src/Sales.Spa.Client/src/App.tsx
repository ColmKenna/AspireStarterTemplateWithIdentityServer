import { useCallback, useEffect, useRef, useState } from 'react';
import {
  ApiHttpError,
  BffUser,
  CatalogItem,
  OrderSummary,
  fetchBffUser,
  getCatalogItems,
  getOrders
} from './api/bffClient';
import { DataTable, DataTableColumn } from './components/DataTable';
import { OrderForm } from './components/OrderForm';
import { SkipLink } from './components/SkipLink';
import { StatusAnnouncer, StatusAnnouncerHandle } from './components/StatusAnnouncer';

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

const getCatalogRowKey = (item: CatalogItem) => item.id;
const getOrderRowKey = (order: OrderSummary) => order.id;

function isAbortError(err: unknown): boolean {
  return (
    (err instanceof DOMException || err instanceof Error) &&
    err.name === 'AbortError'
  );
}

export default function App() {
  const [user, setUser] = useState<BffUser | null>(null);
  const [catalog, setCatalog] = useState<CatalogItem[]>([]);
  const [orders, setOrders] = useState<OrderSummary[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [catalogLoading, setCatalogLoading] = useState<boolean>(true);
  const [ordersLoading, setOrdersLoading] = useState<boolean>(true);
  const statusAnnouncerRef = useRef<StatusAnnouncerHandle | null>(null);

  const announceStatus = useCallback((message: string) => {
    statusAnnouncerRef.current?.announce(message);
  }, []);

  const handleOrderCreated = useCallback((created: OrderSummary) => {
    setOrders((prev) => [created, ...prev]);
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
        const items = await getCatalogItems(signal);
        if (signal.aborted) return;

        setCatalog(items);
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
        const [userResult, ordersResult] = await Promise.allSettled([
          fetchBffUser(signal),
          getOrders({ signal })
        ]);
        if (signal.aborted) return;

        if (userResult.status === 'rejected') {
          if (!isAbortError(userResult.reason)) {
            setError(
              userResult.reason instanceof Error
                ? userResult.reason.message
                : 'Unable to load application data.'
            );
          }
          return;
        }

        const sessionUser = userResult.value;
        setUser(sessionUser);

        if (sessionUser.isAuthenticated) {
          if (ordersResult.status === 'fulfilled') {
            setOrders(ordersResult.value);
          } else if (!isAbortError(ordersResult.reason)) {
            setError(
              ordersResult.reason instanceof Error
                ? ordersResult.reason.message
                : 'Unable to load application data.'
            );
          }
        } else if (
          ordersResult.status === 'rejected' &&
          !isAbortError(ordersResult.reason) &&
          !(ordersResult.reason instanceof ApiHttpError && ordersResult.reason.status === 401)
        ) {
          setError(
            ordersResult.reason instanceof Error
              ? ordersResult.reason.message
              : 'Unable to load application data.'
          );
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
        <StatusAnnouncer ref={statusAnnouncerRef} />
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
            <DataTable
              caption="Public catalog items"
              ariaLabelledBy="catalog-heading"
              columns={catalogColumns}
              rows={catalog}
              getRowKey={getCatalogRowKey}
            />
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
              <OrderForm
                catalog={catalog}
                onOrderCreated={handleOrderCreated}
                onError={setError}
                onStatus={announceStatus}
              />

              {orders.length === 0 ? (
                <p>No orders placed yet.</p>
              ) : (
                <DataTable
                  caption="Your orders"
                  ariaLabelledBy="orders-heading"
                  columns={orderColumns}
                  rows={orders}
                  getRowKey={getOrderRowKey}
                />
              )}
            </>
          )}
        </section>
      </main>
    </>
  );
}
