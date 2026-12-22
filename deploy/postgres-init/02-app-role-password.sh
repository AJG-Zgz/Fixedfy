#!/bin/bash
# Bootstrap del secreto del rol de aplicación (DB-003, spec 017): el rol `fixedfy_app` se crea SIN
# password literal en 01-roles.sql y ESTE script le asigna la contraseña desde el entorno en la
# inicialización del contenedor (los scripts de /docker-entrypoint-initdb.d corren en orden
# alfabético: 01 crea el rol, 02 le asigna el secreto). El compose inyecta APPPG_PASSWORD
# (obligatoria, fail-fast ${APPPG_PASSWORD:?…}); NINGÚN valor por defecto ni secreto versionado.
# Uso de psql con variable + :'app_password' (comilla segura): evita interpolación de shell en el
# SQL y acepta passwords con caracteres especiales sin romper el literal.
set -u

if [ -z "${APPPG_PASSWORD:-}" ]; then
    echo "ERROR (02-app-role-password.sh): APPPG_PASSWORD es obligatoria (fail-fast DB-003)." >&2
    exit 1
fi

psql -v ON_ERROR_STOP=1 \
     --username "${POSTGRES_USER:-fixedfy}" \
     --dbname "${POSTGRES_DB:-fixedfy}" \
     -v app_password="$APPPG_PASSWORD" <<'SQL'
ALTER ROLE fixedfy_app LOGIN PASSWORD :'app_password';
SQL
