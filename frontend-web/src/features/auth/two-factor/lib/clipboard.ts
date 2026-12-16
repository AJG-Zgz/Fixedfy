/**
 * Acceso defensivo a la Clipboard API (spec 004 WEB-01). `lib.dom` declara
 * `navigator.clipboard` como SIEMPRE presente, pero no lo está en navegadores
 * antiguos ni en entornos headless (jsdom): el tipo se ensancha por cast
 * estructural (vía `unknown`, sin `any` y sin mentir al resto del árbol) y el
 * método se verifica en runtime. Se expone SOLO la escritura —usada para el
 * secreto TOTP y los códigos de recuperación tras petición explícita del
 * usuario (H-14: el material sensible nunca se lee de vuelta ni se cachea)— y
 * el fallo se devuelve como `false`, nunca como excepción.
 */
interface WriteClipboard {
  readonly writeText?: (data: string) => Promise<void>;
}

interface NavigatorLike {
  readonly clipboard?: WriteClipboard;
}

export async function copyTextToClipboard(text: string): Promise<boolean> {
  // La ANOTACIÓN ensancha la vista: `Navigator` es estructuralmente asignable
  // a `NavigatorLike` (clipboard/ writeText tratados como opcionales).
  const host: NavigatorLike = navigator;
  const writeText = host.clipboard?.writeText;
  if (typeof writeText !== 'function') {
    return false;
  }
  try {
    // `call` preserva el receptor nativo (`navigator.clipboard`), requerido
    // por la implementación del navegador.
    await writeText.call(host.clipboard, text);
    return true;
  } catch {
    // Permisos denegados o foco perdido: la UI ofrece el fallback manual.
    return false;
  }
}
