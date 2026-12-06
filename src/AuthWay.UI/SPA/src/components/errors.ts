import { ApiError } from '../api/api';

/** The messages of a failed request, e.g. Identity's password rules. */
export function messagesOf(error: unknown, fallback: string): string[] {
  if (error instanceof ApiError) {
    const fieldMessages = Object.values(error.errors).flat();
    return fieldMessages.length > 0 ? fieldMessages : error.messages.length > 0 ? error.messages : [fallback];
  }
  return [error instanceof Error ? error.message : fallback];
}

/** The messages for one field of the request, for the helper text of an input. */
export function fieldErrors(error: unknown, field: string): string | undefined {
  if (!(error instanceof ApiError)) return undefined;
  const key = Object.keys(error.errors).find(k => k.toLowerCase() === field.toLowerCase());
  return key ? error.errors[key].join(' ') : undefined;
}
