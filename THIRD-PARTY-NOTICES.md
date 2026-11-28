# Terceros — NOTICES de Fixedfy

Lista maestra de dependencias del producto y sus licencias SPDX (AGENTS.md §9).
Se actualiza en cada PR que añada dependencias; CI license-check es la puerta real.

## Backend .NET (previstas en spec 001 §9; versiones exactas al congelar lockfiles)

| Paquete | Licencia |
|---|---|
| Microsoft.EntityFrameworkCore (+ Providers SqlServer, Npgsql, Design) | MIT |
| MediatR | Apache-2.0 |
| FluentValidation (+ DependencyInjectionExtensions) | Apache-2.0 |
| Serilog (+ AspNetCore, Sinks.Console) | Apache-2.0 |
| Swashbuckle.AspNetCore | MIT |
| xUnit | Apache-2.0 |
| FluentAssertions (fijar 7.x; v8+ requiere aprobación OSS) | Apache-2.0 |
| Testcontainers (+ .Postgres, .MsSql) | MIT |

## Web / Móvil (previstas)

| Paquete | Licencia |
|---|---|
| React, Vite, TypeScript, React Router, React Query, Zustand, i18next, zod, react-hook-form | MIT |
| openapi-typescript, openapi-fetch | MIT |
| Vitest, @testing-library/react | MIT |
| Expo SDK, expo-router, expo-localization | MIT |

## Herramientas (fuera del license-check de producto — decisión P6)

| Herramienta | Nota |
|---|---|
| Docker Desktop | Licencia comercial para uso corporativo grande; aceptada como tooling local. Alternativa OSS: Podman (Apache-2.0). |
| Ollama | MIT (tooling local de desarrollo) |
| Git for Windows | GPL-2.0 (tooling) |

> Los paquetes NuGet/npm instalados de forma transitiva los verifica CI (dotnet-project-licenses, 
pm license-checker); este fichero cubre attribution donde la licencia lo exija.
