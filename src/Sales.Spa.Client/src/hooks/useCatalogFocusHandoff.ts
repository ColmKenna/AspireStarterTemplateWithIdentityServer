import { useCallback, useRef } from 'react';

export function useCatalogFocusHandoff() {
  const catalogTableRegionRef = useRef<HTMLDivElement | null>(null);
  const lastAppendedCatalogItemIdRef = useRef<string | null>(null);

  const recordAppendedCatalogItem = useCallback((itemId: string | null) => {
    lastAppendedCatalogItemIdRef.current = itemId;
  }, []);

  const handleCatalogLoadMoreUnmountFocus = useCallback(() => {
    const region = catalogTableRegionRef.current;
    if (!region || !region.isConnected) return;

    const targetRowKey = lastAppendedCatalogItemIdRef.current;
    let targetRow: HTMLTableRowElement | null = null;
    if (targetRowKey !== null) {
      const rows = region.querySelectorAll<HTMLTableRowElement>('tbody tr');
      for (const row of rows) {
        if (row.getAttribute('data-row-key') === targetRowKey) {
          targetRow = row;
          break;
        }
      }
    }

    const focusTarget = targetRow ?? region;
    focusTarget.focus();
    focusTarget.scrollIntoView?.({ block: 'nearest' });
  }, []);

  return {
    catalogTableRegionRef,
    recordAppendedCatalogItem,
    handleCatalogLoadMoreUnmountFocus
  };
}
