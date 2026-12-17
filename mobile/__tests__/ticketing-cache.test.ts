/**
 * Spec 006 T6 — `ticketing-cache.ts`: store observable con semántica React Query
 * (keys acotadas por sesión, TTL 15 s con reloj inyectable, dedup de cargas,
 * invalidación por prefijo, generaciones anti-escrituras obsoletas y purga en
 * transición de sesión — AGENTS.md §15). Sin React ni red.
 */
import {
  IDLE_SNAPSHOT,
  serializeQueryKey,
  TicketingQueryCache,
  TICKETING_STALE_TIME_MS,
  type QueryKey,
} from '@/features/ticketing/ticketing-cache';
import { TicketingApiError } from '@/features/ticketing/ticketing-errors';
import {
  incidentQueryKey,
  incidentsListPrefixKey,
  incidentsQueryKey,
} from '@/features/ticketing/query-keys';

const SESSION = 'user-1';

/** Carga diferida: permite resolver/rechazar manualmente (control del vuelo). */
function deferred<T>() {
  let resolve!: (value: T) => void;
  let reject!: (reason: unknown) => void;
  const promise = new Promise<T>((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

function makeCache(clock: { now: number }) {
  return {
    cache: new TicketingQueryCache(),
    now: () => clock.now,
  };
}

describe('ticketing-cache: serializeQueryKey', () => {
  it('DistingueTipos_1vsUnoVsNull', () => {
    expect(serializeQueryKey(['incidents', '1'])).not.toBe(serializeQueryKey(['incidents', 1]));
    expect(serializeQueryKey(['incidents', null])).not.toBe(serializeQueryKey(['incidents', 'null']));
  });

  it('PrefijoExacto_noAfectaHermanos', () => {
    const cache = new TicketingQueryCache();
    cache.setData(['sessions', 'a'], 1, 0);
    cache.setData(['sessions', 'ab'], 2, 0);
    expect(cache.invalidatePrefix(['sessions', 'a'])).toBe(1);
    expect(cache.snapshot(['sessions', 'ab']).data).toBe(2);
    expect(cache.size).toBe(1);
  });
});

describe('ticketing-cache: snapshot/subscribe sin entrada', () => {
  it('KeyDesconocido → IDLE_SNAPSHOT estable (identidad para React)', () => {
    const cache = new TicketingQueryCache();
    const first = cache.snapshot(['incident', SESSION, 'x']);
    const second = cache.snapshot(['incident', SESSION, 'x']);
    expect(first).toBe(IDLE_SNAPSHOT);
    expect(first).toBe(second);
    expect(first.status).toBe('idle');
  });

  it('SubscribeNotifica_Cambios_UnsubscribeCorta', async () => {
    const cache = new TicketingQueryCache();
    const key: QueryKey = ['categories', SESSION];
    const listener = jest.fn();
    const unsubscribe = cache.subscribe(key, listener);

    const load = deferred<string[]>();
    cache.fetch(key, () => load.promise, { now: () => 1000 });
    expect(listener).toHaveBeenCalledTimes(1); // loading
    load.resolve(['Hardware']);
    await load.promise.catch(() => undefined);
    expect(listener).toHaveBeenCalledTimes(2); // success
    unsubscribe();
    cache.setData(key, ['Otra'], 2000);
    expect(listener).toHaveBeenCalledTimes(2);
  });
});

describe('ticketing-cache: ciclo de fetch', () => {
  it('Idle→Loading→Success_conservaDatosYMarcaFrescura', async () => {
    const clock = { now: 100_000 };
    const { cache, now } = makeCache(clock);
    const key = incidentsQueryKey(SESSION, 1, 20);
    const load = deferred<{ items: number[] }>();

    expect(cache.fetch(key, () => load.promise, { now })).toBe(true);
    expect(cache.snapshot(key).status).toBe('loading');

    // Dedup: una sola carga por key.
    const loader = jest.fn(() => load.promise);
    expect(cache.fetch(key, loader, { now, force: true })).toBe(false);
    expect(loader).not.toHaveBeenCalled();

    load.resolve({ items: [1, 2] });
    await Promise.resolve();
    await Promise.resolve();
    const snapshot = cache.snapshot<{ items: number[] }>(key);
    expect(snapshot.status).toBe('success');
    expect(snapshot.data).toEqual({ items: [1, 2] });
    expect(cache.isFresh(key, 100_000)).toBe(true);
  });

  it('Error → error normalizado; loader ajeno a TicketingApiError → NetworkError', async () => {
    const clock = { now: 5_000 };
    const { cache, now } = makeCache(clock);
    const key = incidentQueryKey(SESSION, 'a');

    cache.fetch(key, async () => {
      throw new TicketingApiError({ code: 'IncidentNotFound', status: 404 });
    }, { now });
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(cache.snapshot(key).error?.code).toBe('IncidentNotFound');

    const otherKey = incidentQueryKey(SESSION, 'b');
    cache.fetch(otherKey, async () => {
      throw new Error('boom interno con PII');
    }, { now });
    await new Promise((resolve) => setTimeout(resolve, 0));
    const failed = cache.snapshot(otherKey);
    expect(failed.error?.code).toBe('NetworkError');
    expect(failed.error?.message ?? '').not.toContain('boom');
  });
});

describe('ticketing-cache: TTL y refetch', () => {
  it('FreshDentroDeTTL_noRecarga; despuesDeTTL_elHookRecarga', async () => {
    const clock = { now: 0 };
    const { cache, now } = makeCache(clock);
    const key = incidentsQueryKey(SESSION, 1, 20);

    cache.fetch(key, async () => 'página', { now });
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(cache.isFresh(key, TICKETING_STALE_TIME_MS)).toBe(true);
    expect(cache.isFresh(key, TICKETING_STALE_TIME_MS + 1)).toBe(false);

    // fetch con key caducada y sin force vuelve a la red.
    clock.now = TICKETING_STALE_TIME_MS + 1;
    const loader = jest.fn(async () => 'página 2');
    expect(cache.fetch(key, loader, { now })).toBe(true);
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(loader).toHaveBeenCalledTimes(1);
    expect(cache.snapshot(key).data).toBe('página 2');
  });

  it('Refetch_EnSuccess_marcaCaduca_conservandoDatos (pull-to-refresh sin parpadeo)', async () => {
    const clock = { now: 1_000_000 };
    const { cache, now } = makeCache(clock);
    const key = incidentsQueryKey(SESSION, 2, 20);
    cache.fetch(key, async () => 'items', { now });
    await new Promise((resolve) => setTimeout(resolve, 0));

    const notified = jest.fn();
    cache.subscribe(key, notified);
    cache.refetch(key);
    const marked = cache.snapshot(key);
    expect(marked.status).toBe('success');
    expect(marked.data).toBe('items'); // datos en pantalla durante la recarga
    // Centinela storedAt=0: caduco para cualquier reloj de producción.
    expect(marked.storedAt).toBe(0);
    expect(cache.isFresh(key, clock.now)).toBe(false);
    expect(notified).toHaveBeenCalledTimes(1);
  });

  it('Refetch_EnError_reencola_aIdle; loading → no-op', async () => {
    const cache = new TicketingQueryCache();
    const key = incidentsQueryKey(SESSION, 1, 20);
    cache.fetch(key, async () => {
      throw new TicketingApiError({ code: 'NetworkError', status: 0 });
    });
    await new Promise((resolve) => setTimeout(resolve, 0));
    cache.refetch(key);
    expect(cache.snapshot(key).status).toBe('idle');

    const pendingKey = incidentsQueryKey(SESSION, 9, 20);
    const pending = deferred<string>();
    cache.fetch(pendingKey, () => pending.promise);
    cache.refetch(pendingKey); // loading: no rompe la carga en vuelo
    expect(cache.snapshot(pendingKey).status).toBe('loading');
    pending.resolve('ok');
    await pending.promise;
  });
});

describe('ticketing-cache: invalidación, generaciones y purga (§15)', () => {
  it('InvalidatePrefix_BorraPaginasYReencolaLista_trasCrear', async () => {
    const cache = new TicketingQueryCache();
    cache.setData(incidentsQueryKey(SESSION, 1, 20), 'p1', 1);
    cache.setData(incidentsQueryKey(SESSION, 2, 20), 'p2', 1);
    cache.setData(incidentQueryKey(SESSION, 'inc-1'), 'detalle', 1);
    cache.setData(incidentsQueryKey('user-2', 1, 20), 'otra-sesión', 1);

    expect(cache.invalidatePrefix(incidentsListPrefixKey(SESSION))).toBe(2);
    // El detalle (otra familia) y la otra sesión sobreviven intactos.
    expect(cache.snapshot(incidentQueryKey(SESSION, 'inc-1')).status).toBe('success');
    expect(cache.snapshot(incidentsQueryKey('user-2', 1, 20)).data).toBe('otra-sesión');
    expect(cache.snapshot(incidentsQueryKey(SESSION, 1, 20)).status).toBe('idle');
  });

  it('Generacion_DescartaEscrituraObsoleta_trasInvalidarEnVuelo', async () => {
    const cache = new TicketingQueryCache();
    const key = incidentsQueryKey(SESSION, 1, 20);
    const load = deferred<string>();
    cache.fetch(key, () => load.promise);

    cache.invalidatePrefix(incidentsListPrefixKey(SESSION)); // creación en paralelo
    load.resolve('vieja');
    await load.promise.catch(() => undefined);
    await new Promise((resolve) => setTimeout(resolve, 0));

    // El resultado tardío NO reescribe la entrada invalidada.
    expect(cache.snapshot(key)).toBe(IDLE_SNAPSHOT);
  });

  it('ResetForNewSession_purgaTodoYAnulaCargasEnVuelo', async () => {
    const cache = new TicketingQueryCache();
    const keyA = incidentsQueryKey('user-A', 1, 20);
    const keyB = incidentsQueryKey('user-B', 1, 20);
    cache.setData(keyA, 'a', 1);
    const loadB = deferred<string>();
    cache.fetch(keyB, () => loadB.promise);

    expect(cache.resetForNewSession()).toBe(2);
    expect(cache.size).toBe(0);
    loadB.resolve('fuga-de-sesion');
    await loadB.promise.catch(() => undefined);
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(cache.snapshot(keyB)).toBe(IDLE_SNAPSHOT);
  });

  it('SyncSession: primera observación no purga; transición sí; reentrada no-op (§15)', async () => {
    const cache = new TicketingQueryCache();
    const keyA = incidentsQueryKey('user-A', 1, 20);
    const loadA = deferred<string>();
    // Escenario del montaje real: el hijo dispara la carga ANTES de que el
    // provider observe la sesión — la primera syncSession NO debe invalidarla.
    cache.fetch(keyA, () => loadA.promise);
    cache.syncSession('user-A');
    loadA.resolve('ok');
    await loadA.promise;
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(cache.snapshot(keyA).data).toBe('ok');

    // Cambio de sesión (A→B, o A→null por logout): purga total y cargas en
    // vuelo anuladas.
    const keyB = incidentsQueryKey('user-B', 1, 20);
    const loadB = deferred<string>();
    cache.fetch(keyB, () => loadB.promise);
    cache.syncSession(null);
    expect(cache.size).toBe(0);
    loadB.resolve('fuga');
    await loadB.promise.catch(() => undefined);
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(cache.snapshot(keyB)).toBe(IDLE_SNAPSHOT);
  });
});
