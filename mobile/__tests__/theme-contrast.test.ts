/**
 * FIX MW-A-01 (AUD-01, spec 004) — Gate de contraste WCAG 1.4.3 AA sobre los
 * tokens de `src/screens/theme.ts` (fuente única de ambos botones, login y
 * challenge 2FA). El auditor midió que '#208AEF' con onPrimary blanco daba
 * 3,53:1 (< 4,5:1 exigido para texto de botón 16px/700, que no cuenta como
 * "large text": ≥18px normal o ≥14px bold). Este test reimplementa la fórmula
 * WCAG y falla ante cualquier regresión futura del token, con el mismo
 * espíritu anti-regresión del test de paridad web.
 *
 * Nota: `primaryDisabled` queda fuera del gate deliberadamente — los
 * componentes deshabilitados están exentos de WCAG 1.4.3.
 */
import { SCREEN_COLORS } from '@/screens/theme';

/** Luminancia relativa WCAG 2.x: L = 0.2126R + 0.7152G + 0.0722B, con cada
 * canal linealizado (c/255 si ≤ 0.04045 → c/12.92, si no → ((c+0.055)/1.055)^2.4). */
export function relativeLuminance(hex: string): number {
  const [rr, gg, bb] = [0, 2, 4].map((i) => parseInt(hex.slice(i + 1, i + 3), 16) / 255);
  const lin = (raw: number) =>
    raw <= 0.04045 ? raw / 12.92 : Math.pow((raw + 0.055) / 1.055, 2.4);
  return 0.2126 * lin(rr ?? 0) + 0.7152 * lin(gg ?? 0) + 0.0722 * lin(bb ?? 0);
}

/** Razón de contraste WCAG: (L_clara + 0.05) / (L_oscura + 0.05). */
export function contrastRatio(fg: string, bg: string): number {
  const l1 = relativeLuminance(fg);
  const l2 = relativeLuminance(bg);
  return (Math.max(l1, l2) + 0.05) / (Math.min(l1, l2) + 0.05);
}

const AA_NORMAL_TEXT = 4.5;

type TokenName = keyof typeof SCREEN_COLORS;

/** Pares (texto, fondo) renderizados en login + challenge 2FA. Todos con
 * texto normal (no "large") o tratados conservadoramente a 4,5:1. Incluye
 * el par corregido (onPrimary/primary) y los pares ya validados por el
 * auditor, para impedir regresiones de cualquier token cromático. */
const AA_PAIRS: readonly { fg: TokenName; bg: TokenName; uso: string }[] = [
  { fg: 'onPrimary', bg: 'primary', uso: 'botón primario (login y challenge, 16px/700)' },
  { fg: 'textPrimary', bg: 'background', uso: 'título de pantalla' },
  { fg: 'textSecondary', bg: 'background', uso: 'labels y botón secundario' },
  { fg: 'textMuted', bg: 'background', uso: 'subtítulo y hints' },
  { fg: 'textPrimary', bg: 'surface', uso: 'texto dentro del input (login/2FA y comentario 007)' },
  { fg: 'dangerText', bg: 'dangerBackground', uso: 'texto de alerta (lockout/reintento)' },
  { fg: 'dangerTextSoft', bg: 'dangerBackground', uso: 'línea de reintento en alerta' },
  { fg: 'dangerTextSoft', bg: 'background', uso: 'error de campo bajo el input' },
  // Tokens añadidos en spec 006 T6 (ticketing): cada par usado en pantalla.
  { fg: 'warningText', bg: 'warningBackground', uso: 'banner de cuota (QuotaExceeded)' },
  { fg: 'successText', bg: 'successBackground', uso: 'aviso post-creación de incidencia' },
  { fg: 'chipText', bg: 'chipBackground', uso: 'chip de estado en lista/detalle' },
  { fg: 'chipText', bg: 'background', uso: 'metadatos suaves de fila sobre fondo' },
];

describe('MW-A-01: contraste WCAG AA de los tokens de theme.ts', () => {
  it.each(AA_PAIRS.map((p) => ({ ...p, fgHex: SCREEN_COLORS[p.fg], bgHex: SCREEN_COLORS[p.bg] })))(
    '$fg sobre $bg ≥ 4,5:1 — $uso',
    ({ fgHex, bgHex }) => {
      expect(contrastRatio(fgHex, bgHex)).toBeGreaterThanOrEqual(AA_NORMAL_TEXT);
    },
  );

  it('primary cumple la cota del auditor: L(primary) ≤ 0,1833 con onPrimary blanco', () => {
    // 4,5:1 con blanco ⇒ L ≤ (1,0 + 0,05)/4,5 − 0,05 = 0,18333…
    expect(relativeLuminance(SCREEN_COLORS.primary)).toBeLessThanOrEqual(1.05 / 4.5 - 0.05);
  });

  it('primary sigue siendo el azul de identidad (matiz ≈210° del #208AEF original)', () => {
    expect(SCREEN_COLORS.primary).toMatch(/^#[0-9A-Fa-f]{6}$/);
    const hue = hueOf(SCREEN_COLORS.primary);
    expect(hue).toBeGreaterThanOrEqual(200);
    expect(hue).toBeLessThanOrEqual(220);
  });
});

/** Matiz HSL en grados (0-360) de un color hexadecimal #RRGGBB. */
function hueOf(hex: string): number {
  const [r = 0, g = 0, b = 0] = [0, 2, 4].map((i) => parseInt(hex.slice(i + 1, i + 3), 16) / 255);
  const max = Math.max(r, g, b);
  const min = Math.min(r, g, b);
  const d = max - min;
  if (d === 0) return 0;
  let h: number;
  if (max === r) h = ((g - b) / d) % 6;
  else if (max === g) h = (b - r) / d + 2;
  else h = (r - g) / d + 4;
  return ((h * 60) + 360) % 360;
}
