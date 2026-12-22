# Tasks 017: Security hardening

> Spec: `specs/017-security-hardening/spec.md` · Plan: `specs/017-security-hardening/plan.md`
> Marca `[x]` solo con test en verde. 4 áreas sin solapamiento de ficheros — paralelizables.
> Origen: acta `specs/audits/2026-12-21-owasp-fase2.md` (AVISOS ACCEPTED + sugerencias baratas).

## Backend

- [x] T1 — Backend: rate limiting de subida (BE-DO-01), guard de asignación (BE-INTEG-01), diffs minimizados (BE-AUD-01), SafeExtensions (BE-STOR-01)
  - Owner: backend-implementer · Depends: none
  - Scope: `backend/src/Fixedfy.Api/**`, `backend/src/Fixedfy.Application.Ticketing/**`, `backend/src/Fixedfy.Infrastructure/**` (repos/Storage), tests
  - Acceptance: test de concurrencia assign dual-BD (1×200+1×409); test 429 + `Retry-After`; diffs sin texto libre; sin regresión; build/format.
  - ✅ **Evidencia** (commit `e069e75` + remate): `SaveWithAssigneeGuardAsync` (patrón status guard) con test de carrera **dual 2/2 en ambos motores** (1×200 + 1×409 `AlreadyAssigned`, auditoría 1 `IncidentAssigned` + 1 `IncidentAssignFailed`, sin doble write); rate limit por actor (2/min configurable) → test 429 1/1 con `Retry-After` y partición demostrada; diffs `nameLength`/`titleLength`/`descriptionLength` (patrón `bodyLength`); `SafeExtensions` completo. Suites: Application 306/306, Identity 205/205, Infrastructure 359/359, Api offline 383/384 (único fail = flake F-02 verificado aislado); build 0/0 y format sln limpio.
- [x] T2 — Database/deploy: seed fuera de migración (DB-001), credenciales fail-fast (DB-003), append-only AuditLogs (DB-004), dedup Hydrate (DB-005)
  - Owner: database-implementer · Depends: none
  - Scope: `backend/src/Fixedfy.Infrastructure/Persistence/**` + Migrations, `deploy/**`, tests
  - Acceptance: BD fresh → 0 organizaciones; `docker compose config` sin env falla; rol sin UPDATE/DELETE en AuditLogs; dual-BD verde.
  - ✅ **Evidencia** (commit `e069e75`): BD fresh migrada → 0 orgs (SQLite + dual); `DevSeedRunner` única fuente (id estable; aserción de idempotencia reforzada — la previa era vacua por log compartido); compose fail-fast `${VAR:?}` (sin env exit 1 / con env exit 0, base + overlay TLS); **append-only `AuditLogs` verificado en motor real** (event trigger → solo INSERT+SELECT); dedup `Hydrate` con test; **dual 10/10 ambos motores** (SQL Server incluido). Colateral documentado: `TestTenantSeed.EnsureTestTenantAsync` en 6 soportes de Api.Tests.
  - Acceptance: BD fresh → 0 organizaciones; `docker compose config` sin env falla; rol sin UPDATE/DELETE en AuditLogs; dedup con test; dual-BD verde.
- [x] T3 — Web: basename en descarga (WEB-003), `.env.example` (WEB-004)
  - Owner: web-implementer · Depends: none
  - Scope: `frontend-web/src/features/incidents/**`, `frontend-web/.env.example`, tests
  - Acceptance: test basename; lint/typecheck/test verde.
  - ✅ **Evidencia** (commit `fda4482`): helper compartido `src/lib/download-filename.ts` (100% cobertura, elimina la duplicación causa-raíz de WEB-003); tests de traversal→basename; **corrida oficial 592/592** con cobertura ≥70% en 4 ejes; typecheck/lint/check:api-client limpios. WEB-004: `.env.example` ya existía en HEAD (dotfile invisible al auditor — falso positivo); corregidos solo comentarios contradictorios.
- [x] T4 — Mobile: purga de adjuntos al logout (MOB-001), allowBackup false (MOB-002)
  - Owner: mobile-implementer · Depends: none
  - Scope: `mobile/src/**`, `mobile/app.json`, tests
  - Acceptance: test de purga al logout; gates móviles verdes; PENDING_DYNAMIC_TEST (manifest nativo) declarado.
  - ✅ **Evidencia** (commit `77b7b25`): Jest 26/26 suites · 627/627 (+17); lint/typecheck/i18n/check:api-client limpios; guard estático 19/19; doble mecanismo de purga nunca-rechaza; `allowBackup: false` + rationale iOS (`Paths.cache` = `Library/Caches`, excluido por plataforma). PENDING_DYNAMIC_TEST: manifest nativo (primer prebuild) y purga física en dispositivo.
- [x] T5 — Verificación spec↔código (`openspec-verify-change`)
  - Owner: orquestador · Depends: T1–T4
  - ✅ **Evidencia** (2026-12-22): 6/6 requirements del delta con evidencia ejecutada (carrera asignación dual 2/2 motores; 429 con partición por actor; diffs sin texto libre — 2 asserts de taxonomía desactualizados corregidos contra BE-AUD-01; BD fresh 0 orgs; compose fail-fast; append-only en motor real; basename web 592/592; purga móvil 627/627). **No critical; ready for archive** (`openspec validate` change: passed, 0 issues).
- [x] T6 — Cierre (sync + archivo + PR)
  - Owner: orquestador · Depends: T5
  - ✅ **Evidencia** (commits `c65beb1` + archivo): sync → `openspec/specs/security-hardening/` con 6 requirements; archivo `2026-12-22-security-hardening`; PR a `main`.
