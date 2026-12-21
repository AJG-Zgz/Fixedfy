/**
 * Spec 008 §7 (T6 móvil) — lógica PURA de adjuntos (`incident-attachments.ts`):
 * allowlist D3, límite 10 MB, previsualizables D5, `canUploadAttachments` (D2
 * espeja D8 de 007), etiquetas de tamaño deterministas (Hermes/Node no divergen),
 * `guessAttachmentContentType` fail-closed (extensión de allowlist primero; el
 * tipo del SO solo como residuo y solo si es miembro) y `safeCacheFileName`
 * (traversal imposible POR CONSTRUCCIÓN: sin `/` ni `\`). La autoridad de
 * seguridad es siempre el backend; aquí se prueba el GOBIERNO DE RENDER/UX.
 */
import {
  attachmentDisplayName,
  attachmentIdOf,
  attachmentSizeLabel,
  ATTACHMENT_MAX_BYTES,
  ATTACHMENT_MIME_ALLOWLIST,
  canUploadAttachments,
  guessAttachmentContentType,
  IMAGE_PREVIEW_MIME_TYPES,
  isPreviewableImage,
  safeCacheFileName,
} from '@/features/ticketing/incident-attachments';
import type { IncidentAttachment } from '@/features/ticketing/incident-attachments';

function attachmentOf(fields: Partial<IncidentAttachment>): IncidentAttachment {
  return fields as IncidentAttachment;
}

describe('incident-attachments: inventario D3/D5 (spec 008 §1)', () => {
  it('allowlist EXACTA de 10 MIME (pdf, 4 imágenes, txt, csv, zip, docx, xlsx)', () => {
    expect(ATTACHMENT_MIME_ALLOWLIST).toHaveLength(10);
    expect([...ATTACHMENT_MIME_ALLOWLIST].sort()).toEqual(
      [
        'application/pdf',
        'application/zip',
        'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
        'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
        'image/gif',
        'image/jpeg',
        'image/png',
        'image/webp',
        'text/csv',
        'text/plain',
      ].sort(),
    );
  });

  it('preview D5 = SOLO las 4 imágenes seguras (subset de la allowlist)', () => {
    expect(IMAGE_PREVIEW_MIME_TYPES).toEqual(['image/png', 'image/jpeg', 'image/gif', 'image/webp']);
    for (const mime of IMAGE_PREVIEW_MIME_TYPES) {
      expect(ATTACHMENT_MIME_ALLOWLIST).toContain(mime);
    }
  });

  it('límite D3 = 10 MB exactos', () => {
    expect(ATTACHMENT_MAX_BYTES).toBe(10 * 1024 * 1024);
  });
});

describe('incident-attachments: lectura defensiva del contrato', () => {
  it.each([
    ['informe.pdf', 'informe.pdf'],
    ['  logo.png  ', 'logo.png'],
    ['', ''],
    ['   ', ''],
  ])('attachmentDisplayName(%p) → %p (trim, nunca basura)', (raw, expected) => {
    expect(attachmentDisplayName(attachmentOf({ 'file-name': raw }))).toBe(expected);
  });

  it('attachmentDisplayName sin campo → string vacío (fila degrada, no inventa)', () => {
    expect(attachmentDisplayName(attachmentOf({}))).toBe('');
  });

  it('attachmentIdOf trae id recortado; ausente/blank → vacío (sin acciones)', () => {
    expect(attachmentIdOf(attachmentOf({ id: ' att-1 ' }))).toBe('att-1');
    expect(attachmentIdOf(attachmentOf({ id: '  ' }))).toBe('');
    expect(attachmentIdOf(attachmentOf({}))).toBe('');
  });

  it('isPreviewableImage usa el tipo CANÓNICO del contrato (case/espacios tolerados)', () => {
    expect(isPreviewableImage(attachmentOf({ 'content-type': ' image/PNG ' }))).toBe(true);
    expect(isPreviewableImage(attachmentOf({ 'content-type': 'image/webp' }))).toBe(true);
    // PDF no es previsualizable inline (aunque el nombre acabe en .png): D5.
    expect(isPreviewableImage(attachmentOf({ 'content-type': 'application/pdf' }))).toBe(false);
    expect(isPreviewableImage(attachmentOf({}))).toBe(false);
    expect(isPreviewableImage(attachmentOf({ 'content-type': 'image/svg+xml' }))).toBe(false);
  });
});

describe('incident-attachments: canUploadAttachments (D2 espeja D8 de 007)', () => {
  it.each([
    ['Open', true],
    ['InProgress', true],
    ['Resolved', true],
    ['Closed', false],
    [' Closed ', false],
    // El guard espeja `canCommentStatus` de 007 EXACTAMENTE (ese es el punto de
    // D2): tolera espacios pero compara el literal canónico del contrato
    // (PascalCase). `'closed'` no es valor del contrato (la máquina D5 del
    // backend serializa `Closed`); si llegara, el árbitro sigue siendo el
    // 403/409 del backend — el render nunca autoriza.
    ['closed', true],
  ])('estado %p → %p (Closed congela el historial: 409 seguro)', (status, expected) => {
    expect(canUploadAttachments(status)).toBe(expected);
  });

  it('estado ausente (null/undefined) → true en render; la autoridad es el 403/409 del backend', () => {
    expect(canUploadAttachments(null)).toBe(true);
    expect(canUploadAttachments(undefined)).toBe(true);
  });
});

