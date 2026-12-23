import { useSyncExternalStore } from 'react';
import { ApiError } from '../api/client';
import { en, type Messages } from './en';
import type { Language } from './plural';
import { sr } from './sr';

export type { Language, Messages };

export const LANGUAGE_KEY = 'glyphledger_language';
export const messages: Record<Language, Messages> = { en, sr };

/** The language someone picked, or null when they never did. */
export function storedLanguage(): Language | null {
  try {
    const stored = localStorage.getItem(LANGUAGE_KEY);
    return stored === 'en' || stored === 'sr' ? stored : null;
  } catch {
    return null;
  }
}

function detectLanguage(): Language {
  if (typeof window === 'undefined') return 'en';
  // Readers of these languages understand Serbian in Latin script.
  return storedLanguage() ?? (/^(sr|sh|bs|hr|cnr)\b/i.test(navigator.language) ? 'sr' : 'en');
}

let current = detectLanguage();
const listeners = new Set<() => void>();

export function setLanguage(language: Language): void {
  current = language;
  try {
    localStorage.setItem(LANGUAGE_KEY, language);
  } catch {
    // The choice then lasts until the page is reloaded.
  }
  listeners.forEach((listener) => listener());
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

export function useLanguage(): Language {
  return useSyncExternalStore(
    subscribe,
    () => current,
    () => 'en',
  );
}

export function useT(): Messages {
  return messages[useLanguage()];
}

/** The texts in the language of the moment, for event handlers. Components use useT. */
export function currentMessages(): Messages {
  return messages[current];
}

/** The number as a percentage, with the decimal comma where the language uses one. */
export function percent(t: Messages, value: number, digits = 1): string {
  const text = (value * 100).toFixed(digits);
  return `${t.locale ? text.replace('.', ',') : text}%`;
}

/** What to show for a failed request, for use in event handlers and effects. */
export function errorText(error: unknown, fallback: (t: Messages) => string): string {
  const t = currentMessages();
  if (!(error instanceof ApiError)) return fallback(t);
  const known = error.code ? t.errors[error.code] : undefined;
  if (known) return typeof known === 'string' ? known : known(error.args);
  return error.hasMessage ? error.message : t.requestFailed(error.status);
}
