# Informe consolidado de auditoría OWASP — AUD-01 (T9)

> Fecha: 2026-12-11 · Cambio: `identity-tenancy-rbac` (spec 003) · Objetivo: ASVS 5.0.0 L2
> Modalidad: análisis estático, solo lectura. **No es certificación ni pentest.**
> Familias de análisis: 4 (coordinador + backend + database + web). El coordinador no pudo lanzar subagentes (límite de profundidad); los tres auditores especializados fueron lanzados directamente por el orquestador — criterio de doble familia cumplido para aislamiento de tenant.

## Resumen ejecutivo

- **0 CRÍTICOS · 0 ALTOS** en las cuatro revisiones. Sin vías de acceso cross-tenant ni omisión de autorización identificadas por ninguna familia.
- **3 MEDIOS/AVISOS**: BK-01 (rate-limiter no atómico, confirmado ×2), DB-01 (snapshot de migraciones ciego al filtro de tenant), DB-02 (AuditLogs fuera del contrato de aislamiento).
- **~8 BAJOS** (BK-02/BK-03/BK-04/WB-01/BK-06/BK-08/BK-A01 + matices) y resto INFO/SUGERENCIA.
- **Consistencia entre familias**: BK-01, BK-03, BK-05, BK-08, WB-01 confirmados independientemente; ninguna contradicción entre informes.
- Controles PASS con evidencia (archivo:línea) en las 4 revisiones: deny-by-default estructural (C-01/H6), resolución por BD por petición (D5/H12, sin caché), gate con exención solo por metadata, guard H8, escáner H1 con allowlist FQN + test guardián, cero SQL crudo, carreras arbitradas por constraints→409, anti-enumeración (CO-007), Argon2id OWASP params, cookie httpOnly+Secure+Strict, token web solo en memoria, audit diff sin PII truncado a 2048, clamp pageSize (F-06), H11 en Domain.

## Hallazgos por componente (ver detalle y triage en `security-triage.md`)

| ID | Sev. | Componente | Resumen |
|---|---|---|---|
| BK-01 | MEDIO | Infra rate-limit | Contador no atómico; ráfaga concurrente supera cuota (F-03/F-07, F-04). Tests 429 actuales son secuenciales. |
| BK-03 | BAJO | Application sesiones | Desactivación no revoca refresh; reactivación renace sesión (endurecimiento compatible con spec). |
| BK-08 | BAJO | Api authz | Fail-closed por fallo de BD traga excepción sin log (observabilidad de outage). |
| BK-A01 | BAJO | Infra/despliegue | Gancho Redis de F-03 no existe (solo comentario); multi-instancia = límites ×N. |
| BK-A02 | INFO | Infra JWT | Sin rotación de claves (deuda plataforma, impacto 15m); PEM sandbox en temp. |
| BK-A03 | INFO | Api JWT | `ValidAlgorithms` sin pinning (defensa gratuita). |
| BK-02/BK-06 | BAJO | Rate-limit/IP | Proxy sin lista de confianza; bucket `"unknown"`. Topología de despliegue. |
| BK-05/WB-03 | BAJO | Web | `parseTotalCount` degrada a `items.length` silenciosamente. |
| WB-01/BK-04 | BAJO-MEDIO | Web | Caché React Query con PII sin purgar en logout/expiración; comentario falso (CWE-525). |
| WB-02 | SUG. | Web | Sin guard `RequireAuth` a nivel de shell (hoy sin riesgo real). |
| WB-04/WB-05 | SUG. | Web/proxy | CSRF condicionado sobre cookie; CSP/cabeceras = despliegue. |
| DB-01 | AVISO | Migraciones | Snapshot/Designer sin `HasQueryFilter` ni converters (deriva futura del control). |
| DB-02 | AVISO | BD audit | `AuditLogs` sin filtro de tenant en el modelo; mutable con rol de app; sin lector hoy. |
| DB-03/BK-07 | AVISO/INFO | Application | Escritura de auditoría no atómica con el commit (laguna ante fallo del 2º save). |
| DB-04 | SUG. | Migraciones | Org-semilla embebida sin gate de entorno (secuestra slug `test-tenant` en despliegue real). |
| DB-05/06/07, S-1..S-3 | SUG. | Varias | Naming del contrato de tenant, escáner regex-eludible, clave alterna compuesta, F-04↔BK-01 en 009, partición unknown, truncado JSON del diff. |

## PENDING_DYNAMIC_TEST (nunca PASS)

1. Efectividad real de rate-limits (concurrencia, proxy, multi-instancia/Redis — F-03; incluye BK-01).
2. DAST: `/api/v1/organizations`, `/api/v1/users*`, gate con manipulación de estado cliente, exposición de Swagger en prod.
3. Desactivado→reactivado con refresh previo (post-fix AUD-02: debe seguir 403).
4. **CI dual-BD** (47/47 local con contenedores 2026-12-11; confirmación CI = condición de archivo).
5. Timing side-channels login (CO-007), CSRF cookie cross-site, cabeceras CSP/HSTS, `gcTime` real del caché web.

## NOT_VERIFIABLE (nunca PASS)

1. CIS Benchmark SQL Server/PostgreSQL (TDE, cuentas de servicio, backups/DR, retención).
2. Cadena de suministro (license-check/`npm audit`/SCA — declarados, no ejecutados en esta revisión) + CVEs de dependencias.
3. Gestión de secretos de despliegue (PEM/KeyVault/connection strings) y permisos del PEM sandbox en hosts dev.
4. Privilegios mínimos de la cuenta de servicio en producción (rol append-only para audit → DEFERRED).

## Límites de la auditoría

- Análisis estático: sin DAST, sin pentest, sin medición de latencias. Los tests en verde se usaron como evidencia, no como cumplimiento.
- No se declara conformidad ASVS 5.0.0 L2 ni MASVS. Referencias ASVS a nivel capítulo/sección según `asvs-id-mapping.md`; números de requisito exactos = `NEEDS_VERIFICATION` (no citados).
- Coberturas parciales declaradas por cada informe (ver informes individuales); lo no leído no produjo hallazgos anticipados según cada familia.
- La ausencia de hallazgos críticos no demuestra que la aplicación sea segura (baseline §11).

## Informes fuente

- Coordinador (consolidación + revisión directa): sesión T9, 2026-12-11.
- `owasp-backend-auditor`: BK-01×2, BK-03, BK-08, BK-A01..A03, PASS backend, PENDING/NOT_VERIFIABLE.
- `owasp-database-auditor`: DB-01..DB-07, PASS persistencia dual-BD, CIS NOT_VERIFIABLE.
- `owasp-web-auditor`: WB-01..WB-05, PASS frontend, PENDING dinámicos.

El triage formal y el estado de cada corrección viven en `security-triage.md` (única fuente de estado).
