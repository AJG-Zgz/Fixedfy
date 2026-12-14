# Fuentes oficiales vendidas (vendorizadas) para el gate de IDs OWASP

Este directorio contiene **copias deterministas** de los artefactos oficiales de OWASP
contra los que `scripts/asvs-id-gate.mjs` valida la **existencia** de los IDs citados en
`openspec/**/asvs-id-mapping.md` y en `openspec/**/design.md` / `spec.md`.

Reglas (baseline §2, tarea CI-01/T14 de `identity-2fa-rgpd`, spec 004):

- Nunca citar IDs de memoria: todo ID `CONFIRMADO` debe existir aquí.
- Prohibido reutilizar numeración de ASVS 4.x.
- El gate NO declara cumplimiento ASVS/MASVS: solo existencia del ID en el estándar.
- Las copias son intencionalmente estáticas (vendidas): CI no descarga nada en runtime,
  así que el gate es reproducible y no depende de la red ni de cambios upstream.

## 1. ASVS 5.0.0 — `asvs/OWASP_Application_Security_Verification_Standard_5.0.0_en.csv`

- Repositorio oficial: `OWASP/ASVS` (https://github.com/OWASP/ASVS)
- Tag: `v5.0.0_release`
- Commit del tag: `5cf9b032440be53ce345ab3c130fda46ba1ce7a2`
- Ruta en el repo: `5.0/docs_en/OWASP_Application_Security_Verification_Standard_5.0.0_en.csv`
- Blob git del fichero: `184cf3b04a8fe1809dbed8b6e73be7a6fbaf8689` (105.100 bytes)
- URL de descarga exacta usada:
  `https://raw.githubusercontent.com/OWASP/ASVS/v5.0.0_release/5.0/docs_en/OWASP_Application_Security_Verification_Standard_5.0.0_en.csv`
- Fecha de captura: 2026-12-14
- Licencia: CC BY-SA 4.0 (ver `LICENSE.md` del repo upstream; la copia conserva el contenido íntegro).
- Formato: CSV con columnas `chapter_id, chapter_name, section_id, section_name, req_id, req_description, L`.
  345 requisitos (requisito mínimo de integridad exigido por el gate: ≥300 filas).

## 2. MASVS v2 — `masvs/controls/MASVS-*.md`

- Repositorio oficial: `OWASP/masvs` (https://github.com/OWASP/masvs)
- Tag: `v2.1.0` (última versión de MASVS v2; en v2 los controles son `MASVS-<CATEGORÍA>-<n>`,
  no hay numeración de requisitos v1 tipo `MASVS-X.x.y`)
- Commit del tag: `8e133d09f4140518ed04cc254b18be9ff4990ffc`
- Ruta en el repo: `controls/` (23 ficheros `MASVS-*.md`, copiados íntegros)
- URL de descarga exacta usada:
  `https://github.com/OWASP/masvs/archive/refs/tags/v2.1.0.tar.gz`
- Fecha de captura: 2026-12-14
- Licencia: CC BY-SA 4.0.
- Categorías válidas (derivadas de los ficheros): `MASVS-STORAGE`, `MASVS-CRYPTO`,
  `MASVS-AUTH`, `MASVS-NETWORK`, `MASVS-PLATFORM`, `MASVS-CODE`, `MASVS-RESILIENCE`, `MASVS-PRIVACY`.

## 3. MASWE — `maswe/weaknesses/**/MASWE-*.md`

- Repositorio oficial: `OWASP/maswe` (https://github.com/OWASP/maswe) — repo propio del
  listado de debilidades (el estándar se publica en mas.owasp.org/MASWE a partir de él).
- Commit: `16bf1375ebbfc9bcacb9d8751e8c8870ab7ec720` (estado de `main` al capturar,
  2026-12-08T08:54:47Z, commit firmado)
- Ruta en el repo: `weaknesses/MASVS-*/MASWE-*.md` (copiados íntegros)
- URL de descarga exacta usada:
  `https://github.com/OWASP/maswe/archive/16bf1375ebbfc9bcacb9d8751e8c8870ab7ec720.tar.gz`
- Fecha de captura: 2026-12-14
- Licencia: CC BY-SA 4.0.
- Formato: cada fichero incluye frontmatter con `id: MASWE-XXXX`, `requirement:`, y mappings
  `masvs-v2: [MASVS-XXX-N]` — el gate solo usa el ID del nombre de fichero (determinista).

## Procedimiento de actualización

Si se necesita renovar una fuente (nueva versión de ASVS/MASVS/MASWE):

1. Descargar del tag/commit exacto (no de `main`/`latest`) con las URLs de arriba.
2. Reemplazar los ficheros aquí y actualizar este README (tag/commit + fecha).
3. Re-contrastar TODO ID `CONFIRMADO` de los mappings contra la nueva fuente y actualizar
   el campo «versión/commit de la fuente» del mapping correspondiente.
4. Ejecutar `node scripts/asvs-id-gate.mjs` y `node scripts/asvs-id-gate.mjs --negative-test`.
