import { readFileSync } from 'node:fs';
import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { ReactElement } from 'react';

/**
 * T7a (D10, spec 004) — Design system web: tokens CSS y componentes base.
 *
 * Dos niveles de verificación:
 *  1. Fuente CSS (`src/styles.css` leído desde disco): `css:false` en la config
 *     de Vitest significa que jsdom NO aplica los estilos, así que las
 *     garantías de diseño se comprueban sobre el propio CSS (tokens definidos,
 *     selectores documentados, contraste AA calculado con la fórmula WCAG).
 *  2. Contrato de markup: un fixture renderizado con las clases del sistema
 *     verifica que la estructura accesible prometida en la cabecera de
 *     `styles.css` (label/describedby, roles, estados) es lo que WEB-01/WEB-02
 *     deberán replicar en las pantallas.
 */

// `import.meta.dirname` (polyfill de Vitest): ruta absoluta en disco del fichero
// de test. En jsdom `import.meta.url` puede venir como http://, así que se usa
// el dirname + separador POSIX (Node en Windows acepta ambos).
const css = readFileSync(`${import.meta.dirname}/../styles.css`, 'utf8');

/** Bloque `:root` claro (primer bloque anclado al inicio de línea). */
function lightRootBlock(): string {
  const match = /^:root \{([\s\S]*?)\n\}/m.exec(css);
  if (!match?.[1]) {
    throw new Error('styles.css debe abrir con un bloque `:root { … }` de tokens');
  }
  return match[1];
}

