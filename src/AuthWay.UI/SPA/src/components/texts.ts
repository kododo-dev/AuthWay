import type { UserField } from '../api/api';
import type { TranslationKeys } from '../i18n/translations';

/** A name from code as words: `JobTitle` is "Job title". */
const words = (name: string) => {
  const text = name.replace(/([a-z0-9])([A-Z])/g, '$1 $2').replace(/_/g, ' ').toLowerCase();
  return text.charAt(0).toUpperCase() + text.slice(1);
};

const own = (names: Record<string, string>, key: string) => (Object.hasOwn(names, key) ? names[key] : undefined);

export const fieldName = (t: TranslationKeys, f: UserField) => f.label ?? own(t.fieldNames, f.name) ?? words(f.name);

/** What an event says besides its name, in words. */
export function eventDetails(t: TranslationKeys, lang: string, type: string, details: Record<string, string | null> | null) {
  return Object.entries(details ?? {})
    // Whose account it is stands in its own column.
    .filter(([k]) => !(k === 'as' && type.startsWith('impersonation.')))
    .map(([k, v]) => `${own(t.detailNames, k) ?? words(k)}: ${detailValue(t, lang, type, k, v)}`)
    .join('. ');
}

function detailValue(t: TranslationKeys, lang: string, type: string, key: string, value: string | null) {
  if (value === null || value === '' || value === '(none)') return t.none;
  if (value === '(top)') return t.topOfTree;
  if (value === 'True') return t.yes;
  if (value === 'False') return t.no;
  if (key === 'until') {
    const date = new Date(value.replace(' ', 'T'));
    return isNaN(date.getTime()) ? value : date.toLocaleString(lang, { dateStyle: 'medium', timeStyle: 'short' });
  }
  if (type === 'signin.failed' && key === 'reason') return own(t.failureReasons, value) ?? value;
  if (key === 'about') return own(t.eventNames as Record<string, string>, value) ?? value;
  if (key === 'changed') return value.split(', ').map(x => own(t.changedFields, x) ?? x).join(', ');
  return value;
}
