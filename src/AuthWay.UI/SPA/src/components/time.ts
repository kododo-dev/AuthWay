const steps: [Intl.RelativeTimeFormatUnit, number][] = [['second', 60], ['minute', 60], ['hour', 24], ['day', 7]];

/** "5 min ago", or the date when it is more than a week ago. */
export function timeAgo(time: string, lang: string, now = Date.now()): string {
  const date = new Date(time);
  let value = (date.getTime() - now) / 1000;
  const format = new Intl.RelativeTimeFormat(lang, { numeric: 'auto', style: 'short' });
  for (const [unit, size] of steps) {
    if (Math.abs(value) < size) return format.format(Math.round(value), unit);
    value /= size;
  }
  return date.toLocaleDateString(lang, { dateStyle: 'medium' });
}

/** The exact time, for a tooltip. */
export const fullTime = (time: string, lang: string) =>
  new Date(time).toLocaleString(lang, { dateStyle: 'medium', timeStyle: 'short' });
