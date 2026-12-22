-- Postgres del stack dev (spec 001 6.1; hardening BE-06 auditoría 10.2 — CIS mínimo privilegio;
-- DB-003/DB-004 spec 017). El usuario del IMAGE (fixedfy) sigue siendo owner/superuser SOLO para
-- comodidad dev local (appsettings.Development). La API del contenedor conecta como rol limitado:
--
-- DB-003: el rol se crea SIN password literal — NINGÚN secreto versionado. El bootstrap asigna el
-- secreto por env: docker-compose.yml pasa APPPG_PASSWORD (obligatoria, fail-fast ${VAR:?}) al
-- contenedor de postgres y 02-app-role-password.sh emite el `ALTER ROLE … PASSWORD` en la
-- inicialización (scripts alfabéticos: 01 crea el rol, 02 le asigna el secreto del operador).
CREATE ROLE fixedfy_app LOGIN;
GRANT CONNECT ON DATABASE fixedfy TO fixedfy_app;
GRANT USAGE ON SCHEMA public TO fixedfy_app;
-- Escribirá cuando existan tablas (spec 003+); dueña del schema sigue siendo fixedfy (migraciones).
ALTER DEFAULT PRIVILEGES FOR ROLE fixedfy IN SCHEMA public
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO fixedfy_app;
ALTER DEFAULT PRIVILEGES FOR ROLE fixedfy IN SCHEMA public
    GRANT USAGE, SELECT ON SEQUENCES TO fixedfy_app;

-- DB-004 (spec 017): append-only de la auditoría. Los DEFAULT PRIVILEGES no pueden excluir una
-- tabla concreta y en el momento del init la tabla aún no existe (la crean las migraciones EF
-- después), así que el revoke se emite CUANDO la tabla nace: un event trigger de base de datos
-- que revoca UPDATE/DELETE al rol de aplicación en cuanto aparece la tabla `AuditLogs`
-- (INSERT/SELECT conservados; el resto de tablas sigue con los privilegios de arriba).
-- Dev-stack únicamente: el SQL Server de CI no lleva este control de rol (el append-only de
-- auditoría real se provisiona con el CIS del motor en staging/production, spec 015).
CREATE OR REPLACE FUNCTION fixedfy_auditlogs_append_only() RETURNS event_trigger
LANGUAGE plpgsql AS $$
BEGIN
    IF EXISTS (
        SELECT 1
        FROM pg_catalog.pg_class AS c
        JOIN pg_catalog.pg_namespace AS n ON n.oid = c.relnamespace
        WHERE n.nspname = 'public'
          AND c.relname = 'AuditLogs'
          AND c.relkind = 'r'
    ) THEN
        REVOKE UPDATE, DELETE ON public."AuditLogs" FROM fixedfy_app;
    END IF;
END;
$$;

CREATE EVENT TRIGGER fixedfy_auditlogs_append_only ON ddl_command_end
    WHEN TAG IN ('CREATE TABLE', 'CREATE TABLE AS', 'SELECT INTO')
    EXECUTE FUNCTION fixedfy_auditlogs_append_only();
