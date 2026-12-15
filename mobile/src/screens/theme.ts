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
  primary: '#208AEF',
  primaryDisabled: '#1E3A5F',
  onPrimary: '#FFFFFF',
} as const;
