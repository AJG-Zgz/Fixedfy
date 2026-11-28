# backend/

Proyecto .NET 8 de Fixedfy (Clean Architecture / DDD / CQRS).

Estructura prevista (spec 001, decisión P1 — sin tablas hasta sus features):

```
backend/
  Fixedfy.sln
  src/
    Fixedfy.Domain/          # entidades, VO, eventos — sin dependencias
    Fixedfy.Application/     # casos de uso, puertos, MediatR, FluentValidation
    Fixedfy.Infrastructure/  # EF Core dual (Postgres/SqlServer), storage, mail, billing mocks
    Fixedfy.Api/             # controllers finos, health, ProblemDetails, Swagger (solo dev)
  tests/                     # xUnit unit + integración dual-BD (Testcontainers)
```

Reglas: `AGENTS.md` §2-§4. Primeros cambios: tareas T2.x-T5.x de la change `bootstrap-monorepo-platform`.
