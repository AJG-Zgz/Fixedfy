namespace Fixedfy.Application.Identity.Security;

/// <summary>
/// Guarda de puertos para la transición BE-02→BE-03/BE-04 (spec 004): los handlers de 2FA/
/// privacidad declaran sus puertos nuevos como OPCIONALES en DI (con default <c>null</c>) para no
/// romper la validación on-build del host de Api mientras las implementaciones
/// (<c>AesGcmSecretProtector</c>, <c>Rfc6238TotpVerifier</c>, generadores, almacén de retención,
/// lector de auditoría) no estén registradas. Al INVOCAR el caso de uso, la ausencia del puerto
/// es un fallo explícito con mensaje accionable — jamás un <see cref="NullReferenceException"/>.
/// <para>
/// Los endpoints que llegan a estos handlers no existen todavía (BE-04 añade los de spec §5), de
/// modo que ninguna ruta viva de 002/003 puede disparar el guard; el login con challenge solo se
/// alcanza con un usuario con 2FA habilitado (ninguno en seed). BE-03/BE-04 DEBEN registrar todos
/// los puertos y eliminar este patrón transitional si lo desean (las guardas permanecen inofensivas).
/// </para>
/// </summary>
public static class PortGuards
{
    public static T Required<T>(T? port) where T : class =>
        port ?? throw new InvalidOperationException(
            $"{typeof(T).Name} no está registrado en DI (implementación pendiente de BE-03/BE-04, spec 004).");
}
