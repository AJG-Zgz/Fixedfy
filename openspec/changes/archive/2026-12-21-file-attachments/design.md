# Design: file-attachments (spec 008)

> Espeja `specs/008-file-attachments/spec.md` y `plan.md`. Riesgo proporcional: manejo de ficheros (superficie clásica de ataque) con patrones ya probados en 006/007.

## 1. Componentes y capas

```
Fixedfy.Domain.Ticketing
  VOs: AttachmentId, StorageKey, AttachmentFileName (saneado), StoredContentType (allowlist)
  Attachment (hija, solo vía raíz) · Incident.AddAttachment (guard D2) · IncidentAttachmentAdded
Fixedfy.Application.Ticketing
  UploadIncidentAttachment: incidente tenant-scoped → D2 → cuota (IQuotaGuard) → allowlist+magic bytes
    → IFileStorage.SaveAsync → hija vía raíz → persistir → auditoría sin contenido
  DownloadAttachmentQuery: attachment→incidente por StorageKey tenant-scoped (+Incident:View)
  GetIncidentQuery: +attachments (metadatos)
  FileContentValidator (puro): allowlist D3 + magic bytes fail-closed
Fixedfy.Infrastructure
  AttachmentConfiguration (tabla Attachments, hijo por campo privado, patrón comentarios)
  Lookup por StorageKey tenant-scoped · LocalFileStorage ya operativo (001/006)
  Migración AddAttachments (Designer neutro — lección 007)
Fixedfy.Api
  POST /{id}/attachments (multipart) · GET /attachments/{key} (cabeceras seguras) · detalle extendido
  AttachmentTexts ES/EN · TenancyProblemWriter 409/413/415/403 · guardián swagger + fixture
frontend-web features/incidents · mobile features/ticketing + pantallas
```

## 2. Contrato y flujos

- Subida: multipart 1 fichero → Api capta stream + filename del part → validador FluentValidation (forma) → handler (orden: 404 → 403 permiso → 409 D2 → 403 cuota → 413/415 validación → save) → 201+Location. La longitud se capta por Content-Length antes de buffer (10 MB).
- Descarga: por StorageKey opaco → lookup tenant-scoped → permiso `Incident:View` sobre el incidente propietario → stream con `Content-Type` validado, `Content-Disposition: attachment; filename="saneado"` (inline solo png/jpeg/gif/webp), `X-Content-Type-Options: nosniff`, `Content-Security-Policy: sandbox`.
- Auditoría: `IncidentAttachmentAdded` con diff `{attachment-id, file-name, size-bytes}` — jamás el contenido; descarga como lectura (consistente con 007: lecturas sin auditoría — documentado).

## 3. Límites de confianza y aislamiento

- Tenant de `ITenantContext` en todas las operaciones; descarga cross-tenant → 404 uniforme (sin oráculo entre «no existe», «ajeno» e «invisible»).
- Filename: saneado en Application (trim, ≤255, sin separadores/control) — el original se descarta; display usa el saneado.
- StorageKey: opaco del proveedor, nunca derivado del filename; nunca ruta física en API (puerto).
- La UI solo condiciona render; el backend autoriza (lección 007).

## 4. Persistencia

`Attachments`: OrganizationId (convención tenant), IncidentId, StorageKey, FileName ≤255, ContentType, SizeBytes (long), UploadedBy, CreatedAt; índices `(OrganizationId, IncidentId, CreatedAt)` + convención. Sin FK (patrón). Hija por campo privado `_attachments` de la raíz (patrón `_comments` de 007, incl. hidratación acotada y estampado de sombras en SaveChanges).

## 5. Threat modeling proporcional

| Amenaza | Control | Evidencia |
|---|---|---|
| MIME mentiroso (exe como pdf) | Magic bytes fail-closed + allowlist D3 | Unit + integración |
| Path traversal | Claves opacas; filename saneado sin separadores; nunca ruta física en respuestas | Unit + scan de respuestas |
| Descarga no autorizada / cross-tenant | Lookup por incidente + permiso + 404 uniforme | Tests de aislamiento dual |
| XSS vía fichero servido | `nosniff` + `CSP: sandbox` + attachment salvo imágenes validadas | Tests de cabeceras |
| Agotamiento de cuota/storage | Límite 10 MB + `IQuotaGuard.AllowAddAttachment` | Unit + 403 probado |
| Difusión de contenido en logs/auditoría | Diff sin contenido; sin PII ni bytes en logs | Test de diff |

ASVS 5.0.0 L2 (validación de ficheros, autorización, cabeceras). IDs contrastados en la auditoría de puerta de Fase 2.

## 6. Decisiones

- D1–D9 aprobadas por el usuario (2026-12-21): permisos reusados (`Incident:Comment`/`Incident:View`), D2 bloqueo en Closed, allowlist+magic bytes 10 MB, tabla `Attachments` con claves opacas, cabeceras seguras, cuota §6, borrado/antivirus v1.1, multipart 1 fichero, evento D9.
- Orden de errores de subida: 404 → 403 → 409 → 403 cuota → 413/415 (determinista, sin oráculo).
- Descarga sin auditoría de lectura (consistente con 007) — documentado.

## 7. Estrategia de pruebas

Domain ≥80% (hija vía raíz, D2, VOs, evento) · Application (magic bytes con ficheros reales pdf/png vs exe/html, cuota, guard) · Api dual-BD (US-1…US-3, aislamiento descarga, cabeceras, roundtrip LocalFileStorage real con raíz temporal) · seguridad negativa (MIME mentiroso, `../`, claves ajenas) · web ≥70% · móvil Jest · PENDING_DYNAMIC_TEST en dispositivo declarado.