/** Bloque `:root` anidado en `@media (prefers-color-scheme: dark)`. */
function darkRootBlock(): string {
  const match =
    /@media \(prefers-color-scheme: dark\) \{[\s\S]*?:root \{([\s\S]*?)\n {2}\}/.exec(css);
  if (!match?.[1]) {
    throw new Error('styles.css debe definir el override `@media (prefers-color-scheme: dark)`');
  }
  return match[1];
}

/** Mapas `--token → #rrggbb` de un bloque (solo declaraciones hex literales). */
function hexTokens(block: string): Map<string, string> {
  const map = new Map<string, string>();
  const re = /(--ff-[a-z0-9-]+):\s*(#[0-9a-fA-F]{6})\s*;/g;
  let match: RegExpExecArray | null;
  while ((match = re.exec(block)) !== null) {
    const token = match[1];
    const value = match[2];
    if (token && value) {
      map.set(token, value.toLowerCase());
    }
  }
  return map;
}

function requireHex(map: Map<string, string>, token: string): string {
  const value = map.get(token);
  if (!value) {
    throw new Error(`token ${token} no está definido como hex en el bloque esperado`);
  }
  return value;
}

/* ── WCAG 2.x: luminancia relativa y ratio de contraste ─────────────────── */
function srgbChannel(byte: number): number {
  const s = byte / 255;
  return s <= 0.04045 ? s / 12.92 : Math.pow((s + 0.055) / 1.055, 2.4);
}

function relativeLuminance(hex: string): number {
  const r = srgbChannel(Number.parseInt(hex.slice(1, 3), 16));
  const g = srgbChannel(Number.parseInt(hex.slice(3, 5), 16));
  const b = srgbChannel(Number.parseInt(hex.slice(5, 7), 16));
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}

function contrastRatio(fg: string, bg: string): number {
  const fgL = relativeLuminance(fg);
  const bgL = relativeLuminance(bg);
  return (Math.max(fgL, bgL) + 0.05) / (Math.min(fgL, bgL) + 0.05);
}

/** Pares texto/fondo que el design system garantiza en AA (≥4.5:1). */
const AA_PAIRS: ReadonlyArray<readonly [string, string]> = [
  ['--ff-color-text', '--ff-color-bg'],
  ['--ff-color-text-muted', '--ff-color-bg'],
  ['--ff-color-text-muted', '--ff-color-bg-subtle'],
  ['--ff-color-on-primary', '--ff-color-primary'],
  ['--ff-color-on-secondary', '--ff-color-secondary'],
  ['--ff-color-on-danger', '--ff-color-danger'],
  ['--ff-color-success', '--ff-color-bg'],
  ['--ff-color-warning', '--ff-color-bg'],
  ['--ff-color-danger', '--ff-color-bg'],
];

const COLOR_TOKENS = [
  '--ff-color-bg',
  '--ff-color-bg-subtle',
  '--ff-color-bg-hover',
  '--ff-color-bg-raised',
  '--ff-color-text',
  '--ff-color-text-muted',
  '--ff-color-primary',
  '--ff-color-primary-hover',
  '--ff-color-primary-soft',
  '--ff-color-on-primary',
  '--ff-color-secondary',
  '--ff-color-on-secondary',
  '--ff-color-success',
  '--ff-color-success-soft',
  '--ff-color-on-success',
  '--ff-color-warning',
  '--ff-color-warning-soft',
  '--ff-color-on-warning',
  '--ff-color-danger',
  '--ff-color-danger-hover',
  '--ff-color-danger-soft',
  '--ff-color-on-danger',
  '--ff-color-border',
  '--ff-color-border-strong',
  '--ff-color-focus-ring',
] as const;

const SYSTEM_TOKENS = [
  '--ff-font-family-sans',
  '--ff-font-family-mono',
  '--ff-text-xs',
  '--ff-text-sm',
  '--ff-text-base',
  '--ff-text-lg',
  '--ff-text-xl',
  '--ff-text-2xl',
  '--ff-text-3xl',
  '--ff-font-weight-normal',
  '--ff-font-weight-medium',
  '--ff-font-weight-semibold',
  '--ff-font-weight-bold',
  '--ff-line-height-none',
  '--ff-line-height-tight',
  '--ff-line-height-normal',
  '--ff-line-height-relaxed',
  '--ff-space-1',
  '--ff-space-2',
  '--ff-space-3',
  '--ff-space-4',
  '--ff-space-5',
  '--ff-space-6',
  '--ff-space-7',
  '--ff-space-8',
  '--ff-radius-sm',
  '--ff-radius-md',
  '--ff-radius-lg',
  '--ff-radius-full',
  '--ff-shadow-sm',
  '--ff-shadow-md',
  '--ff-shadow-lg',
  '--ff-transition-fast',
  '--ff-transition-base',
  '--ff-focus-ring-width',
  '--ff-focus-ring-offset',
  '--ff-z-dropdown',
  '--ff-z-modal',
  '--ff-z-skip-link',
  '--ff-layout-max-width',
] as const;

const LEGACY_ALIASES = [
  '--ff-bg',
  '--ff-fg',
  '--ff-accent',
  '--ff-muted',
  '--ff-ok',
  '--ff-warn',
] as const;

const COMPONENT_SELECTORS = [
  // botones
  '.btn',
  '.btn-primary',
  '.btn-secondary',
  '.btn-danger',
  '.btn--sm',
  '.btn--lg',
  '.btn--block',
  // formularios
  '.field',
  '.field__label',
  '.field__hint',
  '.field__error',
  '.input',
  '.input--otp',
  '.select',
  '.textarea',
  // tarjeta
  '.card',
  '.card__header',
  '.card__title',
  '.card__body',
  '.card__footer',
  // alertas / callouts
  '.alert',
  '.alert--info',
  '.alert--success',
  '.alert--warning',
  '.alert--danger',
  '.callout',
  // badges / etiquetas
  '.badge',
  '.badge--neutral',
  '.badge--success',
  '.badge--warning',
  '.badge--danger',
  '.tag',
  // tablas
  '.table',
  '.table--zebra',
  '.table__actions',
  '.table .is-pending',
  '.table .is-selected',
  // modal (+ variante destructiva con doble confirmación)
  '.modal',
  '.modal__dialog',
  '.modal__header',
  '.modal__title',
  '.modal__close',
  '.modal__body',
  '.modal__footer',
  '.modal--danger',
  ".modal--danger[data-confirm-step='2'] .modal__confirm",
  '.modal__type-to-confirm',
  // carga / vacío
  '.spinner',
  '.spinner--sm',
  '.spinner--lg',
  '.loading-state',
  '.empty-state',
  // a11y
  '.skip-link',
  '.visually-hidden',
  // selectores legacy conservados (compatibilidad specs 001-003)
  '.form-field',
  '.form-hint',
  '.field-error',
  '.form-alert',
  '.form-success',
  '.status-badge',
  '.users-table',
  '.user-row-actions',
  '.login-submit',
] as const;

describe('design tokens — :root de styles.css (T7a/D10)', () => {
  const lightBlock = lightRootBlock();

  it.each([...COLOR_TOKENS, ...SYSTEM_TOKENS, ...LEGACY_ALIASES])(
    'define el token %s',
    (token) => {
      expect(lightBlock).toMatch(new RegExp(`^\\s*${token}:`, 'm'));
    },
  );

  it('expone la paleta en modo oscuro redefiniendo las primitivas', () => {
    const dark = hexTokens(darkRootBlock());
    for (const token of [
      '--ff-color-bg',
      '--ff-color-text',
      '--ff-color-primary',
      '--ff-color-success',
      '--ff-color-warning',
      '--ff-color-danger',
    ] as const) {
      // Si falla, el `received: false` se atribuye a este token: el bucle es
      // secuencial y el primer fallo identifica el que falta.
      expect(dark.has(token)).toBe(true);
    }
  });

  it('mantiene el aliasing legacy (--ff-bg/--ff-fg/…) enlazado a los tokens semánticos', () => {
    const pairs: ReadonlyArray<readonly [string, string]> = [
      ['--ff-bg', '--ff-color-bg'],
      ['--ff-fg', '--ff-color-text'],
      ['--ff-accent', '--ff-color-primary'],
      ['--ff-muted', '--ff-color-text-muted'],
      ['--ff-ok', '--ff-color-success'],
      ['--ff-warn', '--ff-color-warning'],
    ];
    for (const [legacy, semantic] of pairs) {
      // Fallo secuencial: el primer par sin alias identifica el problema.
      expect(lightBlock).toMatch(new RegExp(`${legacy}:\\s*var\\(${semantic}\\)`));
    }
  });

  it('usa un stack tipográfico de sistema (OSS, sin assets de terceros)', () => {
    expect(lightBlock).toMatch(/--ff-font-family-sans:\s*system-ui/);
    expect(lightBlock).toMatch(/--ff-font-family-mono:\s*ui-monospace/);
  });

  it('no introduce dependencias externas (sin @import ni url())', () => {
    expect(css).not.toMatch(/@import/);
    expect(css).not.toMatch(/url\(/);
  });
});

describe('contraste AA (WCAG ≥4.5:1) sobre los hex declarados', () => {
  const light = hexTokens(lightRootBlock());
  const dark = new Map([...light, ...hexTokens(darkRootBlock())]);

  it.each(AA_PAIRS)('light %s sobre %s', (fg, bg) => {
    expect(contrastRatio(requireHex(light, fg), requireHex(light, bg))).toBeGreaterThanOrEqual(4.5);
  });

  it.each(AA_PAIRS)('dark %s sobre %s', (fg, bg) => {
    expect(contrastRatio(requireHex(dark, fg), requireHex(dark, bg))).toBeGreaterThanOrEqual(4.5);
  });
});

describe('componentes base — clases documentadas en styles.css', () => {
  // Sin comentarios: las ocurrencias mencionadas en la documentación de la
  // cabecera no deben satisfacer las aserciones (se verifica el código real).
  const code = css.replace(/\/\*[\s\S]*?\*\//g, '');

  it.each(COMPONENT_SELECTORS)('define el selector %s', (selector) => {
    // Escape para regex: literales + espacios colapsables. El borde derecho
    // del selector no puede continuar la palabra (`.table` ≠ `.table--zebra`)
    // y puede ir seguido de más selectores compuestos hasta la llave.
    const pattern = selector
      .replace(/[.*+?^${}()|[\]\\]/g, '\\$&')
      .replace(/ /g, '\\s+');
    expect(code).toMatch(new RegExp(`${pattern}(?![\\w-])[^{}]*\\{`));
  });

  it('define un anillo de foco visible global con los tokens de foco', () => {
    expect(css).toMatch(/:focus-visible/);
    expect(css).toMatch(
      /outline:\s*var\(--ff-focus-ring-width\)\s+solid\s+var\(--ff-color-focus-ring\)/,
    );
    // El selector global cubre elementos interactivos sin añadir especificidad.
    expect(css).toMatch(/:where\(a,\s*button,\s*input,\s*select,[\s\S]*?\):focus-visible\s*\{/);
  });

  it('define el spinner en CSS puro y respeta prefers-reduced-motion', () => {
    expect(css).toMatch(/@keyframes\s+ff-spin/);
    expect(css).toMatch(/\.spinner\s*\{[\s\S]*?animation:\s*ff-spin/);
    expect(css).toMatch(/@media\s*\(prefers-reduced-motion:\s*reduce\)/);
  });

  it('mantiene los estados de fila y variantes heredadas del dominio (data-status)', () => {
    for (const status of ['active', 'invited', 'deactivated'] as const) {
      expect(css).toContain(`.status-badge[data-status='${status}']`);
    }
  });
});

/* ── Contrato de markup (fixture RTL) ──────────────────────────────────────
   jsdom no aplica el CSS (config `css: false`); lo que se fija aquí es la
   ESTRUCTURA accesible que las clases del sistema presuponen, para que
   WEB-01/WEB-02 la repliquen al consumir los componentes. */

function DesignSystemFixture(): ReactElement {
  return (
    <div>
      <a className="skip-link" href="#main">
        Saltar al contenido
      </a>
      <main id="main">
        <button type="button" className="btn btn-primary">
          Guardar
        </button>
        <button type="button" className="btn btn-secondary btn--sm" disabled>
          Cancelar
        </button>
        <button type="button" className="btn btn-danger" aria-busy="true" disabled>
          <span className="spinner spinner--sm" />
          Eliminando
        </button>

        <div className="field">
          <label className="field__label" htmlFor="ds-code">
            Código de verificación
          </label>
          <input
            id="ds-code"
            className="input input--otp"
            aria-invalid="true"
            aria-describedby="ds-code-error"
          />
          <p id="ds-code-error" className="field__error">
            Código no válido
          </p>
        </div>

        <section className="card" aria-labelledby="ds-card-title">
          <header className="card__header">
            <h2 className="card__title" id="ds-card-title">
              Seguridad
            </h2>
          </header>
          <div className="card__body">
            <span className="badge" data-status="active">
              Activo
            </span>
            <span className="tag">2FA</span>
            <div className="alert alert--danger" role="alert">
              <p>Acceso denegado</p>
            </div>
          </div>
          <footer className="card__footer">
            <span className="spinner" role="status">
              <span className="visually-hidden">Cargando</span>
            </span>
          </footer>
        </section>

        <p className="empty-state">Sin resultados</p>

        <div className="modal modal--danger" data-confirm-step="2" role="presentation">
          <div className="modal__dialog" role="dialog" aria-modal="true" aria-labelledby="ds-modal-title">
            <header className="modal__header">
              <h2 className="modal__title" id="ds-modal-title">
                Eliminar cuenta
              </h2>
              <button type="button" className="modal__close" aria-label="Cerrar">
                ×
              </button>
            </header>
            <div className="modal__body">
              <input className="input modal__type-to-confirm" aria-label="Escribe ELIMINAR" />
            </div>
            <footer className="modal__footer">
              <button type="button" className="btn btn-secondary">
                Volver
              </button>
              <button type="button" className="btn btn-danger modal__confirm">
                Confirmar borrado
              </button>
            </footer>
          </div>
        </div>
      </main>
    </div>
  );
}

describe('contrato de markup de los componentes (fixture)', () => {
  it('renderiza la estructura accesible prometida por la guía de estilos', () => {
    const { container } = render(<DesignSystemFixture />);

    // Skip-link: primer enlace del documento, destino #main.
    const skip = container.querySelector('a.skip-link');
    expect(skip).not.toBeNull();
    expect(skip).toHaveAttribute('href', '#main');
    expect(container.querySelector('#main')).not.toBeNull();

    // Botones: variantes + estados disabled/busy.
    expect(screen.getByRole('button', { name: 'Guardar' })).toHaveClass('btn', 'btn-primary');
    const cancel = screen.getByRole('button', { name: 'Cancelar' });
    expect(cancel).toHaveClass('btn--sm');
    expect(cancel).toBeDisabled();
    const busy = screen.getByRole('button', { name: 'Eliminando' });
    expect(busy).toHaveAttribute('aria-busy', 'true');
    expect(busy.querySelector('.spinner')).not.toBeNull();

    // Campo con error: label + aria-invalid + descrito por .field__error.
    const code = screen.getByLabelText('Código de verificación');
    expect(code).toHaveClass('input', 'input--otp');
    expect(code).toHaveAttribute('aria-invalid', 'true');
    expect(code).toHaveAccessibleDescription('Código no válido');

    // Badge de estado del dominio (data-status) y alerta con role.
    expect(container.querySelector('.badge[data-status="active"]')).not.toBeNull();
    expect(screen.getByRole('alert')).toHaveClass('alert', 'alert--danger');

    // Spinner con name accesible (role=status + texto sr-only).
    expect(screen.getByRole('status')).toHaveTextContent('Cargando');

    // Modal: dialog aria-modal etiquetado, close con nombre y doble paso.
    const dialog = screen.getByRole('dialog');
    expect(dialog).toHaveAttribute('aria-modal', 'true');
    expect(dialog).toHaveAttribute('aria-labelledby', 'ds-modal-title');
    expect(screen.getByRole('button', { name: 'Cerrar' })).toHaveClass('modal__close');
    expect(container.querySelector(".modal--danger[data-confirm-step='2']")).not.toBeNull();
    expect(screen.getByRole('button', { name: 'Confirmar borrado' })).toHaveClass('modal__confirm');
  });
});
