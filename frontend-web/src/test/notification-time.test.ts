import { describe, expect, it } from 'vitest';
import { formatNotificationTime } from '../features/notifications/lib/notification-time';

/**
 * Fecha relativa del feed (spec 009 T4): umbral de «ahora mismo», minutos/horas/
 * días redondeados con `count` para el plural i18next, fecha absoluta a partir
 * de 7 días o para marcas del futuro (reloj desincronizado: nunca «dentro de»),
 * y fallback `notifications.unknownDate` con `occurred-at` ausente/inválido.
 * El `t` se sustituye por un espía que devuelve `key[+count]` (el lib no depende
 * de react-i18next).
 */
const NOW = new Date('2026-12-23T12:00:00Z');

function spyTranslate(key: string, options?: Readonly<Record<string, unknown>>): string {
  const count = options?.count;
  return typeof count === 'number' ? `${key}:${String(count)}` : key;
}

function iso(secondsAgo: number): string {
  return new Date(NOW.getTime() - secondsAgo * 1000).toISOString();
}

describe('formatNotificationTime (spec 009 T4)', () => {
  it('occurred-at ausente o inválido cae a notifications.unknownDate', () => {
    expect(formatNotificationTime(undefined, 'es', spyTranslate, NOW)).toBe(
      'notifications.unknownDate',
    );
    expect(formatNotificationTime(null, 'es', spyTranslate, NOW)).toBe('notifications.unknownDate');
    expect(formatNotificationTime('no-es-una-fecha', 'es', spyTranslate, NOW)).toBe(
      'notifications.unknownDate',
    );
  });

  it('menos de un minuto es now (justNow)', () => {
    expect(formatNotificationTime(iso(30), 'es', spyTranslate, NOW)).toBe('notifications.justNow');
    expect(formatNotificationTime(iso(0), 'es', spyTranslate, NOW)).toBe('notifications.justNow');
  });

  it('minutos, horas y días pasan su count redondeado para el plural i18next', () => {
    expect(formatNotificationTime(iso(120), 'es', spyTranslate, NOW)).toBe(
      'notifications.minutesAgo:2',
    );
    expect(formatNotificationTime(iso(3 * 3600), 'es', spyTranslate, NOW)).toBe(
      'notifications.hoursAgo:3',
    );
    expect(formatNotificationTime(iso(4 * 86_400), 'es', spyTranslate, NOW)).toBe(
      'notifications.daysAgo:4',
    );
  });

  it('a partir de 7 días formatea fecha absoluta (sin claves relativas)', () => {
    const text = formatNotificationTime(iso(8 * 86_400), 'es', spyTranslate, NOW);
    expect(text).not.toContain('notifications.');
    expect(text).toMatch(/2026/u);
  });

  it('marca del futuro (reloj desincronizado) se muestra absoluta, nunca «dentro de»', () => {
    const text = formatNotificationTime(iso(-600), 'es', spyTranslate, NOW);
    expect(text).not.toContain('notifications.');
    expect(text).toMatch(/2026/u);
  });
});
