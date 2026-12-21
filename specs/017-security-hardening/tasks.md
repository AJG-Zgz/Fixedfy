# Tasks 017: Security hardening

> Spec: `specs/017-security-hardening/spec.md` · Plan: `specs/017-security-hardening/plan.md`
> Marca `[x]` solo con test en verde. 4 áreas sin solapamiento de ficheros — paralelizables.
> Origen: acta `specs/audits/2026-12-21-owasp-fase2.md` (AVISOS ACCEPTED + sugerencias baratas).

## Backend

- [ ] T1 — Backend: rate limiting de subida (BE-DO-01), guard de asignación (BE-INTEG-01), diffs minimizados (BE-AUD-01), SafeExtensions (BE-STOR-01)
  - Owner: backend-implementer · Depends: none
  - Scope: `backend/src/Fixedfy.Api/**`, `backend/src/Fixedfy.Application.Ticketing/**`, `backend/src/Fixedfy.Infrastructure/**` (repos/Storage), tests
  - Acceptance: test de concurrencia assign dual-BD (1×200+1×409); test 429 + `Retry-After`; diffs sin texto libre; sin regresión; build/format.
- [ ] T2 — Database/deploy: seed fuera de migración (DB-001), credenciales fail-fast (DB-003), append-only AuditLogs (DB-004), dedup Hydrate (DB-005)
  - Owner: database-implementer · Depends: none
  - Scope: `backend/src/Fixedfy.Infrastructure/Persistence/**` + Migrations, `deploy/**`, tests
  - Acceptance: BD fresh → 0 organizaciones; `docker compose config` sin env falla; rol sin UPDATE/DELETE en AuditLogs; dedup con test; dual-BD verde.
- [ ] T3 — Web: basename en descarga (WEB-003), `.env.example` (WEB-004)
  - Owner: web-implementer · Depends: none
  - Scope: `frontend-web/src/features/incidents/**`, `frontend-web/.env.example`, tests
  - Acceptance: test basename; lint/typecheck/test verde.
- [x] T4 — Mobile: purga de adjuntos al logout (MOB-001), allowBackup false (MOB-002)
  - Owner: mobile-implementer · Depends: none
  - Scope: `mobile/src/**`, `mobile/app.json`, tests
  - Acceptance: test de purga al logout; gates móviles verdes; PENDING_DYNAMIC_TEST (manifest nativo) declarado.
  - ✅ **Evidencia** (commit `77b7b25`): Jest 26/26 suites · 627/627 (+17); lint/typecheck/i18n/check:api-client limpios; guard estático 19/19; doble mecanismo de purga nunca-rechaza; `allowBackup: false` + rationale iOS (`Paths.cache` = `Library/Caches`, excluido por plataforma). PENDING_DYNAMIC_TEST: manifest nativo (primer prebuild) y purga física en dispositivo.
- [ ] T5 — Verificación spec↔código (`openspec-verify-change`)
  - Owner: orquestador · Depends: T1–T4
- [ ] T6 — Cierre (sync + archivo + PR)
  - Owner: orquestador · Depends: T5
