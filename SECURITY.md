# SECURITY.md — Política de reportes de seguridad de Fixedfy

## Cómo reportar una vulnerabilidad

- Email: **security@fixedfy.test** (reemplazar por el dominio real antes del primer despliegue público).
- No abrir issues públicos para vulnerabilidades activas; usar el canal privado.
- Idealmente cifra el reporte (publicaremos clave PGP cuando exista).

## Qué esperar

- **Acorde**: confirmación en ≤ 72 h.
- **Corrección**: objetivo ≤ 30 días según severidad (CRÍTICO con explotación plausible: antes).
- Reconocimiento público opcional si el reportero lo desea.

## Alcance y políticas

- Baseline: `.opencode/security/OWASP-SECURITY-BASELINE.md` (ASVS 5.0.0 L2, MAS-L2 + P, CIS del motor).
- Aislamiento multi-tenant, autorización a nivel de recurso y protección de PII son requisitos transversales de máxima prioridad.
- No se consideran vulnerabilidades: hallazgos solo estáticos sin escenario explotable, ataques que requieran credenciales legítimas del propio tenant, o dependencias ya mitigadas en la última versión.

## Retención y datos (RGPD/LOPDGDD)

- Datos personales mínimos, cifrado en tránsito (TLS) y retención configurable (ver spec de RGPD).
- Endpoints de derechos: `GET /api/v1/me/export`, `DELETE /api/v1/me` (llegan con Identity & Tenancy, spec 003+).

> Este fichero se creó como parte de la tarea 1.4 de la change `bootstrap-monorepo-platform` (puerta README §11 / AGENTS §3).
