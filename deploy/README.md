# deploy/

Despliegue local y de contenedores de Fixedfy.

Contenido previsto (spec 001 §5/§9 del plan, tareas T6.x):

```
deploy/
  docker-compose.yml         # dev: api + postgres + mailhog (P5: SQL Server solo en CI)
  Dockerfile.api
```

- TLS con certificado de desarrollo; secretos solo por env (ver `AGENTS.md` §3).
- Decisiones pendientes de la change: D6 (dónde se sirve la CSP del bundle web).
- Producción: imagen Docker + guía (spec 015 release-hardening).
