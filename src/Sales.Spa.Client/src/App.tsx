import { FormEvent, useCallback, useEffect, useRef, useState } from 'react';
import {
  BffUser,
  CatalogItem,
  OrderSummary,
  createOrder,
  fetchBffUser,
  getCatalogItems,
  getOrders
} from './api/bffClient';

export default function App() {
  const [user, setUser] = useState<BffUser | null>(null);
  const [catalog, setCatalog] = useState<CatalogItem[]>([]);
  const [orders, setOrders] = useState<OrderSummary[]>([]);
  const [selectedItemId, setSelectedItemId] = useState<string>('');
  const [quantity, setQuantity] = useState<number>(1);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState<boolean>(true);
  const [submitting, setSubmitting] = useState<boolean>(false);
  const [statusMessage, setStatusMessage] = useState<string>('');
  const statusFrameRef = useRef<number | null>(null);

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
    };
  }, []);

  useEffect(() => {
    let active = true;

    async function load() {
      announceStatus('Loading catalog and orders...');
      try {
        const [sessionUser, items] = await Promise.all([fetchBffUser(), getCatalogItems()]);
        if (!active) return;

        setUser(sessionUser);
        setCatalog(items);
        if (items.length > 0) {
          setSelectedItemId(items[0].id);
        }

        if (sessionUser.isAuthenticated) {
          const userOrders = await getOrders();
          if (active) {
            setOrders(userOrders);
          }
        }
      } catch (err) {
        if (active) {
          setError(err instanceof Error ? err.message : 'Unable to load application data.');
        }
      } finally {
        if (active) {
          setLoading(false);
          announceStatus('');
        }
      }
    }

    void load();
    return () => {
      active = false;
    };
  }, [announceStatus]);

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

      <main className="container main-content">
        <div className="visually-hidden" role="status" aria-live="polite" aria-atomic="true">
          {statusMessage}
        </div>

        {error && (
          <div className="alert-error" role="alert">
            {error}
          </div>
        )}

        <section className="card" aria-busy={loading}>
          <h1 id="catalog-heading">Public Catalog</h1>
          <p>Loaded through the YARP BFF (`/api/v1/catalog/items`) with zero tokens in the browser.</p>
          {loading ? (
            <p>Loading catalog...</p>
          ) : catalog.length === 0 ? (
            <p>No catalog items available.</p>
          ) : (
            <div className="table-scroll" role="region" aria-labelledby="catalog-heading" tabIndex={0}>
              <table className="table">
                <thead>
                  <tr>
                    <th>SKU</th>
                    <th>Name</th>
                    <th>Unit Price</th>
                  </tr>
                </thead>
                <tbody>
                  {catalog.map((item) => (
                    <tr key={item.id}>
                      <td className="cell-wrap">{item.sku}</td>
                      <td className="cell-wrap">{item.name}</td>
                      <td>${item.unitPrice.toFixed(2)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </section>

        <section className="card" aria-busy={loading}>
          <h2 id="orders-heading">Orders</h2>
          {loading ? (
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
              </form>

              {orders.length === 0 ? (
                <p>No orders placed yet.</p>
              ) : (
                <div className="table-scroll" role="region" aria-labelledby="orders-heading" tabIndex={0}>
                  <table className="table">
                    <thead>
                      <tr>
                        <th>Item</th>
                        <th>Quantity</th>
                        <th>Total</th>
                        <th>Created (UTC)</th>
                      </tr>
                    </thead>
                    <tbody>
                      {orders.map((order) => (
                        <tr key={order.id}>
                          <td className="cell-wrap">{order.itemName}</td>
                          <td>{order.quantity}</td>
                          <td>${order.totalPrice.toFixed(2)}</td>
                          <td>{new Date(order.createdAtUtc).toISOString()}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </>
          )}
        </section>
      </main>
    </>
  );
}
