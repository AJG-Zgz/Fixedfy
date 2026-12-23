/**
 * Fecha relativa de los items del feed (spec 009 T4): `occurred-at` se muestra
 * como tiempo relativo ligero (< 1 min «ahora mismo», minutos, horas, días) y
 * fecha absoluta a partir de 7 días (`Intl.DateTimeFormat` en el idioma activo,
 * patrón de 006/007) — sin dependencias nuevas (AGENTS §9) ni librerías de
 * dates. `occurred-at` ausente/inválido → `null` visual: la UI usa
 * `notifications.unknownDate`, espejo de `incident.unknownDate`.
 *
 * El plural lo resuelve i18next (`*_one`/`*_other` vía `count`); los textos
 * viven en los locales ES/EN, no se componen con `Intl.RelativeTimeFormat`.
 */

const MINUTE_SECONDS = 60;
const HOUR_SECONDS = 60 * MINUTE_SECONDS;
const DAY_SECONDS = 24 * HOUR_SECONDS;
const WEEK_DAYS = 7;

/** Firma mínima de traducción que consume este helper (`t` de react-i18next es assignable). */
export type NotificationTranslate = (
  key: string,
  options?: Readonly<Record<string, unknown>>,
) => string;

function parseIso(value: string | null | undefined): Date | null {
  if (typeof value !== 'string' || value.trim() === '') {
    return null;
  }
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? null : date;
}

/**
 * Texto relativo de `occurred-at`: «ahora mismo» (<60 s), «hace N minutos»
 * (<60 min), «hace N horas» (<24 h), «hace N días» (<7 d) o fecha absoluta.
 * Marcas de tiempo del futuro (reloj desincronizado) se muestran absolutas:
 * nunca «dentro de» en un feed. `null` → `notifications.unknownDate`.
 */
export function formatNotificationTime(
  occurredAt: string | null | undefined,
  language: string,
  t: NotificationTranslate,
  now: Date = new Date(),
): string {
  const date = parseIso(occurredAt);
  if (date === null) {
    return t('notifications.unknownDate');
  }
  const elapsedSeconds = (now.getTime() - date.getTime()) / 1000;
  if (elapsedSeconds < 0) {
    return new Intl.DateTimeFormat(language, { dateStyle: 'medium' }).format(date);
  }
  if (elapsedSeconds < MINUTE_SECONDS) {
    return t('notifications.justNow');
  }
  if (elapsedSeconds < HOUR_SECONDS) {
    return t('notifications.minutesAgo', { count: Math.round(elapsedSeconds / MINUTE_SECONDS) });
  }
  if (elapsedSeconds < DAY_SECONDS) {
    return t('notifications.hoursAgo', { count: Math.round(elapsedSeconds / HOUR_SECONDS) });
  }
  const days = Math.round(elapsedSeconds / DAY_SECONDS);
  if (days < WEEK_DAYS) {
    return t('notifications.daysAgo', { count: days });
  }
  return new Intl.DateTimeFormat(language, { dateStyle: 'medium' }).format(date);
}
