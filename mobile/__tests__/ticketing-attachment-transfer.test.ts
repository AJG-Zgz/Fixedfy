/**
 * Spec 008 §7 (T6 móvil) — `attachment-transfer.ts` con `expo-file-system`
 * MOCKEADO (el picker/escritura reales son `PENDING_DYNAMIC_TEST` en T7):
 * guards fail-closed del picker (tipo fuera de D3 → `Attachment.InvalidType`,
 * 0 bytes → `Attachment.InvalidSize`, >10 MB → `Attachment.TooLarge`, URI
 * ausente → `ValidationFailed`, todos con `status: 0` = no llegó al servidor),
 * cancelación → `null` (cero tráfico), y `saveToCache` (descarga autenticada →
 * fichero en la caché PRIVADA con nombre `safeCacheFileName`: sin `/` ni `\`).
 * La autoridad de validación es el backend (D3 magic bytes); estos pre-guards
 * solo evitan tráfico inútil (UX) — decisión documentada del módulo.
 */
import { File, Paths } from 'expo-file-system';

import {
  attachmentTransfer,
  createAttachmentTransfer,
  type AttachmentDownloadApi,
} from '@/features/ticketing/attachment-transfer';
import { ATTACHMENT_MIME_ALLOWLIST } from '@/features/ticketing/incident-attachments';
import { TicketingApiError } from '@/features/ticketing/ticketing-errors';
import type { IncidentAttachment } from '@/features/ticketing/ticketing-api';

interface FakeInstance {
  readonly uri: string;
  readonly fileName: string;
  readonly write: jest.Mock;
}

jest.mock('expo-file-system', () => {
  const instances: FakeInstance[] = [];
  class FakeFile {
    static pickFileAsync = jest.fn();
    static readonly instances = instances;
    static __reset(): void {
      instances.length = 0;
    }
    readonly fileName: string;
    readonly uri: string;
    readonly write: jest.Mock = jest.fn(async () => undefined);
    constructor(dir: string, name: string) {
      this.fileName = name;
      this.uri = `${dir}/${name}`;
      instances.push(this);
    }
  }
  return { __esModule: true, File: FakeFile, Paths: { cache: 'file:///private/cache' } };
});

const pickMock = File.pickFileAsync as unknown as jest.Mock;
const fakeFiles = (): FakeInstance[] =>
  (File as unknown as { instances: FakeInstance[] }).instances;

type PickedFile = {
  name?: string;
  uri?: string;
  type?: string;
  size?: number;
};

function picked(file: PickedFile): { canceled: false; result: PickedFile } {
  return { canceled: false, result: file };
}

const transfer = createAttachmentTransfer();

function rejectedWith(
  cause: unknown,
): { code: string; status: number } {
  expect(cause).toBeInstanceOf(TicketingApiError);
  const error = cause as TicketingApiError;
  return { code: error.code, status: error.status };
}

describe('attachmentTransfer.pickAttachment (picker SDK, sin deps nuevas)', () => {
  beforeEach(() => {
    jest.clearAllMocks();
    (File as unknown as { __reset(): void }).__reset();
  });

  it('Abre el picker CON la allowlist D3 exacta (un solo fichero)', async () => {
    pickMock.mockResolvedValue({ canceled: true, result: null });
    await transfer.pickAttachment();
    expect(pickMock).toHaveBeenCalledTimes(1);
    const options = pickMock.mock.calls[0]?.[0] as { mimeTypes: string[] };
    expect([...options.mimeTypes].sort()).toEqual([...ATTACHMENT_MIME_ALLOWLIST].sort());
  });

  it('Cancelación → null sin crear entrada ni tocar nada', async () => {
    pickMock.mockResolvedValue({ canceled: true, result: null });
    await expect(transfer.pickAttachment()).resolves.toBeNull();
  });

  it('Fichero válido → entrada sourceUri (stream RN, no buffer JS) con MIME por extensión', async () => {
    pickMock.mockResolvedValue(
      picked({
        name: 'informe.pdf',
        uri: 'content://docs/provider/informe.pdf',
        type: 'application/octet-stream',
        size: 2048,
      }),
    );
    await expect(transfer.pickAttachment()).resolves.toEqual({
      fileName: 'informe.pdf',
      contentType: 'application/pdf',
      sourceUri: 'content://docs/provider/informe.pdf',
    });
  });

  it('Nombre vacío → marcador adjunto + tipo del SO solo si es miembro de D3', async () => {
    pickMock.mockResolvedValue(
      picked({ name: '   ', uri: 'file:///tmp/LICENSE', type: 'text/plain', size: 9 }),
    );
    await expect(transfer.pickAttachment()).resolves.toEqual({
      fileName: 'adjunto',
      contentType: 'text/plain',
      sourceUri: 'file:///tmp/LICENSE',
    });
  });

  it('Tipo no listable (extensión y residuo fuera de D3) → Attachment.InvalidType status 0', async () => {
    pickMock.mockResolvedValue(
      picked({ name: 'setup.exe', uri: 'file:///tmp/setup.exe', type: 'application/x-msdownload', size: 10 }),
    );
    const error = await transfer.pickAttachment().catch(rejectedWith);
    expect(error).toEqual({ code: 'Attachment.InvalidType', status: 0 });
  });

  it('Fichero de 0 bytes → Attachment.InvalidSize status 0', async () => {
    pickMock.mockResolvedValue(picked({ name: 'vacio.txt', uri: 'file:///t/v.txt', type: 'text/plain', size: 0 }));
    const error = await transfer.pickAttachment().catch(rejectedWith);
    expect(error).toEqual({ code: 'Attachment.InvalidSize', status: 0 });
  });

  it('Fichero > 10 MB → Attachment.TooLarge status 0 (pre-guard de UX; la autoridad es 413)', async () => {
    pickMock.mockResolvedValue(
      picked({ name: 'grande.pdf', uri: 'file:///t/g.pdf', type: 'application/pdf', size: 10 * 1024 * 1024 + 1 }),
    );
    const error = await transfer.pickAttachment().catch(rejectedWith);
    expect(error).toEqual({ code: 'Attachment.TooLarge', status: 0 });
  });

  it('Tamaño no reportable (undefined) → pasa: el servidor corta (413/422), no se inventa', async () => {
    pickMock.mockResolvedValue(picked({ name: 'foto.jpeg', uri: 'file:///t/f.jpg', type: 'image/jpeg' }));
    await expect(transfer.pickAttachment()).resolves.toMatchObject({
      contentType: 'image/jpeg',
      sourceUri: 'file:///t/f.jpg',
    });
  });

  it('URI ausente (picker degenerado) → ValidationFailed status 0, nunca sube basura', async () => {
    pickMock.mockResolvedValue(picked({ name: 'ok.pdf', uri: '   ', type: 'application/pdf', size: 5 }));
    const error = await transfer.pickAttachment().catch(rejectedWith);
    expect(error).toEqual({ code: 'ValidationFailed', status: 0 });
  });
});

