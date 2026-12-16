## Spec 004 — Identity: 2FA TOTP obligatorio para Admin y privacidad RGPD

Closes specs/004-identity-2fa-rgpd · Cambio OpenSpec: `openspec/changes/identity-2fa-rgpd/` (proposal, deltas, design, tasks, verificación, auditoría y triage).

### Resumen
- **2FA TOTP** (RFC 6238): enrolamiento self-service con QR (`qrcode` MIT), secreto cifrado en reposo (AES-256-GCM + HKDF con subclaves), códigos de recuperación de un solo uso, login en dos pasos con challenge opaco (5 min, un solo uso) y gate `403 TwoFactorRequired` para TenantAdmin (matriz de exenciones S-01 sin deadlock).
- **RGPD**: `GET /me/export` (JSON auto-contenido) y `DELETE /me` (anonimización transaccional preservando auditoría, invariante de último admin) + retención configurable con job de fondo (backfill conservador incluido).
- **Web**: design system propio (D10: tokens + componentes, AA verificada por test), `/settings/security`, challenge de login, `/settings/privacy` con borrado en dos pasos. **Móvil**: challenge de login con tema equivalente (contraste AA 4,77:1).

### Checklist (AGENTS §10)
- [x] Tests dual-BD (Postgres 16 + SQL Server 2022 reales): Api 55/55, Infrastructure 16/16 por motor
- [x] Swagger actualizado (`fixtures` deterministas + `check:api-client` web y móvil)
- [x] i18n ES/EN con paridad (backend `AuthTexts`, web `twoFactor.*`/`privacy.*`, móvil `twoFactorChallenge.*`)
- [x] License-check: sin dependencias nuevas de backend; `qrcode@1.5.4` MIT en `THIRD-PARTY-NOTICES.md`
- [x] Audit log en toda mutación nueva (sin secretos ni PII en diffs, truncación JSON-safe)

### Verificación y seguridad
- Backend **908/908 offline** · Web **416/416** · Móvil **120/120** · `dotnet format` limpio
- Verificación spec↔código: **9/9 requirements, 42/42 escenarios** (`verification-report.md`)
- Auditoría OWASP (AUD-01): **0 críticos · 7 avisos corregidos · 18 sugerencias en backlog** (`security-audit-report.md` + `security-triage.md`, con re-check de los 7 fixes)
- Gate de CI de IDs OWASP (`owasp-id-gate`): IDs contrastados contra fuentes oficiales vendidas en `scripts/data/`

### Pendiente registrado (nunca como PASS)
`PENDING_DYNAMIC_TEST`: DAST de endpoints nuevos, timing real del login, rate-limits multi-instancia (deuda F-03 heredada: no escalar horizontal sin limiter compartido), teclado TOTP real en dispositivo, CIS de motores, validación de `Identity:TwoFactor:EncryptionKey` en despliegue real.
