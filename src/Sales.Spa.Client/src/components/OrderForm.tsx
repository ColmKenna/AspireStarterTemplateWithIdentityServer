import { FormEvent, memo, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { ApiError, CatalogItem, OrderSummary, createOrder } from '../api/bffClient';
import { getErrorMessage } from '../utils/errorHelpers';
import { AsyncActionButton } from './AsyncActionButton';
import {
  DEFAULT_VALIDATION_SUMMARY,
  MAX_ORDER_QUANTITY,
  MIN_ORDER_QUANTITY,
  OrderFieldErrors,
  formatValidationStatusMessage,
  getApiValidationSummary,
  hasOrderFieldErrors,
  mapApiFieldErrors,
  validateOrderForm
} from './orderFormValidation';

type FocusTarget = 'catalogItemId' | 'quantity' | 'summary';

interface FocusRequest {
  target: FocusTarget;
  id: number;
}

export interface OrderFormProps {
  catalog: readonly CatalogItem[];
  hasMoreCatalog?: boolean;
  loadingMoreCatalog?: boolean;
  onLoadMoreCatalog?: () => void;
  onOrderCreated: (order: OrderSummary) => void;
  onError: (message: string | null) => void;
  onStatus: (message: string) => void;
}

function OrderFormComponent({
  catalog,
  hasMoreCatalog = false,
  loadingMoreCatalog = false,
  onLoadMoreCatalog,
  onOrderCreated,
  onError,
  onStatus
}: OrderFormProps) {
  const [selectedItemId, setSelectedItemId] = useState<string | null>(null);
  const [quantity, setQuantity] = useState<string>('1');
  const [orderError, setOrderError] = useState<string | null>(null);
  const [fieldErrors, setFieldErrors] = useState<OrderFieldErrors>({});
  const [focusRequest, setFocusRequest] = useState<FocusRequest | null>(null);
  const [submitting, setSubmitting] = useState<boolean>(false);

  const catalogSelectRef = useRef<HTMLSelectElement | null>(null);
  const qtyInputRef = useRef<HTMLInputElement | null>(null);
  const orderErrorSummaryRef = useRef<HTMLDivElement | null>(null);
  const focusSeqRef = useRef<number>(0);
  const submittingRef = useRef<boolean>(false);

  const activeItemId = selectedItemId === null ? (catalog[0]?.id ?? '') : selectedItemId;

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

  const catalogOptions = useMemo(
    () =>
      catalog.map((item) => (
        <option key={item.id} value={item.id}>
          {item.sku} - {item.name} (${item.unitPrice.toFixed(2)})
        </option>
      )),
    [catalog]
  );

  const handleLoadMoreUnmountFocus = useCallback(() => {
    const select = catalogSelectRef.current;
    if (select && select.isConnected) {
      select.focus();
      select.scrollIntoView?.({ block: 'nearest' });
    }
  }, []);

  const applyValidationErrors = (summaryTitle: string, errors: OrderFieldErrors) => {
    setFieldErrors(errors);
    setOrderError(summaryTitle);
    onStatus(formatValidationStatusMessage(summaryTitle, errors));
    requestFocus(errors.catalogItemId ? 'catalogItemId' : 'quantity');
  };

  const applySummaryError = (message: string) => {
    setFieldErrors({});
    setOrderError(message);
    onStatus('');
    requestFocus('summary');
  };

  async function handleOrderSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (submittingRef.current) return;

    const { errors: validationErrors, parsedQuantity } = validateOrderForm(
      activeItemId,
      quantity
    );

    if (parsedQuantity === null || hasOrderFieldErrors(validationErrors)) {
      applyValidationErrors(DEFAULT_VALIDATION_SUMMARY, validationErrors);
      return;
    }

    submittingRef.current = true;
    setSubmitting(true);
    onError(null);
    setOrderError(null);
    setFieldErrors({});
    onStatus('Placing order...');
    try {
      const created = await createOrder(activeItemId, parsedQuantity);
      onOrderCreated(created);
      onStatus(`Order placed for ${created.quantity} ${created.itemName}.`);
    } catch (err) {
      if (err instanceof ApiError) {
        const mappedFieldErrors = mapApiFieldErrors(err);
        if (hasOrderFieldErrors(mappedFieldErrors)) {
          applyValidationErrors(getApiValidationSummary(err), mappedFieldErrors);
          return;
        }
      }
      applySummaryError(getErrorMessage(err, 'Order creation failed.'));
    } finally {
      submittingRef.current = false;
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
            value={activeItemId}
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
            {catalogOptions}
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
        <AsyncActionButton
          type="submit"
          className="btn btn-primary"
          pending={submitting}
          pendingLabel="Placing..."
        >
          Create Order
        </AsyncActionButton>
        {hasMoreCatalog && onLoadMoreCatalog && (
          <AsyncActionButton
            type="button"
            className="btn btn-secondary"
            onClick={onLoadMoreCatalog}
            pending={loadingMoreCatalog}
            pendingLabel="Loading more..."
            onUnmountFocusHandoff={handleLoadMoreUnmountFocus}
          >
            Load more items
          </AsyncActionButton>
        )}
      </form>
    </>
  );
}

OrderFormComponent.displayName = 'OrderForm';

export const OrderForm = memo(OrderFormComponent);
