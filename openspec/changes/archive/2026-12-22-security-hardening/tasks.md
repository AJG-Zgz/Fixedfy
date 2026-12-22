# Tareas: security-hardening (spec 017)

> Espejo de `specs/017-security-hardening/tasks.md` (T1–T6). 4 áreas sin solapamiento — paralelizables.
> Marca `[x]` solo con test en verde.

- [ ] T1 Backend: rate limiting subida (BE-DO-01) · guard asignación (BE-INTEG-01) · diffs minimizados (BE-AUD-01) · SafeExtensions (BE-STOR-01)
  - Owner: backend-implementer · Depends: none
  - Acceptance: concurrencia assign dual-BD (1×200+1×409); 429 + Retry-After; diffs sin texto libre; sin regresión.
- [ ] T2 Database/deploy: seed fuera de migración (DB-001) · credenciales fail-fast (DB-003) · append-only AuditLogs (DB-004) · dedup Hydrate (DB-005)
  - Owner: database-implementer · Depends: none
  - Acceptance: BD fresh → 0 organizaciones; compose fail-fast; rol sin UPDATE/DELETE en AuditLogs; dual-BD verde.
- [ ] T3 Web: basename (WEB-003) · .env.example (WEB-004)
  - Owner: web-implementer · Depends: none
  - Acceptance: test basename; suites web verdes.
- [ ] T4 Mobile: purga al logout (MOB-001) · allowBackup (MOB-002)
  - Owner: mobile-implementer · Depends: none
  - Acceptance: test de purga; gates móviles verdes; PENDING_DYNAMIC_TEST declarado.
- [x] T5 Verificación spec↔código (`openspec-verify-change`)
  - ✅ **Evidencia**: No critical; 6/6 requirements con evidencia; validate change passed (0 issues).
  - Owner: orquestador · Depends: T1–T4
- [x] T6 Cierre (sync + archivo + PR)
  - Owner: orquestador · Depends: T5
  - ✅ **Evidencia** (commits `c65beb1` + archivo): sync (6 requirements) + archivo `2026-12-22-security-hardening` + PR a `main`.
  - Owner: orquestador · Depends: T5
