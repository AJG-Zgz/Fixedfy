# Propuesta: security-hardening (spec 017)

## Por qué

La auditoría OWASP de puerta de Fase 2 (005–008, `specs/audits/2026-12-21-owasp-fase2.md`) confirmó 0 críticos de código y 6 avisos accionables (2 familias de modelos). Este lote los corrige junto a las sugerencias baratas, **sin cambios funcionales de producto y sin dependencias nuevas**: los avisos son de higiene/maduración (rate limiting ausente, ciclo de vida de ficheros móviles, semilla dev en migración compartida, credenciales silenciosas en deploy, barrera de asignación, minimización de PII en diffs).

## Qué cambia

- **Backend**: rate limiting por actor en la subida de adjuntos (429 + `Retry-After`, patrón de 004); guard `WHERE AssignedTo IS NULL` en asignación (carrera → 409 único); diffs de auditoría minimizados (longitudes, no texto libre); mapa de extensiones de storage.
- **Infrastructure/deploy**: seed `test-tenant` fuera de la migración (solo `DevSeedRunner` gateado); credenciales de BD fail-fast en compose (sin defaults silenciosos, sin PASSWORD versionado); rol de BD **append-only** sobre `AuditLogs`; dedup en hidratación de hijas.
- **Web**: basename en `saveAttachmentBlob` (espejo privacy); `.env.example` real.
- **Móvil**: purga de adjuntos de caché al cerrar sesión (espejo WB-01); `allowBackup: false` Android + exclusión iOS.

## Fuera de alcance

DB-002/BE-201 (interceptor de escritura tenant → criterio de la 016 UoW) · BE-RGPD-01 (decisión de producto registrada: el contenido de negocio pertenece al tenant; ampliación de export débito v1.1) · WEB-001 (CSP → débito 015 con receta) · BE-CHEAT-01, BE-DOS-02, DB-006, MOB-S01–S04, BE-DEF-01 (débito v1.1).

## Riesgos

- Editar migración ya aplicada: solo BDs dev (sin despliegues productivos; decisión documentada).
- Rate limit: calibrado para no romper flujos legítimos (429 probado; límites declarados en options de 004).

## Compatibilidad

Sin cambios de contrato existente; `429` es código estándar. Sin dependencias nuevas. Reversión: revert del PR.
