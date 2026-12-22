import type { ApiError } from '../api/bffClient';

export const MIN_ORDER_QUANTITY = 1;
export const MAX_ORDER_QUANTITY = 1000;
export const DEFAULT_VALIDATION_SUMMARY =
  'Please fix the highlighted order form errors before submitting.';

export interface OrderFieldErrors {
  catalogItemId?: string;
  quantity?: string;
}

export function hasOrderFieldErrors(errors: OrderFieldErrors): boolean {
  return Boolean(errors.catalogItemId || errors.quantity);
}

export function validateOrderForm(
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

export function formatValidationStatusMessage(
  summaryTitle: string,
  errors: OrderFieldErrors
): string {
  const messages: string[] = [];
  if (errors.catalogItemId) {
    messages.push(errors.catalogItemId);
  }
  if (errors.quantity) {
    messages.push(errors.quantity);
  }

  const count = messages.length;
  if (count === 0) {
    return summaryTitle;
  }

  const errorCountLabel = count === 1 ? '1 error' : `${count} errors`;
  const normalizedTitle = summaryTitle.trim().replace(/[.:\s]+$/, '');
  const normalizedMessages = messages.map((msg) => {
    const trimmed = msg.trim();
    return /[.!?]$/.test(trimmed) ? trimmed : `${trimmed}.`;
  });

  if (!normalizedTitle) {
    return `${errorCountLabel}: ${normalizedMessages.join(' ')}`;
  }

  return `${normalizedTitle} (${errorCountLabel}): ${normalizedMessages.join(' ')}`;
}

export function mapApiFieldErrors(err: ApiError): OrderFieldErrors {
  const mappedFieldErrors: OrderFieldErrors = {};
  if (err.fieldErrors.catalogItemId?.[0]) {
    mappedFieldErrors.catalogItemId = err.fieldErrors.catalogItemId[0];
  }
  if (err.fieldErrors.quantity?.[0]) {
    mappedFieldErrors.quantity = err.fieldErrors.quantity[0];
  }
  return mappedFieldErrors;
}

export function getApiValidationSummary(err: ApiError): string {
  return err.detail ?? err.title ?? DEFAULT_VALIDATION_SUMMARY;
}
