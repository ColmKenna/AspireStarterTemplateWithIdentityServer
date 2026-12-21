import { FormEvent, useCallback, useEffect, useRef, useState } from 'react';
import {
  ApiError,
  BffUser,
  CatalogItem,
  OrderSummary,
  createOrder,
  fetchBffUser,
  getCatalogItems,
  getOrders
} from './api/bffClient';
import { DataTable, DataTableColumn } from './components/DataTable';
import { SkipLink } from './components/SkipLink';

const MIN_ORDER_QUANTITY = 1;
const MAX_ORDER_QUANTITY = 1000;

interface OrderFieldErrors {
  catalogItemId?: string;
  quantity?: string;
}

type FocusTarget = 'catalogItemId' | 'quantity' | 'summary';

interface FocusRequest {
  target: FocusTarget;
  id: number;
}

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

function validateOrderForm(
  selectedItemId: string,
  quantityInput: string
): { errors: OrderFieldErrors; parsedQuantity: number | null } {
  const errors: OrderFieldErrors = {};

  if (!selectedItemId.trim()) {
    errors.catalogItemId = 'Select a catalog item before placing an order.';
  }

  const trimmedQuantity = quantityInput.trim();
  let parsedQuantity: number | null = null;
  if (trimmedQuantity === '') {
    errors.quantity = `Enter a quantity between ${MIN_ORDER_QUANTITY} and ${MAX_ORDER_QUANTITY}.`;
  } else if (!/^-?\d+$/.test(trimmedQuantity)) {
    errors.quantity = `Quantity must be a whole number between ${MIN_ORDER_QUANTITY} and ${MAX_ORDER_QUANTITY}.`;
  } else {
    const numericQuantity = Number(trimmedQuantity);
    if (
      !Number.isInteger(numericQuantity) ||
      numericQuantity < MIN_ORDER_QUANTITY ||
      numericQuantity > MAX_ORDER_QUANTITY
    ) {
      errors.quantity = `Quantity must be a whole number between ${MIN_ORDER_QUANTITY} and ${MAX_ORDER_QUANTITY}.`;
    } else {
      parsedQuantity = numericQuantity;
    }
  }

  return { errors, parsedQuantity };
}

