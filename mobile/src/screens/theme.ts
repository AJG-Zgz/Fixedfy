/**
 * Tokens visuales compartidos por las pantallas de acceso (login + challenge
 * 2FA). Fuente única para no duplicar literales entre StyleSheet (AGENTS.md
 * §5: sin inline masivos).
 *
 * Equivalencia con el design system D10 (`frontend-web/src/styles.css`):
 * - Escala de espaciado D10: 4 / 8 / 12 / 16 / 24 → `SPACING`.
 * - Radio D10: 8 → `RADIUS`.
 * - Paleta: el móvil mantiene su tema oscuro actual (coherencia intra-plataforma
 *   con la pantalla de login existente, requisito de MOB-01). Los acentos
 *   semánticos (peligro/bloqueo) reproducen el rol de `danger` D10 adaptado al
 *   contraste AA sobre superficie oscura. La alineación total de la app móvil a
 *   los tokens cromáticos D10 (tema claro) es tarea propia del design system
 *   (roadmap 011), no del challenge 2FA.
 */
export const SPACING = {
  xs: 4,
  sm: 8,
  md: 12,
  lg: 16,
  xl: 24,
} as const;

export const RADIUS = 8;

export const SCREEN_COLORS = {
  background: '#0B1220',
  surface: '#111827',
  border: '#334155',
  textPrimary: '#FFFFFF',
  textSecondary: '#E2E8F0',
  textMuted: '#94A3B8',
  dangerBorder: '#F87171',
  dangerBackground: '#3F1D1D',
  dangerText: '#FECACA',
  dangerTextSoft: '#FCA5A5',
  /**
   * FIX MW-A-01 (AUD-01, owasp-mobile-auditor): el `primary` original
   * '#208AEF' daba solo 3,53:1 con onPrimary blanco (texto de botón
   * 16px/700 → exige ≥4,5:1 por WCAG 1.4.3 AA, no cuenta como "large text").
   * Para '#FFFFFF' (L=1,0) el fondo necesita L ≤ 1,05/4,5 − 0,05 = 0,1833.
   * '#1673D1' → L=0,1704 → ratio (1,0+0,05)/(0,1704+0,05) = 4,77:1 ≥ 4,5.
   * Se eligió el azul más cercano al original (matiz ≈210° vs ≈209° del
   * '#208AEF' descartado, y más claro que el ejemplo del auditor '#1467C8')
   * para preservar la identidad visual. Regresión cubierta en
   * `__tests__/theme-contrast.test.ts`.
   */
  primary: '#1673D1',
  primaryDisabled: '#1E3A5F',
  onPrimary: '#FFFFFF',
  /**
   * Tokens añadidos en spec 006 T6 (lista/crear/detalle de incidencias). Cada
   * par texto/fondo entra al gate AA de `__tests__/theme-contrast.test.ts`:
   * warning (banner de cuota 403) y success (aviso post-creación) sobre fondo
   * oscuro, y la etiqueta del chip de estado/taxonomía.
   */
  warningBorder: '#FBBF24',
  warningBackground: '#3F2A0D',
  warningText: '#FDE68A',
  successBackground: '#12351F',
  successText: '#A7F3C0',
  chipBackground: '#1E3A5F',
  chipText: '#BFDBFE',
} as const;
