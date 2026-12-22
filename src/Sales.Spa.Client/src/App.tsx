import { useCallback, useRef } from 'react';
import { CatalogItem, OrderSummary } from './api/bffClient';
import { AsyncActionButton } from './components/AsyncActionButton';
import { DataTable, DataTableColumn } from './components/DataTable';
import { OrderForm } from './components/OrderForm';
import { SkipLink } from './components/SkipLink';
import { StatusAnnouncer, StatusAnnouncerHandle } from './components/StatusAnnouncer';
import { useCatalogFocusHandoff } from './hooks/useCatalogFocusHandoff';
import { useSalesAppData } from './hooks/useSalesAppData';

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

export default function App() {
  const statusAnnouncerRef = useRef<StatusAnnouncerHandle | null>(null);
  const announceStatus = useCallback((message: string) => {
    statusAnnouncerRef.current?.announce(message);
  }, []);

  const {
    catalogTableRegionRef,
    recordAppendedCatalogItem,
    handleCatalogLoadMoreUnmountFocus
  } = useCatalogFocusHandoff();

  const {
    user,
    orders,
    catalog,
    catalogNextCursor,
    loadingMoreCatalog,
    catalogLoading,
    ordersLoading,
    error,
    setError,
    handleOrderCreated,
    handleLoadMoreCatalog
  } = useSalesAppData({ announceStatus, recordAppendedCatalogItem });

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
        <div
          className={error ? 'alert-error' : 'visually-hidden'}
          role="alert"
          aria-atomic="true"
        >
          {error ?? ''}
        </div>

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
                getRowKey={getCatalogRowKey}
                regionRef={catalogTableRegionRef}
              />
              {catalogNextCursor && (
                <div className="pagination">
                  <AsyncActionButton
                    type="button"
                    className="btn btn-secondary"
                    onClick={() => void handleLoadMoreCatalog()}
                    pending={loadingMoreCatalog}
                    pendingLabel="Loading more..."
                    onUnmountFocusHandoff={handleCatalogLoadMoreUnmountFocus}
                  >
                    Load more catalog items
                  </AsyncActionButton>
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
              <OrderForm
                catalog={catalog}
                hasMoreCatalog={Boolean(catalogNextCursor)}
                loadingMoreCatalog={loadingMoreCatalog}
                onLoadMoreCatalog={handleLoadMoreCatalog}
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