describe('attachmentTransfer.saveToCache (descarga autenticada → caché privada)', () => {
  const download: jest.Mock = jest.fn();
  const api: AttachmentDownloadApi = { downloadIncidentAttachment: download };
  const transferInjected = createAttachmentTransfer(api);

  beforeEach(() => {
    jest.clearAllMocks();
    (File as unknown as { __reset(): void }).__reset();
  });

  const attachment = {
    id: 'att-1',
    'file-name': 'in forme/../x.pdf',
    'content-type': 'application/pdf',
    'size-bytes': 3,
  } as IncidentAttachment;

  it('Descarga por attachmentId y escribe en Paths.cache con nombre saneado', async () => {
    download.mockResolvedValue(new Uint8Array([7, 8, 9]));
    const saved = await transferInjected.saveToCache('inc-1', attachment);

    expect(download).toHaveBeenCalledTimes(1);
    expect(download).toHaveBeenCalledWith('inc-1', 'att-1');
    // safeCacheFileName: sin `/` ni `\` (traversal imposible por construcción).
    expect(saved.fileName).toBe('att-1--in-forme-..-x.pdf');
    expect(saved.fileName).not.toContain('/');
    expect(saved.uri).toBe(`${Paths.cache}/att-1--in-forme-..-x.pdf`);
    expect(saved.byteLength).toBe(3);
    const instances = fakeFiles();
    expect(instances).toHaveLength(1);
    expect(instances[0]?.write).toHaveBeenCalledTimes(1);
    expect(Array.from(instances[0]?.write.mock.calls[0]?.[0] as Uint8Array)).toEqual([7, 8, 9]);
  });

  it('Incidencia sin id → IncidentNotFound 404 uniforme SIN tocar la red', async () => {
    const error = await transferInjected
      .saveToCache('   ', attachment)
      .catch(rejectedWith);
    expect(error).toEqual({ code: 'IncidentNotFound', status: 404 });
    expect(download).not.toHaveBeenCalled();
  });

  it('Adjunto sin id (contrato degenerado) → 404 uniforme sin red (no revela existencia)', async () => {
    const error = await transferInjected
      .saveToCache('inc-1', { 'file-name': 'x.pdf' } as IncidentAttachment)
      .catch(rejectedWith);
    expect(error).toEqual({ code: 'IncidentNotFound', status: 404 });
    expect(download).not.toHaveBeenCalled();
    expect(fakeFiles()).toHaveLength(0);
  });

  it('El error de la API (404/403) se propaga intacto (traduce la pantalla por código)', async () => {
    download.mockRejectedValue(new TicketingApiError({ code: 'IncidentNotFound', status: 404 }));
    const error = await transferInjected.saveToCache('inc-1', attachment).catch(rejectedWith);
    expect(error).toEqual({ code: 'IncidentNotFound', status: 404 });
    expect(fakeFiles()).toHaveLength(0);
  });
});

describe('attachmentTransfer: singleton construible sin dispositivo', () => {
  it('exporta la instancia única que consume la pantalla (import no toca nativos)', () => {
    // Import ESTÁTICO (no `await import()`: jest-expo corre en CJS sin
    // --experimental-vm-modules). Que el módulo se cargue bajo el mock de
    // `expo-file-system` sin invocar nativos es precisamente la garantía.
    expect(typeof attachmentTransfer.pickAttachment).toBe('function');
    expect(typeof attachmentTransfer.saveToCache).toBe('function');
  });
});
