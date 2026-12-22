import type { CatalogItem } from '../api/bffClient';

export function getNewCatalogItems(
  existing: readonly CatalogItem[],
  incoming: readonly CatalogItem[]
): CatalogItem[] {
  const existingIds = new Set(existing.map((item) => item.id));
  return incoming.filter((item) => !existingIds.has(item.id));
}
