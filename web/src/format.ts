// A value and its unit must not be split over two lines.
const NBSP = '\u00a0';

const count = (value: number, unit: string) => `${value}${NBSP}${unit}${value === 1 ? '' : 's'}`;

/** For example "2 days 13 h", "1 h 50 min" or "3 min". */
export function formatDuration(milliseconds: number): string {
  const minutes = Math.max(0, Math.floor(milliseconds / 60_000));
  const hours = Math.floor(minutes / 60);
  const days = Math.floor(hours / 24);
  if (days > 0) {
    return count(days, 'day') + (hours % 24 ? `${NBSP}${hours % 24}${NBSP}h` : '');
  }

  if (hours > 0) {
    return `${hours}${NBSP}h` + (minutes % 60 ? `${NBSP}${minutes % 60}${NBSP}min` : '');
  }

  return `${minutes}${NBSP}min`;
}

/** Only the largest unit, for lists. */
export function formatAge(createdAt: string, now: number): string {
  const minutes = Math.max(0, Math.floor((now - Date.parse(createdAt)) / 60_000));
  if (minutes < 60) {
    return `${minutes}${NBSP}min`;
  }

  const hours = Math.floor(minutes / 60);
  return hours < 24 ? `${hours}${NBSP}h` : count(Math.floor(hours / 24), 'day');
}

const dateTime = new Intl.DateTimeFormat('en-GB', {
  day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit',
});

/** For example "21 Dec, 08:55", in the time zone of the browser. */
export const formatDateTime = (value: string) => dateTime.format(new Date(value)).replaceAll(' ', NBSP);

const wholeNumber = new Intl.NumberFormat('en-GB');

/** For example "2,610 records". */
export const formatRecords = (value: number) => `${wholeNumber.format(value)}${NBSP}record${value === 1 ? '' : 's'}`;

/** The API's own texts have plain numbers, such as "2610 unsent records". */
export const formatRecordNumbers = (text: string) =>
  text.replace(/\d+(?= unsent records?\b)/g, digits => wholeNumber.format(Number(digits)));

export const capitalize = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);