describe('incident-attachments: attachmentSizeLabel (determinista, sin toLocaleString)', () => {
  it.each([
    [0, '0 B'],
    [512, '512 B'],
    [1023, '1023 B'],
    [1024, '1 KB'],
    [1536, '1.5 KB'],
    [1024 * 1024, '1 MB'],
    [1024 * 1024 * 1.5, '1.5 MB'],
    [ATTACHMENT_MAX_BYTES, '10 MB'],
  ])('%p bytes → %p', (bytes, expected) => {
    expect(attachmentSizeLabel(bytes)).toBe(expected);
  });

  it.each([null, undefined, -1, Number.NaN, Number.POSITIVE_INFINITY])(
    '%p → null (la pila degrada a marcador, nunca inventa tamaño)',
    (value) => {
      expect(attachmentSizeLabel(value as number | null | undefined)).toBeNull();
    },
  );
});

describe('incident-attachments: guessAttachmentContentType (fail-closed D3)', () => {
  it.each([
    ['informe.pdf', 'application/octet-stream', 'application/pdf'],
    ['A.PNG', null, 'image/png'],
    ['foto.jpeg', 'image/jpg', 'image/jpeg'],
    ['datos.CSV', undefined, 'text/csv'],
    ['manual.docx', 'application/zip', 'application/vnd.openxmlformats-officedocument.wordprocessingml.document'],
    ['notas.txt', 'text/plain', 'text/plain'],
  ])('extensión de allowlist gana: %p → %p', (name, detected, expected) => {
    expect(guessAttachmentContentType(name, detected)).toBe(expected);
  });

  it('sin extensión útil: SOLO acepta el tipo del SO si es miembro de la allowlist', () => {
    expect(guessAttachmentContentType('LICENSE', ' text/plain ')).toBe('text/plain');
    expect(guessAttachmentContentType('LICENSE', 'application/zip')).toBe('application/zip');
    expect(guessAttachmentContentType('LICENSE', 'video/mp4')).toBeNull();
    expect(guessAttachmentContentType('LICENSE', undefined)).toBeNull();
  });

  it.each([
    ['malware.exe', 'application/x-msdownload'],
    ['script.sh', 'text/x-shellscript'],
    ['pagina.html', 'text/html'],
    ['archive.rar', 'application/vnd.rar'],
    ['.pdf', ''],
  ])('%p fuera de allowlist → null (aborta local, cero tráfico)', (name, detected) => {
    expect(guessAttachmentContentType(name, detected)).toBeNull();
  });

  it('la extensión MIENTE solo si no está en la lista: el tipo residual debe ser miembro', () => {
    // docx declarado con tipo genérico zip: la extensión manda (canónico D3).
    expect(guessAttachmentContentType('informe.docx', null)).toBe(
      'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
    );
  });
});

describe('incident-attachments: safeCacheFileName (MASVS-STORAGE: traversal imposible)', () => {
  it('normal: id + nombre, unidos por doble guion', () => {
    expect(safeCacheFileName('att-1', 'informe.pdf')).toBe('att-1--informe.pdf');
  });

  it.each([
    '../../etc/passwd',
    '..\\..\\windows\\system32',
    '/absolute/unix',
    'C:\\Windows\\evil.exe',
    'espacios y ñ/name.txt',
    'control\u0000char.pdf',
  ])('traversal/control/separadores (%p): jamás quedan `/` ni `\\`', (fileName) => {
    const out = safeCacheFileName('att-9', fileName);
    expect(out).not.toContain('/');
    expect(out).not.toContain('\\');
    expect(out).toMatch(/^[A-Za-z0-9._-]+--[A-Za-z0-9._-]+$/u);
  });

  it('id/path traversal puro → id cae a marcador, nombre queda saneado', () => {
    expect(safeCacheFileName('..', '../../evil.pdf')).toBe('attachment--evil.pdf');
  });

  it('campos vacíos → marcadores (nunca nombre vacío en disco)', () => {
    expect(safeCacheFileName('', '')).toBe('attachment--file');
  });

  it('longitud acotada: id ≤36 y nombre ≤80 (nombres 255 del servidor caben truncados)', () => {
    const long = 'x'.repeat(300);
    const out = safeCacheFileName('i'.repeat(100), long);
    // Defaults: `noUncheckedIndexedAccess` hace `string | undefined` cada parte
    // (el separador `--` es único por construcción: `sanitizeToken` colapsa
    // ramas múltiples, así que siempre hay dos partes).
    const [idPart = '', namePart = ''] = out.split('--');
    expect(idPart.length).toBeLessThanOrEqual(36);
    expect(namePart.length).toBeLessThanOrEqual(80);
  });
});
