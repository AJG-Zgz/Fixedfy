-- Postgres del stack dev (spec 001 6.1; hardening BE-06 auditoría 10.2 — CIS mínimo privilegio).
-- El usuario del IMAGE (fixedfy) sigue siendo owner/superuser SOLO para comodidad dev local
-- (appsettings.Development). La API del contenedor conecta como rol limitado:
CREATE ROLE fixedfy_app LOGIN PASSWORD 'fixedfy-dev-app';
GRANT CONNECT ON DATABASE fixedfy TO fixedfy_app;
GRANT USAGE ON SCHEMA public TO fixedfy_app;
-- Escribirá cuando existan tablas (spec 003+); dueña del schema sigue siendo fixedfy (migraciones).
ALTER DEFAULT PRIVILEGES FOR ROLE fixedfy IN SCHEMA public
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO fixedfy_app;
ALTER DEFAULT PRIVILEGES FOR ROLE fixedfy IN SCHEMA public
    GRANT USAGE, SELECT ON SEQUENCES TO fixedfy_app;
