import { useCallback, useEffect, useRef, useState } from 'react';
import {
  ApiHttpError,
  BffUser,
  CatalogItem,
  DEFAULT_CATALOG_PAGE_LIMIT,
  OrderSummary,
  fetchBffUser,
  getCatalogPage,
  getOrders
} from '../api/bffClient';
import { getNewCatalogItems } from '../utils/catalogHelpers';
import { getErrorMessage, isAbortError } from '../utils/errorHelpers';

const INITIAL_LOAD_ERROR_FALLBACK = 'Unable to load application data.';
const LOAD_MORE_CATALOG_ERROR_FALLBACK = 'Unable to load more catalog items.';

export interface UseSalesAppDataOptions {
  announceStatus: (message: string) => void;
  recordAppendedCatalogItem: (itemId: string | null) => void;
}

export function useSalesAppData({
  announceStatus,
  recordAppendedCatalogItem
}: UseSalesAppDataOptions) {
  const [user, setUser] = useState<BffUser | null>(null);
  const [catalog, setCatalog] = useState<CatalogItem[]>([]);
  const [catalogNextCursor, setCatalogNextCursor] = useState<string | null>(null);
  const [loadingMoreCatalog, setLoadingMoreCatalog] = useState<boolean>(false);
  const [orders, setOrders] = useState<OrderSummary[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [catalogLoading, setCatalogLoading] = useState<boolean>(true);
  const [ordersLoading, setOrdersLoading] = useState<boolean>(true);

  const loadMoreAbortRef = useRef<AbortController | null>(null);
  const catalogRef = useRef<CatalogItem[]>(catalog);

  useEffect(() => {
    catalogRef.current = catalog;
  }, [catalog]);

  useEffect(() => {
    return () => {
      loadMoreAbortRef.current?.abort();
      loadMoreAbortRef.current = null;
    };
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
        const page = await getCatalogPage({ limit: DEFAULT_CATALOG_PAGE_LIMIT, signal });
        if (signal.aborted) return;

        setCatalog(page.items);
        setCatalogNextCursor(page.nextCursor);
      } catch (err) {
        if (!signal.aborted && !isAbortError(err)) {
          setError(getErrorMessage(err, INITIAL_LOAD_ERROR_FALLBACK));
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
            setError(getErrorMessage(userResult.reason, INITIAL_LOAD_ERROR_FALLBACK));
          }
          return;
        }

        const sessionUser = userResult.value;
        setUser(sessionUser);

        if (sessionUser.isAuthenticated) {
          if (ordersResult.status === 'fulfilled') {
            setOrders(ordersResult.value);
          } else if (!isAbortError(ordersResult.reason)) {
            setError(getErrorMessage(ordersResult.reason, INITIAL_LOAD_ERROR_FALLBACK));
          }
        } else if (
          ordersResult.status === 'rejected' &&
          !isAbortError(ordersResult.reason) &&
          !(ordersResult.reason instanceof ApiHttpError && ordersResult.reason.status === 401)
        ) {
          setError(getErrorMessage(ordersResult.reason, INITIAL_LOAD_ERROR_FALLBACK));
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

  const handleLoadMoreCatalog = useCallback(async () => {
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

      const nextItems = getNewCatalogItems(catalogRef.current, page.items);
      recordAppendedCatalogItem(nextItems[0]?.id ?? null);

      setCatalog((prev) => (nextItems.length === 0 ? prev : [...prev, ...nextItems]));
      setCatalogNextCursor(page.nextCursor);
      announceStatus(`Loaded ${page.items.length} more catalog items.`);
    } catch (err) {
      if (!controller.signal.aborted && !isAbortError(err)) {
        setError(getErrorMessage(err, LOAD_MORE_CATALOG_ERROR_FALLBACK));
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
  }, [announceStatus, catalogNextCursor, loadingMoreCatalog, recordAppendedCatalogItem]);

  return {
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
  };
}