export default function App() {
  const [user, setUser] = useState<BffUser | null>(null);
  const [catalog, setCatalog] = useState<CatalogItem[]>([]);
  const [orders, setOrders] = useState<OrderSummary[]>([]);
  const [selectedItemId, setSelectedItemId] = useState<string>('');
  const [quantity, setQuantity] = useState<string>('1');
  const [error, setError] = useState<string | null>(null);
  const [orderError, setOrderError] = useState<string | null>(null);
  const [fieldErrors, setFieldErrors] = useState<OrderFieldErrors>({});
  const [focusRequest, setFocusRequest] = useState<FocusRequest | null>(null);
  const [catalogLoading, setCatalogLoading] = useState<boolean>(true);
  const [ordersLoading, setOrdersLoading] = useState<boolean>(true);
  const [submitting, setSubmitting] = useState<boolean>(false);
  const [statusMessage, setStatusMessage] = useState<string>('');
  const statusFrameRef = useRef<number | null>(null);
  const catalogSelectRef = useRef<HTMLSelectElement | null>(null);
  const qtyInputRef = useRef<HTMLInputElement | null>(null);
  const orderErrorSummaryRef = useRef<HTMLDivElement | null>(null);
  const focusSeqRef = useRef<number>(0);

  const requestFocus = useCallback((target: FocusTarget) => {
    focusSeqRef.current += 1;
    setFocusRequest({ target, id: focusSeqRef.current });
  }, []);

  useEffect(() => {
    if (!focusRequest) return;

    const element =
      focusRequest.target === 'catalogItemId'
        ? catalogSelectRef.current
        : focusRequest.target === 'quantity'
          ? qtyInputRef.current
          : orderErrorSummaryRef.current;

    if (element) {
      element.focus();
      element.scrollIntoView?.({ block: 'nearest' });
    }
  }, [focusRequest]);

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
        if (items.length > 0) {
          setSelectedItemId((current) => current || items[0].id);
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

  async function handleOrderSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();

    const { errors: validationErrors, parsedQuantity } = validateOrderForm(
      selectedItemId,
      quantity
    );

    if (validationErrors.catalogItemId || validationErrors.quantity || parsedQuantity === null) {
      setFieldErrors(validationErrors);
      setOrderError('Please fix the highlighted order form errors before submitting.');
      announceStatus('');
      requestFocus(validationErrors.catalogItemId ? 'catalogItemId' : 'quantity');
      return;
    }

    setSubmitting(true);
    setError(null);
    setOrderError(null);
    setFieldErrors({});
    announceStatus('Placing order...');
    try {
      const created = await createOrder(selectedItemId, parsedQuantity);
      setOrders((prev) => [created, ...prev]);
      announceStatus(`Order placed for ${created.quantity} ${created.itemName}.`);
    } catch (err) {
      announceStatus('');
      if (err instanceof ApiError) {
        const mappedFieldErrors: OrderFieldErrors = {};
        if (err.fieldErrors.catalogItemId?.[0]) {
          mappedFieldErrors.catalogItemId = err.fieldErrors.catalogItemId[0];
        }
        if (err.fieldErrors.quantity?.[0]) {
          mappedFieldErrors.quantity = err.fieldErrors.quantity[0];
        }

        if (mappedFieldErrors.catalogItemId || mappedFieldErrors.quantity) {
          setFieldErrors(mappedFieldErrors);
          setOrderError(
            err.detail ?? err.title ?? 'Please fix the highlighted order form errors before submitting.'
          );
          requestFocus(mappedFieldErrors.catalogItemId ? 'catalogItemId' : 'quantity');
        } else {
          setFieldErrors({});
          setOrderError(err.message);
          requestFocus('summary');
        }
      } else {
        setFieldErrors({});
        setOrderError(err instanceof Error ? err.message : 'Order creation failed.');
        requestFocus('summary');
      }
    } finally {
      setSubmitting(false);
    }
  }

  const orderFieldErrorItems: Array<{ id: string; message: string }> = [];
  if (fieldErrors.catalogItemId) {
    orderFieldErrorItems.push({ id: 'catalog-select', message: fieldErrors.catalogItemId });
  }
  if (fieldErrors.quantity) {
    orderFieldErrorItems.push({ id: 'qty-input', message: fieldErrors.quantity });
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
            <DataTable
              caption="Public catalog items"
              ariaLabelledBy="catalog-heading"
              columns={catalogColumns}
              rows={catalog}
              getRowKey={(item) => item.id}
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
              {orderError && (
                <div
                  ref={orderErrorSummaryRef}
                  className="alert-error order-error-summary"
                  tabIndex={-1}
                >
                  <p className="order-error-summary-title">{orderError}</p>
                  {orderFieldErrorItems.length > 0 && (
                    <ul className="order-error-list">
                      {orderFieldErrorItems.map((item) => (
                        <li key={item.id}>
                          <a href={`#${item.id}`}>{item.message}</a>
                        </li>
                      ))}
                    </ul>
                  )}
                </div>
              )}

              <form onSubmit={handleOrderSubmit} className="form-row" noValidate>
                <div className="field">
                  <label htmlFor="catalog-select">Catalog Item</label>
                  <select
                    ref={catalogSelectRef}
                    id="catalog-select"
                    value={selectedItemId}
                    required
                    aria-required="true"
                    aria-invalid={fieldErrors.catalogItemId ? true : undefined}
                    aria-describedby={fieldErrors.catalogItemId ? 'catalog-select-error' : undefined}
                    onChange={(e) => {
                      setSelectedItemId(e.target.value);
                      if (fieldErrors.catalogItemId) {
                        setFieldErrors((prev) => ({ ...prev, catalogItemId: undefined }));
                      }
                    }}
                  >
                    <option value="">Select a catalog item</option>
                    {catalog.map((item) => (
                      <option key={item.id} value={item.id}>
                        {item.sku} - {item.name} (${item.unitPrice.toFixed(2)})
                      </option>
                    ))}
                  </select>
                  {fieldErrors.catalogItemId && (
                    <p id="catalog-select-error" className="field-error">
                      {fieldErrors.catalogItemId}
                    </p>
                  )}
                </div>
                <div className="field">
                  <label htmlFor="qty-input">Quantity</label>
                  <input
                    ref={qtyInputRef}
                    id="qty-input"
                    type="number"
                    min={MIN_ORDER_QUANTITY}
                    max={MAX_ORDER_QUANTITY}
                    step={1}
                    required
                    aria-required="true"
                    aria-invalid={fieldErrors.quantity ? true : undefined}
                    aria-describedby={fieldErrors.quantity ? 'qty-input-error' : undefined}
                    value={quantity}
                    onChange={(e) => {
                      setQuantity(e.target.value);
                      if (fieldErrors.quantity) {
                        setFieldErrors((prev) => ({ ...prev, quantity: undefined }));
                      }
                    }}
                  />
                  {fieldErrors.quantity && (
                    <p id="qty-input-error" className="field-error">
                      {fieldErrors.quantity}
                    </p>
                  )}
                </div>
                <button type="submit" className="btn btn-primary" disabled={submitting}>
                  {submitting ? 'Placing...' : 'Create Order'}
                </button>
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
