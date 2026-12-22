Closes specs/017-security-hardening.

## Resumen

Lote de hardening de seguridad derivado de la **auditoría OWASP de puerta de Fase 2** (005–008, acta en `specs/audits/2026-12-21-owasp-fase2.md`): corrige los 6 avisos ACCEPTED y las sugerencias baratas. **Sin cambios funcionales de producto y sin dependencias nuevas.**

## Correcciones por área

| Área | Hallazgos | Corrección |
|---|---|---|
| **Backend** | BE-DO-01 · BE-INTEG-01 · BE-AUD-01 · BE-STOR-01 | Rate limit por actor en la subida de adjuntos (`429` + `Retry-After`, contrato `RateLimitExceeded` de 004; decisión documentada sobre limiter global) · guard `WHERE AssignedTo IS NULL` (patrón del status guard de 007) → carrera de asignación determinista · diffs de auditoría minimizados (`titleLength`/`nameLength`/`descriptionLength`, patrón `bodyLength`) · `SafeExtensions` completo |
| **Persistencia/deploy** | DB-001 · DB-003 · DB-004 · DB-005 | Seed `test-tenant` retirado de la migración (`DevSeedRunner` gateado como única fuente, id estable, idempotencia verificada) · credenciales de BD **fail-fast** (`${VAR:?}` en compose, `ALTER ROLE` por bootstrap sin PASSWORD versionado) · **append-only `AuditLogs`** (event trigger Postgres, verificado en motor real: `fixedfy_app` solo INSERT+SELECT) · dedup en hidratación de hijas |
| **Web** | WEB-003 · WEB-004 | Helper compartido `src/lib/download-filename.ts` (basename en la descarga de adjuntos y privacy — elimina la duplicación causa-raíz) · comentarios alineados (`.env.example` ya existía en HEAD — falso positivo del auditor) |
| **Móvil** | MOB-001 · MOB-002 | Purga de adjuntos de `Paths.cache` en la transición de sesión (doble mecanismo: registro exacto + barrido por namespace, nunca rechaza) · `android.allowBackup: false` (los adjuntos ya vivían en `getCacheDir()` excluido del Auto Backup; iOS `Paths.cache` = `Library/Caches` excluido por plataforma) |

## Fuera de alcance (registrado)

DB-002/BE-201 (interceptor de escritura tenant) → **criterio de aceptación de la 016 `persistence-uow`** · BE-RGPD-01 → decisión de producto: el contenido de negocio pertenece al tenant (self-service cubre identidad) · WEB-001 → débito 015 con receta CSP · BE-CHEAT-01/BE-DOS-02/DB-006/MOB-S01–S04/BE-DEF-01 → débito v1.1.

## Verificación

- **Carrera de asignación: dual 2/2 motores** (1×200 + 1×409 `AlreadyAssigned`, auditoría exacta sin doble write) · test 429 1/1 con partición por actor demostrada · compose fail-fast verificado (sin env → exit 1) · append-only verificado **en motor real** · BD fresh migrada → 0 organizaciones.
- Suites: Application **306/306** · Identity **205/205** · Infrastructure **359/359** · Api offline **383/384** (único fail = flake F-02 preexistente, verificado 1/1 aislado) · Api dual **10/10** (TenancySchema) · web **592/592** (helper 100%) · móvil **627/627** (guard estático 19/19).
- Build 0/0 · `dotnet format` sln limpio · contenedores efímeros limpiados.
- T5 spec↔código: **No critical; ready for archive** (`openspec validate` change: passed, 0 issues).

## Checklist AGENTS §11

- [x] Spec + plan + tasks + design enlazados (specs/017 + archive 2026-12-22)
- [x] Tests verde sin regresión + dual-BD donde toca
- [x] i18n ES/EN (429 reutiliza textos existentes; sin textos nuevos)
- [x] Sin dependencias nuevas (§9); `dotnet format` + ESLint OK
- [x] PENDING_DYNAMIC_TEST declarados (manifest nativo móvil; CIS de staging/production) — nunca como PASS
