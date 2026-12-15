# Mapeo de IDs OWASP — identity-2fa-rgpd (spec 004)

> Objetivo del gate de CI (`CI-01`): todo ID de este fichero SHALL existir en el estándar citado.
> Fuente oficial: CSV de requisitos de ASVS 5.0.0 (repo `OWASP/ASVS`, tag `5.0.0`) y esquemas publicados de MASVS v2 / MASWE.
> Regla de la baseline §2: nunca citar IDs no contrastados; prohibido reutilizar IDs de ASVS 4.x.
> Estado por control: `PENDIENTE` (el gate de CI falla mientras existan PENDIENTE) → `CONFIRMADO` (ID verificado contra el CSV/esquema oficial; CI valida que el ID existe).

## Fuentes contrastadas (vendidas en `scripts/data/`)

- ASVS 5.0.0: CSV `OWASP_Application_Security_Verification_Standard_5.0.0_en.csv` @ repo `OWASP/ASVS` tag `v5.0.0_release` (commit `5cf9b032440be53ce345ab3c130fda46ba1ce7a2`, blob del CSV `184cf3b0…`, capturado 2026-12-14). Numeración real de 5.0.0: V6=Authentication, V7=Session Management, V8=Authorization, V11=Cryptography, V14=Data Protection (verificado por `Group-Object chapter_id` sobre el CSV, no de memoria).
- MASVS v2: controles de repo `OWASP/masvs` tag `v2.1.0` (commit `8e133d09f4140518ed04cc254b18be9ff4990ffc`, capturado 2026-12-14). Formato real: `MASVS-<CATEGORÍA>-<n>`, 24 controles en 8 categorías.
- MASWE: listado de repo `OWASP/maswe` commit `16bf1375ebbfc9bcacb9d8751e8c8870ab7ec720` (estado de `main` al 2026-12-08, capturado 2026-12-14).

## Backend / API / Persistencia (ASVS 5.0.0)

| # | Control | ID ASVS 5.0.0 | Nombre oficial del requisito (según CSV) | Estado |
|---|---|---|---|---|
| 1 | Segundo factor TOTP (RFC 6238, secreto ≥160 bits, ventana ±1 documentada) | V6.3.3, V6.5.1, V6.5.3, V6.5.5 | V6.3.3 (L2): "Verify that either a multi-factor authentication mechanism or a combination of single-factor authentication mechanisms, must be used…"; V6.5.1/3/5 (L2): "General Multi-factor authentication requirements" (TOTP de un solo uso, semilla CSPRNG, vida útil definida — máx. 30 s para TOTP). **S-10 (excepción consciente, aprobada por el usuario 2026-12-12)**: NO se rechaza el reuso de un código dentro de la ventana ±1 (sin registro de último timestep); mitigaciones: rotación de 30 s, rate-limit 10/15min, lockout del challenge a 5 fallos. Ver `design.md` §D5 y triage BE-A-02. | CONFIRMADO |
| 2 | Almacenamiento del secreto de autenticación en reposo (AES-256-GCM, clave externa, sin default) | V11.3.2, V11.3.3, V11.1.1 | V11.3.2 (L1): "Verify that only approved ciphers and modes such as AES with GCM are used."; V11.3.3 (L2): "Verify that encrypted data is protected against unauthorized modification preferably by using an approved authenticated encryption method…"; V11.1.1 (L2): "Cryptographic Inventory and Documentation" (política y ciclo de vida de claves, NIST SP 800-57) | CONFIRMADO |
| 3 | Parámetros de cifrado en reposo (nonce 12 B por operación, tag 16 B, cifra no determinista) | V11.3.4, V11.3.2 | V11.3.4 (L3): "Verify that nonces, initialization vectors, and other single-use numbers are not used for more than one encryption key and data-element pair."; V11.3.2 (L1): "Encryption Algorithms" | CONFIRMADO |
| 4 | Anti-fuerza bruta / anti-automatización (rate-limits por endpoint, lock del challenge a 5 fallos, techo por IP) | V6.6.3, V2.4.1, V6.3.1 | V6.6.3 (L2): "Out-of-Band authentication mechanisms" — "Verify that a code based out-of-band authentication mechanism is protected against brute force attacks by using rate limiting."; V2.4.1 (L2): "Anti-automation" — "Verify that anti-automation controls are in place…"; V6.3.1 (L1): "General Authentication Security" | CONFIRMADO |
| 5 | Gestión de sesión / token de un solo uso (challenge opaco, 5 min, máx. 1 activo, ≥128 bits, `401` uniforme) | V7.2.3, V7.2.2, V7.1.2 | V7.2.3 (L1): "Verify that if reference tokens are used to represent user sessions, they are unique and generated using a CSPRNG and possess at least 128 bits of entropy."; V7.2.2 (L1): "Fundamental Session Management Security" (tokens de referencia generados dinámicamente); V7.1.2 (L2): "Session Management Documentation" (límite de sesiones concurrentes) | CONFIRMADO |
| 6 | Privacidad de datos (export auto-contenido, supresión/anonimización transaccional, retención configurable) | V14.2.7, V14.1.1, V14.2.4 | V14.2.7 (L3): "General Data Protection" — "Verify that sensitive information is subject to data retention classification, ensuring that outdated or unnecessary data is deleted automatically…"; V14.1.1/14.2.4 (L2): clasificación y protección por nivel (RGPD); la exportación RGPD no tiene requisito directo en ASVS 5.0.0 — se cubre por retención/supresión | CONFIRMADO |

## Mobile (MASVS v2, perfil L2 + P; MASWE)

| # | Control | Categoría MASVS | ID MASWE (si aplica) | Estado |
|---|---|---|---|---|
| 7 | Challenge de login en memoria (token de challenge y tokens de sesión no persistidos fuera del flujo; sin SecureStore fuera de `session-store`) | MASVS-AUTH-1, MASVS-STORAGE-1, MASVS-STORAGE-2, MASVS-PRIVACY-1 | MASWE-0024 | CONFIRMADO |

> Contraste móvil (MASVS v2.1.0): MASVS-AUTH-1 "The app uses secure authentication and authorization protocols and follows the relevant best practices."; MASVS-STORAGE-1 "The app securely stores sensitive data."; MASVS-STORAGE-2 "The app prevents leakage of sensitive data."; MASVS-PRIVACY-1 "The app minimizes access to sensitive data and resources."
> Contraste MASWE (commit `16bf1375…`): MASWE-0024 "Sensitive Data Accessible After Session Termination" — incluye limpiar tokens de sesión, estado en memoria y contenido en pantalla al terminar sesión (justificación del vínculo con «tokens en memoria / no persistencia»). No existe en el listado oficial un MASWE específico de «secreto de sesión solo en memoria mientras la sesión está activa»; MASWE-0024 es la debilidad verificable más cercana y se contrasta con el fichero vendido `scripts/data/maswe/weaknesses/MASVS-AUTH/MASWE-0024.md`.

## Notas

- CIS Benchmark del motor real (SQL Server/PostgreSQL): **NOT_VERIFIABLE** desde el repo; requiere auditoría de despliegue (no pasa por este gate).
- El gate de CI no declara cumplimiento: solo valida la **existencia** de los IDs en el estándar. La conformidad la evalúa AUD-01 con evidencia, y lo dinámico queda en `PENDING_DYNAMIC_TEST`.
- Procedimiento de confirmación: rellenar `ID` + `Nombre oficial` desde el CSV/esquema oficial, cambiar estado a `CONFIRMADO`, y dejar que el paso de CI verifique. La versión/commit del CSV o esquema usado se registra en la sección «Fuentes contrastadas».
