# Informe de verificación — identity-2fa-rgpd (spec 004)

> **T11 / TEST-01 — openspec-verify-change** · Ejecutado por el orquestador el 2026-12-15.
> Método: mapeo de los 3 deltas (9 requirements ADDED/MODIFIED, ~42 escenarios) contra la evidencia de tests registrada en los informes de implementación (T1–T10, sesiones verificadas por el orquestador), con referencia a ficheros de test reales.
> **Base de evidencia**: backend offline **896/896** (Domain 22 · Domain.Identity 165 · Application 7 · Application.Identity 201 · Infrastructure 255 · Api.Tests 246) · **dual-BD REAL con contenedores** (Postgres 16 + SQL Server 2022): Api.Tests **53/53 por motor** (37 heredados de 003 + 16 nuevos) · Infrastructure **16/16 por motor** · guardián H1 **10/10** · web **416/416** (28 suites, lint 0, cobertura 92.7–100%) · móvil **110/110** · `dotnet format` limpio en backend · `qrcode@1.5.4` MIT en THIRD-PARTY-NOTICES.

## 1. Scorecard

| Dimensión | Estado |
|---|---|
| **Completitud** | 13/16 tareas (las 3 restantes son el cierre planificado: TEST-01 = este informe, AUD-01, ARCH-02). **Sin tareas de implementación incompletas.** |
| **Correctitud** | **9/9 requirements ADDED/MODIFIED con implementación y tests** (2 user-auth · 4 two-factor · 3 privacy). Escenarios: **42/42 mapeados** a suites en verde o a decisiones de dominio probadas. |
| **Coherencia** | Decisiones D1–D10 seguidas (evidencia por tarea); patrones de repo respetados (format/lint limpios en los 3 loteos). |

## 2. Mapping requirement → evidencia

### identity/user-auth (MODIFIED + ADDED)
| Requirement | Escenarios | Evidencia |
|---|---|---|
| Login con credenciales (MODIFIED) | Login sin 2FA mantiene contrato; login 2FA emite desafío sin tokens (`TwoFactorChallengeIssued`, nunca `LoginFailed`); errores de credenciales intactos | `LoginTwoFactorChallengeTests` (Application) · `TwoFactorAuditingBehaviorTests` (H-05) · regresión 002 en `Api.Tests` (204) · web `login-page`/`auth-store` tests · móvil `two-factor-flow` |
| Verificación del segundo factor (ADDED) | Verificación exitosa; fallo controlado + lockout a los 5; desafío inválido **401 idéntico** (usado/expirado/ajeno); recovery **un solo uso** (S-05: doble verify → exactamente 1 sesión); fuerza bruta (429+Retry-After; partición IP+hash con challenge inválido + techo IP, S-08); contador a prueba de carreras (H-06, reintento único); estado vigente re-validado (S-11) | `TwoFactorEndpointsTests` · `TwoFactorConcurrencyNegativeTests` (H-06/S-05) · `TwoFactorNegativeDualDatabaseTests` (**ambos motores**) · `TwoFactorTestSupport`/`TestTotp` (RFC 6238) · web `two-factor-challenge` (10 tests) · móvil (exclusión del refresh a nivel cliente y flujo) |

