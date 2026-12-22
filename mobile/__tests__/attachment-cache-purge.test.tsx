/**
 * Spec 017 §2 (MOB-001) — purga de adjuntos de `Paths.cache` al cerrar sesión.
 *
 * La auditoría (acta `specs/audits/2026-12-21-owasp-fase2.md`) señaló que el
 * contenido escrito por `attachment-transfer.saveToCache` sobrevivía al logout:
 * `auth-service.signOut` / `onSessionExpired` limpian el session-store y la
 * caché de consultas (`TicketingQueryCache.syncSession`), pero nunca el disco.
 * Aquí se fija, con `expo-file-system` mockeado (directorio falso con
 * `list()`/`delete()` reales de comportamiento — patrón de
 * `ticketing-attachment-transfer.test.ts`):
 *
 * 1. ESCRITURA → registro exacto del nombre; PURGA → fichero borrado.
 * 2. INTEGRACIÓN: escribir adjunto → transición de sesión en `TicketingProvider`
 *    (logout real del ciclo: `authenticated`+token → `null`) → el directorio
 *    cache no tiene ni un fichero del namespace de adjuntos.
 * 3. BARRIDO por namespace: cubre huérfanos de un proceso anterior (el registro
 *    es memoria) y es idempotente.
 * 4. NO COLATERAL: ficheros ajenos al namespace sobreviven; un fallo listando o
 *    borrando nunca lanza (el cierre de sesión no se bloquea).
 * 5. Inverso de `safeCacheFileName` (`isAttachmentCacheFileName`) — forma
 *    exacta, no un `includes('--')` laxo.
 */
import { render, screen } from '@testing-library/react-native';
import { File, Paths } from 'expo-file-system';
import React from 'react';
import { Text } from 'react-native';

import {
  attachmentCacheFileNames,
  createAttachmentTransfer,
  purgeAttachmentCache,
} from '@/features/ticketing/attachment-transfer';
import {
  isAttachmentCacheFileName,
  safeCacheFileName,
} from '@/features/ticketing/incident-attachments';
import {
  TicketingProvider,
  useTicketing,
} from '@/features/ticketing/ticketing-context';
import type { IncidentAttachment } from '@/features/ticketing/ticketing-api';

jest.setTimeout(30000);

// ── Sesión controlable (patrón `ticketing-queries.test.tsx`) ────────────────
const mockAuth = { authenticated: true };
const mockToken = { token: 'token-de-sesion' as string | null };

jest.mock('@/features/auth/session-context', () => ({
  useSession: () => ({ authenticated: mockAuth.authenticated }),
}));
jest.mock('@/features/auth/auth-service', () => ({
  getAccessToken: () => mockToken.token,
}));

// ── Sistema de ficheros falso ──────────────────────────────────────────────
// El estado vive EN la factory: las funciones de `File`/`Paths.cache` y el
// `Map` del directorio comparten el cierre, de modo que los espías reflejan el
// estado real del «disco» falso (como hacen los nativos).
jest.mock('expo-file-system', () => {
  const CACHE_URI = 'file:///private/cache';
  const dir = new Map<string, Uint8Array>();
  const deletes: string[] = [];
  const state = { listingThrows: false };

  class FakeFile {
    static pickFileAsync = jest.fn();
    static __reset(): void {
      dir.clear();
      deletes.length = 0;
      state.listingThrows = false;
    }
    static __dir(): Map<string, Uint8Array> {
      return dir;
    }
    static __deletes(): readonly string[] {
      return deletes;
    }
    static __seed(name: string): void {
      dir.set(name, new Uint8Array([1]));
    }
    static __setListingThrows(value: boolean): void {
      state.listingThrows = value;
    }
    readonly fileName: string;
    constructor(...uris: unknown[]) {
      // La implementación pasa (`Paths.cache`, nombre); `Directory.list()` real
      // construye con un solo URI — ambos casos valen por el último segmento.
      const last = uris[uris.length - 1];
      this.fileName = typeof last === 'string' ? last : String(last ?? '');
    }
    get name(): string {
      return this.fileName;
    }
    get uri(): string {
      return `${CACHE_URI}/${this.fileName}`;
    }
    get exists(): boolean {
      return dir.has(this.fileName);
    }
    write = jest.fn(async (content: Uint8Array) => {
      dir.set(this.fileName, content);
    });
    delete = jest.fn(() => {
      if (!dir.has(this.fileName)) {
        throw new Error(`no existe: ${this.fileName}`);
      }
      dir.delete(this.fileName);
      deletes.push(this.fileName);
    });
  }

  const cache = {
    uri: CACHE_URI,
    list: jest.fn(() => {
      if (state.listingThrows) {
        throw new Error('cache no listable');
      }
      return [...dir.keys()].map((name) => new FakeFile(CACHE_URI, name));
    }),
  };

  return { __esModule: true, File: FakeFile, Paths: { cache } };
});

