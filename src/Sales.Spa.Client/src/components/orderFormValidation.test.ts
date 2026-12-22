import { describe, expect, it } from 'vitest';
import { ApiError } from '../api/bffClient';
import {
  DEFAULT_VALIDATION_SUMMARY,
  MAX_ORDER_QUANTITY,
  MIN_ORDER_QUANTITY,
  formatValidationStatusMessage,
  getApiValidationSummary,
  hasOrderFieldErrors,
  mapApiFieldErrors,
  validateOrderForm
} from './orderFormValidation';

describe('validateOrderForm', () => {
  it('returns parsedQuantity and no errors for valid inputs', () => {
    expect(validateOrderForm('item-1', '5')).toEqual({
      errors: {},
      parsedQuantity: 5
    });
    expect(validateOrderForm('item-1', ` ${MIN_ORDER_QUANTITY} `)).toEqual({
      errors: {},
      parsedQuantity: MIN_ORDER_QUANTITY
    });
    expect(validateOrderForm('item-1', String(MAX_ORDER_QUANTITY))).toEqual({
      errors: {},
      parsedQuantity: MAX_ORDER_QUANTITY
    });
  });

  it('returns catalogItemId error when selected item is blank', () => {
    expect(validateOrderForm('   ', '2')).toEqual({
      errors: { catalogItemId: 'Select a catalog item before placing an order.' },
      parsedQuantity: 2
    });
  });

  it('returns quantity error for empty, non-integer, and out-of-range values', () => {
    expect(validateOrderForm('item-1', '   ')).toEqual({
      errors: {
        quantity: `Enter a quantity between ${MIN_ORDER_QUANTITY} and ${MAX_ORDER_QUANTITY}.`
      },
      parsedQuantity: null
    });

    expect(validateOrderForm('item-1', '2.5')).toEqual({
      errors: {
        quantity: `Quantity must be a whole number between ${MIN_ORDER_QUANTITY} and ${MAX_ORDER_QUANTITY}.`
      },
      parsedQuantity: null
    });

    expect(validateOrderForm('item-1', '0')).toEqual({
      errors: {
        quantity: `Quantity must be a whole number between ${MIN_ORDER_QUANTITY} and ${MAX_ORDER_QUANTITY}.`
      },
      parsedQuantity: null
    });

    expect(validateOrderForm('item-1', String(MAX_ORDER_QUANTITY + 1))).toEqual({
      errors: {
        quantity: `Quantity must be a whole number between ${MIN_ORDER_QUANTITY} and ${MAX_ORDER_QUANTITY}.`
      },
      parsedQuantity: null
    });
  });

  it('returns both field errors when both inputs are invalid', () => {
    const result = validateOrderForm('', '-3');
    expect(result.parsedQuantity).toBeNull();
    expect(result.errors.catalogItemId).toBe('Select a catalog item before placing an order.');
    expect(result.errors.quantity).toBe(
      `Quantity must be a whole number between ${MIN_ORDER_QUANTITY} and ${MAX_ORDER_QUANTITY}.`
    );
  });
});

describe('formatValidationStatusMessage', () => {
  it('returns summaryTitle unchanged when there are no field errors', () => {
    expect(formatValidationStatusMessage('Form error.', {})).toBe('Form error.');
  });

  it('formats a single error with normalized punctuation', () => {
    expect(
      formatValidationStatusMessage('Please fix errors.: ', {
        quantity: 'Quantity is required'
      })
    ).toBe('Please fix errors (1 error): Quantity is required.');
  });

  it('formats multiple errors in catalogItemId then quantity order', () => {
    expect(
      formatValidationStatusMessage('Validation failed.', {
        catalogItemId: 'Select an item!',
        quantity: 'Must be positive'
      })
    ).toBe('Validation failed (2 errors): Select an item! Must be positive.');
  });

  it('omits title prefix when summaryTitle normalizes to empty', () => {
    expect(
      formatValidationStatusMessage(' . : ', {
        catalogItemId: 'Missing item'
      })
    ).toBe('1 error: Missing item.');
  });
});

describe('mapApiFieldErrors', () => {
  it('maps the first catalogItemId and quantity error messages from ApiError', () => {
    const err = new ApiError('Validation failed', 400, 'Bad Request', 'One or more errors', {
      catalogItemId: ['Item not found.', 'Second catalog error.'],
      quantity: ['Quantity exceeds stock.'],
      ignoredField: ['Should not be mapped.']
    });

    expect(mapApiFieldErrors(err)).toEqual({
      catalogItemId: 'Item not found.',
      quantity: 'Quantity exceeds stock.'
    });
  });

  it('returns an empty object when ApiError has no matching field errors', () => {
    const err = new ApiError('Server error', 500, 'Internal Server Error', null, {
      other: ['Other error']
    });

    expect(mapApiFieldErrors(err)).toEqual({});
    expect(hasOrderFieldErrors(mapApiFieldErrors(err))).toBe(false);
  });
});

describe('getApiValidationSummary', () => {
  it('prefers detail, then title, then default summary', () => {
    expect(
      getApiValidationSummary(new ApiError('msg', 400, 'Title', 'Detail'))
    ).toBe('Detail');
    expect(
      getApiValidationSummary(new ApiError('msg', 400, 'Title', null))
    ).toBe('Title');
    expect(
      getApiValidationSummary(new ApiError('msg', 400, null, null))
    ).toBe(DEFAULT_VALIDATION_SUMMARY);
  });
});
