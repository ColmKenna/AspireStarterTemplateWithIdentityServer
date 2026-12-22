import { describe, expect, it } from 'vitest';
import { getErrorMessage, isAbortError } from './errorHelpers';

describe('isAbortError', () => {
  it('returns true for DOMException with name AbortError', () => {
    expect(isAbortError(new DOMException('The operation was aborted.', 'AbortError'))).toBe(true);
  });

  it('returns true for Error with name AbortError', () => {
    const err = new Error('aborted');
    err.name = 'AbortError';
    expect(isAbortError(err)).toBe(true);
  });

  it('returns false for other Error instances and non-error values', () => {
    expect(isAbortError(new Error('network failure'))).toBe(false);
    expect(isAbortError(new DOMException('timeout', 'TimeoutError'))).toBe(false);
    expect(isAbortError({ name: 'AbortError' })).toBe(false);
    expect(isAbortError('AbortError')).toBe(false);
    expect(isAbortError(null)).toBe(false);
    expect(isAbortError(undefined)).toBe(false);
  });
});

describe('getErrorMessage', () => {
  it('returns err.message when given an Error instance', () => {
    expect(getErrorMessage(new Error('Request failed'), 'Fallback')).toBe('Request failed');
  });

  it('returns the fallback for non-Error thrown values', () => {
    expect(getErrorMessage('string error', 'Unable to load application data.')).toBe(
      'Unable to load application data.'
    );
    expect(getErrorMessage(null, 'Fallback message')).toBe('Fallback message');
    expect(getErrorMessage(undefined, 'Fallback message')).toBe('Fallback message');
    expect(getErrorMessage({ message: 'plain object' }, 'Fallback message')).toBe(
      'Fallback message'
    );
  });
});