const fakeFileClass = File as unknown as {
  __reset(): void;
  __dir(): Map<string, Uint8Array>;
  __deletes(): readonly string[];
  __seed(name: string): void;
  __setListingThrows(value: boolean): void;
};

const cacheMock = Paths.cache as unknown as { list: jest.Mock };

/** Nombres que quedan en el directorio de caché del fake. */
function cacheNames(): string[] {
  return [...fakeFileClass.__dir().keys()].sort();
}

const download = jest.fn();
const transfer = createAttachmentTransfer({ downloadIncidentAttachment: download });

const attachment = {
  id: 'att-1',
  'file-name': 'in forme/../x.pdf',
  'content-type': 'application/pdf',
  'size-bytes': 3,
} as IncidentAttachment;

/** Escribir un adjunto (descarga autenticada → `Paths.cache`). */
async function writeAttachment(id: string): Promise<string> {
  download.mockResolvedValue(new Uint8Array([7, 8, 9]));
  const saved = await transfer.saveToCache('inc-1', { ...attachment, id } as IncidentAttachment);
  return saved.fileName;
}

/**
 * JWT sin firmar con claim `sub` (base64url): `decodeAccessTokenClaims` no
 * valida firma ni expiración, solo lee el payload — basta para que el provider
 * derive el `sessionId` de la caché.
 */
function jwtWithSub(sub: string): string {
  const payload = Buffer.from(JSON.stringify({ sub }), 'utf8').toString('base64url');
  return `header.${payload}.sig`;
}

/** Hijo del provider: expone la sesión del contexto sin refs ni setState en render. */
function SessionProbe() {
  const { sessionId } = useTicketing();
  return <Text testID="session-id">{sessionId ?? 'anonimo'}</Text>;
}

beforeEach(() => {
  jest.clearAllMocks();
  fakeFileClass.__reset();
  mockAuth.authenticated = true;
  mockToken.token = 'token-de-sesion';
});

describe('isAttachmentCacheFileName (inverso de safeCacheFileName)', () => {
  it('reconoce TODO nombre que produce safeCacheFileName (incl. ids y tipos reales)', () => {
    const produced = [
      safeCacheFileName('att-1', 'in forme/../x.pdf'),
      safeCacheFileName('0f9d6d2e-3f0a-4a72-9d21-8a1e5c6b7d10', 'FINAL v2 (1).DOCX'),
      safeCacheFileName('', ''),
      safeCacheFileName('a', 'b.txt'),
      safeCacheFileName('att-1', 'x.tar.gz'),
    ];
    expect(produced).toEqual([
      'att-1--in-forme-..-x.pdf',
      '0f9d6d2e-3f0a-4a72-9d21-8a1e5c6b7d10--FINAL-v2-1-.DOCX',
      'attachment--file',
      'a--b.txt',
      'att-1--x.tar.gz',
    ]);
    for (const name of produced) {
      expect(isAttachmentCacheFileName(name)).toBe(true);
    }
  });

  it('rechaza lo que NO es del namespace (el barrido no es un *--* laxo)', () => {
    const foreign = [
      'report.pdf', // sin separador
      'a--b--c.txt', // tres tokens: impossible por construcción de safeCacheFileName
      '-leading--x.txt', // token que empieza en guion
      '.hidden--x.txt', // token que empieza en punto
      'other--.txt', // token que empieza en punto
      'trailing--x.', // token que termina en punto
      'with space--x.txt', // carácter fuera del charset
      '', // vacío
      'att-1--', // token final ausente
      '--x.txt', // token inicial ausente
      'ruta/sub--dir.txt', // separadores (no pueden salir de Paths.cache, pero se rechazan)
    ];
    for (const name of foreign) {
      expect(isAttachmentCacheFileName(name)).toBe(false);
    }
  });
});