### identity/two-factor (ADDED ×4)
| Requirement | Escenarios | Evidencia |
|---|---|---|
| Enrolamiento y activación TOTP | Setup exitoso (secret+otpauth una vez); activación con 10 códigos; errores (`AlreadyEnabled`/`NotPending`/`CodeInvalid`); secreto cifrado en reposo (AES-GCM nonce/tag, HKDF subclaves, fail-fast de clave) | `TwoFactorSetupCommandTests` · `TwoFactorEndpointsTests` · `AesGcmSecretProtectorTests` + `HkdfKeyDeriverTests` (KAT RFC 5869) + `Rfc6238TotpVerifierTests` (vectores RFC 6238 §B) + `Identity004CompositionTests` (fail-fast) · web `two-factor-setup` (QR stub, secreto solo en memoria) |
| Códigos de recuperación y desactivación | Regeneración (bloque sustituido); desactivación permitida no-admin (204); `TwoFactorMandatory` para admin (409); credenciales incorrectas sin desactivar | `RegenerateRecoveryCodesTests` · `DisableTwoFactorTests` · `TwoFactorEndpointsTests` · web `two-factor-setup` (modales paso 1/2, 409 explicado) |
| 2FA obligatorio para TenantAdmin (gate) | Admin sin 2FA bloqueado (`/users` incl.); matriz de exenciones S-01 completa (change-password exenta de AMBOS — **anti-deadlock probado**; export/delete solo 2FA → `403 PasswordChangeRequired` con password pendiente); resolución por BD (re-bloqueo al desactivar, sin caché); 2FA opcional no-admin; flag de configuración (false ⇒ nunca true); autorización revocada con token vivo | `TwoFactorGateTests` (Api, 9) · `TwoFactorGateSnapshotTests` (Application, flag) · web `two-factor-gate` (6) + `auth-middleware` tests (matriz dual) · `Identity004CompositionTests` |
| Auditoría y privacidad de la 2FA | Sin secretos/códigos/tokens en logs ni diffs (acciones `TwoFactor*`, `RecoveryCode*`, `TwoFactorChallengeIssued`, `AccountExported/Deleted`, `RetentionAnonymized`); mensajes ES/EN | `TwoFactorAuditingBehaviorTests` · `AuthTextsResourceParityTests` (+8 claves) · paridad web (`i18n-parity.test`) y móvil (`i18n.test`) |

### identity/privacy (ADDED ×3)
| Requirement | Escenarios | Evidencia |
|---|---|---|
| Exportación de datos personales | Export exitoso (Content-Disposition); **auto-contención** (sin datos de terceros ni secretos); rate-limit 5/h + auditoría sin contenido; ip/ua NULL en históricos (S-02) | `ExportMyDataTests` · `EfAuditLogReaderTests` · web `privacy-download`/`privacy-page` (blob, cabecera saneada como entrada no confiable, fallback) |
| Supresión de la cuenta | Supresión exitosa transaccional (placeholder, 2FA limpio, sesiones revocadas); **422 LastActiveAdmin** (H-17, admin de control); 0 memberships y multi-membership; no autentica tras borrar; auditoría intacta con GUID **sin email en claro en diffs (S-12 PASS, sin scrub)**; self-service estricto (UserId solo del token) | `DeleteMyAccountTests` (rollback H3 forzado) · `RetentionAndPrivacyNegativeTests` (S-12 scan completo) · `TwoFactorNegativeDualDatabaseTests` (DELETE transaccional + H-17 en ambos motores) · web `privacy-page` (204→logout→pantalla eliminada; 401/400/422/429 por campo) |
| Retención configurable | Anonimización por retención (mismo flujo, auditoría de sistema sin PII, H-14); umbral estricto (89 d NO); idempotencia; carrera con reactivación descartada (S-03, offline con decorador y **en ambos motores**); flag `Enabled=false` NoOp; backfill S-04 ejecutado real; config inválida fail-fast | `RetentionTickTests` · `RetentionCandidateStoreTests` · `RetentionAnonymizationJobRunnerTests` · `ReactivationRaceStore` · dual-BD (elegible/-89d/NoOp/S-03 real) · `TwoFactorRetentionDualDatabaseTests` (backfill ×2 motores) · `RetentionOptions` validación |

## 3. Issues

