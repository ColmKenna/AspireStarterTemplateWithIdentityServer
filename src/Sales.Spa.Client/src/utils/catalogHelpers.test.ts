import { describe, expect, it } from 'vitest';
import type { CatalogItem } from '../api/bffClient';
import { getNewCatalogItems } from './catalogHelpers';

const item1: CatalogItem = { id: 'item-1', sku: 'SKU-100', name: 'Widget Pro', unitPrice: 29.99 };
const item2: CatalogItem = { id: 'item-2', sku: 'SKU-200', name: 'Gadget Plus', unitPrice: 49.5 };
const item3: CatalogItem = { id: 'item-3', sku: 'SKU-300', name: 'Enterprise Pack', unitPrice: 199.0 };
const item4: CatalogItem = { id: 'item-4', sku: 'SKU-400', name: 'Starter Kit', unitPrice: 19.0 };

describe('getNewCatalogItems', () => {
  it('filters out incoming items whose ids already exist while preserving order', () => {
    const result = getNewCatalogItems([item1, item2], [item2, item3, item1, item4]);
    expect(result).toEqual([item3, item4]);
  });

  it('returns all incoming items when existing list is empty', () => {
    expect(getNewCatalogItems([], [item1, item2])).toEqual([item1, item2]);
  });

  it('returns an empty array when all incoming items are duplicates or incoming is empty', () => {
    expect(getNewCatalogItems([item1, item2], [item1, item2])).toEqual([]);
    expect(getNewCatalogItems([item1, item2], [])).toEqual([]);
  });

  it('does not mutate the input arrays', () => {
    const existing = [item1];
    const incoming = [item1, item2];
    const result = getNewCatalogItems(existing, incoming);
    expect(existing).toEqual([item1]);
    expect(incoming).toEqual([item1, item2]);
    expect(result).toEqual([item2]);
  });
});