describe('MOB-001 purgeAttachmentCache (registro + barrido del namespace)', () => {
  it('escribir un adjunto lo registra y la purga lo borra del disco', async () => {
    const fileName = await writeAttachment('att-1');

    expect(fileName).toBe('att-1--in-forme-..-x.pdf');
    expect(attachmentCacheFileNames()).toEqual([fileName]);
    expect(cacheNames()).toEqual([fileName]);

    await expect(purgeAttachmentCache()).resolves.toBe(1);

    expect(cacheNames()).toEqual([]);
    expect(fakeFileClass.__deletes()).toEqual([fileName]);
    expect(attachmentCacheFileNames()).toEqual([]);
  });

  it('borra TODOS los adjuntos escritos en la sesión (varios ids y tipos)', async () => {
    const names = [
      await writeAttachment('att-1'),
      await writeAttachment('att-2'),
      await writeAttachment('att-3'),
    ];
    expect(attachmentCacheFileNames()).toHaveLength(3);

    await expect(purgeAttachmentCache()).resolves.toBe(3);
    expect(cacheNames()).toEqual([]);
    expect(names).toHaveLength(3);
  });

  it('el barrido caza huérfanos de otro proceso (el registro es solo memoria)', async () => {
    fakeFileClass.__seed('att-9--huerfano.pdf');
    fakeFileClass.__seed('att-10--nota.txt');
    expect(attachmentCacheFileNames()).toEqual([]);

    await expect(purgeAttachmentCache()).resolves.toBe(2);
    expect(cacheNames()).toEqual([]);
  });

  it('no toca NADA fuera del namespace de adjuntos', async () => {
    const mine = await writeAttachment('att-1');
    const foreign = ['report.pdf', 'a--b--c.txt', 'other--.txt', '-x--y.txt'];
    for (const name of foreign) {
      fakeFileClass.__seed(name);
    }

    await expect(purgeAttachmentCache()).resolves.toBe(1);
    expect(cacheNames()).toEqual([...foreign].sort());
    expect(cacheNames()).not.toContain(mine);
  });

  it('es idempotente: purgar sin escrituras intermedias no borra ni lanza', async () => {
    await writeAttachment('att-1');
    await expect(purgeAttachmentCache()).resolves.toBe(1);
    expect(fakeFileClass.__deletes()).toHaveLength(1);

    await expect(purgeAttachmentCache()).resolves.toBe(0);
    expect(fakeFileClass.__deletes()).toHaveLength(1);
  });

  it('un fallo listando la caché no rompe la purga del registro ni lanza', async () => {
    const fileName = await writeAttachment('att-1');
    cacheMock.list.mockImplementationOnce(() => {
      throw new Error('EACCES');
    });

    await expect(purgeAttachmentCache()).resolves.toBe(1);
    expect(cacheNames()).toEqual([]);
    expect(fileName).toBe('att-1--in-forme-..-x.pdf');
  });

  it('un fichero que ya no existe (el SO purgó la caché) no cuenta ni lanza', async () => {
    await writeAttachment('att-1');
    fakeFileClass.__dir().clear();

    await expect(purgeAttachmentCache()).resolves.toBe(0);
    expect(attachmentCacheFileNames()).toEqual([]);
  });
});

describe('MOB-001 integración TicketingProvider (ciclo de sesión → cero adjuntos)', () => {
  it('logout (sessionId → null) purga los ficheros del namespace', async () => {
    mockToken.token = jwtWithSub('user-A');
    const fileName = await writeAttachment('att-1');
    expect(cacheNames()).toEqual([fileName]);

    const view = await render(
      <TicketingProvider>
        <SessionProbe />
      </TicketingProvider>,
    );
    // Montaje: la PRIMERA observación de la sesión no purga (guard §15 del
    // store) — el adjunto que la sesión vigente acaba de descargar se conserva.
    expect(screen.getByTestId('session-id').props.children).toBe('user-A');
    expect(cacheNames()).toEqual([fileName]);

    // Logout: `signOut` limpia el session-store → `authenticated` y token caen
    // → el provider observa `sessionId: null` y ESA transición purga el disco.
    mockAuth.authenticated = false;
    mockToken.token = null;
    await view.rerender(
      <TicketingProvider>
        <SessionProbe />
      </TicketingProvider>,
    );

    expect(screen.getByTestId('session-id').props.children).toBe('anonimo');
    expect(cacheNames()).toEqual([]);
    expect(fakeFileClass.__deletes()).toEqual([fileName]);
    expect(attachmentCacheFileNames()).toEqual([]);
  });

  it('login (null → B) barrier los huérfanos de un proceso anterior', async () => {
    // Escenario que el registro en memoria NO puede cubrir: la app murió sin
    // logout y dejó contenido de la sesión previa en `Paths.cache`.
    fakeFileClass.__seed('att-viejo--restos.pdf');
    mockAuth.authenticated = false;
    mockToken.token = null;

    const view = await render(
      <TicketingProvider>
        <SessionProbe />
      </TicketingProvider>,
    );
    // Todavía no hubo transición (primera observación): nada que purgar aún.
    expect(cacheNames()).toEqual(['att-viejo--restos.pdf']);

    mockAuth.authenticated = true;
    mockToken.token = jwtWithSub('user-B');
    await view.rerender(
      <TicketingProvider>
        <SessionProbe />
      </TicketingProvider>,
    );

    expect(screen.getByTestId('session-id').props.children).toBe('user-B');
    expect(cacheNames()).toEqual([]);
  });

  it('reentrada sin cambio de sesión NO purga (el guard idempotente protege la sesión vigente)', async () => {
    mockToken.token = jwtWithSub('user-A');
    const fileName = await writeAttachment('att-1');

    const view = await render(
      <TicketingProvider>
        <SessionProbe />
      </TicketingProvider>,
    );
    await view.rerender(
      <TicketingProvider>
        <SessionProbe />
      </TicketingProvider>,
    );

    expect(cacheNames()).toEqual([fileName]);
    expect(attachmentCacheFileNames()).toEqual([fileName]);
  });
});