### CRÍTICOS (bloquean el archivo — son el cierre planificado, no huecos de implementación)
1. **AUD-01 no ejecutada**: auditoría OWASP del coordinador (backend/web/móvil/BD) con hallazgos triados. → Acción: T12.
2. **ARCH-02 no ejecutada**: archivo del cambio tras T12. → Acción: T13.
3. **Confirmación formal en CI remoto pendiente** (`NOT_VERIFIED_IN_REMOTE_CI`): la batería dual-BD (53/53 + 16/16) y el gate `owasp-id-gate` se ejecutaron con contenedores/Docker en la máquina de desarrollo, pero el job `backend-integration-dual-db` y el paso CI-01 deben quedar verdes en el PR/CI de GitHub Actions. → Acción: apertura de PR (push pendiente).

### WARNINGS (deuda registrada, no bloqueante del código)
1. **`PENDING_DYNAMIC_TEST` acumulados** (del triage de 003 y de los implementadores de 004; nunca cuentan como PASS): timing side-channels del login/verify; efectividad de rate-limits multi-instancia (Redis, F-03/BK-02 heredados, incl. techo IP S-08); DAST de `auth/2fa/verify`, `me/2fa/*`, `me/export`, `DELETE /me`; render real en dispositivo del teclado `oneTimeCode` y contraste en tema oscuro (MASVS); CIS de motores (NOT_VERIFIABLE desde repo); validación de `Identity:TwoFactor:EncryptionKey` en despliegue real.
2. **Gate numérico de cobertura backend ausente** (coverlet pendiente de añadir, declarado en plan §9): backend estimado por mapeo de ramas (~95% del código nuevo); web y móvil con cobertura real medida y umbrales en verde (92.7% / sin umbral numérico). → Mejora en CI.
3. **Hallazgo de dominio documentado**: `Organization.ApplyMemberChanges` es más estricto que «último admin» (rechaza desactivar también al único miembro activo de una org sin otro admin) — comportamiento probado, no modificado; a validar por AUD-01 que no sea fricción no deseada.
4. **Observación para AUD-01**: `User.Deactivate()` sin llamador en `src/` — los candidatos de retención solo surgen de estado sembrado; los tests lo documentan.

### SUGERENCIAS
1. `ProblemDetails.code` del fixture móvil mantiene descripción corta propia (cosmético, sin impacto de tipos) — alinear en pasada de docs si se quiere espejo bit-a-bit.
2. UX del borrado de cuenta sin lectura de estado 2FA (MVP): el campo de código es opcional guiado por el 400 del backend — deliberado y documentado; AUD-01 puede revisar la fricción.
3. Deuda cosmética de densidad tipográfica legacy en `.user-action` (WEB-00) — la migración completa llega con el design system de 011.

## 4. Coherencia de diseño (D1–D10)
- **D1–D7 (gates, challenge, anonimización, retención, criptografía, precedencia)**: implementadas y probadas tal como quedaron tras ARCH-01/SEC-01 (H-01…H-18 y S-01…S-13 incorporados inline; registros de hallazgos en design.md).
- **D8 (flag dev)**: `appsettings.Development.json` con `EnforceForTenantAdmin=false` + clave SOLO-DEV con `_Nota`; README/deploy documentados; `ValidateOnStart` verificado (Production no levanta sin env).
- **D9 (sin deps backend; `qrcode` MIT)**: confirmado — BCL pura; `qrcode` en chunk lazy, declarada en plan §9 y THIRD-PARTY-NOTICES.
- **D10 (design system propio)**: tokens+componentes (AA calculado por test), adoptados por WEB-01/02 y tema móvil equivalente; consolidación anotada en roadmap 011.

## 5. Valoración final
- **Sin issues críticos de implementación** — los 3 críticos listados son las tareas de cierre planificadas (AUD-01, ARCH-02) y la confirmación de CI remoto (push/PR).
- 2 warnings de deuda documentada (pruebas dinámicas + coverlet) y 3 sugerencias menores.
- **El archivo (T13) queda bloqueado** hasta AUD-01 y la verificación de CI remoto, conforme al protocolo (AGENTS §14-§16, baseline §7: lo dinámico queda registrado, nunca como PASS).
