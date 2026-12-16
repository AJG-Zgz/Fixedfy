/**
 * Render cliente del QR de enrolamiento 2FA (plan D9: `qrcode` MIT, declarada en
 * `package.json`). La URI `otpauth://` —que contiene el secreto TOTP en claro—
 * SOLO se usa aquí, en memoria, para pintar el PNG; nunca se persiste, se loguea
 * ni viaja a ningún otro destino (H-14). El import dinámico mantiene `qrcode`
 * fuera del arranque de la app y permite sustituir el módulo en los tests.
 */
export interface QrRenderOptions {
  /** Tamaño del cuadrado en píxeles (par de la app: móvil escanea holgado). */
  readonly size?: number;
}

const QR_DEFAULT_SIZE = 224;

/** Genera un data-URL `image/png` desde la URI otpauth. Rechaza entrada vacía. */
export async function renderOtpauthQr(
  otpauthUri: string,
  options: QrRenderOptions = {},
): Promise<string> {
  if (otpauthUri === '') {
    throw new Error('otpauth-uri vacío');
  }
  const { toDataURL } = await import('qrcode');
  return toDataURL(otpauthUri, {
    errorCorrectionLevel: 'M',
    margin: 2,
    width: options.size ?? QR_DEFAULT_SIZE,
  });
}
