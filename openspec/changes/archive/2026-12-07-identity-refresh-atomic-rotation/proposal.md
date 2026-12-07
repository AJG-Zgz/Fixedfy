# Proposal: identity-refresh-atomic-rotation

## Why

La CI de la PR #4 atrapó empíricamente la ventana `R-1` (re-auditoría TOCTOU-1, catalogada hasta ahora como teórica): `LogoutAll_Race_WithRefresh_DoesNotReturn500` falló en Postgres con un refresh token hijo de rotación `IsRevoked=False` tras un logout-all con 204.

Causa raíz: la rotación actual persiste la revocación del padre (lote solo-UPDATE) y la INSERT del hijo en **dos commits independientes**. Si el hijo se confirma después de la última verificación post-guardado del logout-all, sobrevive activo. Ninguna cantidad de reintentos del lado logout-all cierra eso mientras rotación = 2 commits.

## What Changes

Rotación **atómica**: revocación del original y INSERT del hijo en un único `SaveChanges` (transacción implícita de EF), más traducción de deadlock-víctima (SQL Server 1205 / Postgres 40P01) a `RefreshTokenConcurrencyException` como defensa en profundidad.

- **Sin cambio de contrato de spec** (`skip_specs: true`): el comportamiento externo ya especificado se mantiene (exactamente un ganador por carrera, `TokenReused` limpio, logout-all con cero tokens activos tras 204). Este change hace la garantía **determinista** en vez de probabilística.
- **Modifica el diseño del lote solo-UPDATE de CO-004** (aprobación humana 2026-12-07): el punto de serialización de la carrera es el UPDATE condicional sobre la fila del token (`RefreshToken.Version`), que sigue siendo la primera escritura de cada transacción; el INSERT no crea ciclo de locks. CO-004 se conserva íntegro.
- **Sin migración ni cambios de esquema.** API, contratos, i18n y licencias sin impacto.

## Impact

- Affected specs: ninguna (skip_specs).
- Affected code: `backend/src/Fixedfy.Application.Identity/Commands/RefreshCommand.cs`, `backend/src/Fixedfy.Infrastructure/Persistence/Repositories/EfRefreshTokenStore.cs`, `backend/src/Fixedfy.Application.Identity/Commands/LogoutCommand.cs` (comentarios), tests (`AuthEndpointsDualDatabaseTests.cs`, `RefreshCommandHandlerTests.cs`/`Fakes.cs`).
- Consulta de diseño: `technical-architect` (2026-12-07) recomendó esta opción frente a época de sesión (más compleja, con ventana residual).
