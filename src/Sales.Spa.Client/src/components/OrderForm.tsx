import { FormEvent, memo, useMemo, useState } from 'react';
import { CatalogItem, OrderSummary, createOrder } from '../api/bffClient';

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
  const [selectedItemId, setSelectedItemId] = useState<string>('');
  const [quantity, setQuantity] = useState<number>(1);
  const [submitting, setSubmitting] = useState<boolean>(false);

  const activeItemId = selectedItemId || catalog[0]?.id || '';

  const catalogOptions = useMemo(
    () =>
      catalog.map((item) => (
        <option key={item.id} value={item.id}>
          {item.sku} - {item.name} (${item.unitPrice.toFixed(2)})
        </option>
      )),
    [catalog]
  );

  async function handleOrderSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!activeItemId) return;

    setSubmitting(true);
    onError(null);
    onStatus('Placing order...');
    try {
      const created = await createOrder(activeItemId, quantity);
      onOrderCreated(created);
      onStatus(`Order placed for ${created.quantity} ${created.itemName}.`);
    } catch (err) {
      onError(err instanceof Error ? err.message : 'Order creation failed.');
      onStatus('');
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <form onSubmit={handleOrderSubmit} className="form-row">
      <div className="field">
        <label htmlFor="catalog-select">Catalog Item</label>
        <select
          id="catalog-select"
          value={activeItemId}
          onChange={(e) => setSelectedItemId(e.target.value)}
        >
          {catalogOptions}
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
      {hasMoreCatalog && onLoadMoreCatalog && (
        <button
          type="button"
          className="btn btn-secondary"
          onClick={onLoadMoreCatalog}
          disabled={loadingMoreCatalog}
        >
          {loadingMoreCatalog ? 'Loading more...' : 'Load more items'}
        </button>
      )}
    </form>
  );
}

OrderFormComponent.displayName = 'OrderForm';

export const OrderForm = memo(OrderFormComponent);
