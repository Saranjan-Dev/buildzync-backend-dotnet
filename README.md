# buildzync-backend-dotnet

Shared ASP.NET Core modular monolith for BuildZync.

**Target framework:** `net8.0` (team decision — do not retarget to net10 without agreement).

## Developers

| Dev | Ownership |
|---|---|
| Dev1 | EF migrations, identity/OIDC/Admin MFA, Draft→Agreement→ACTIVE |
| Dev2 | Active→Handover feature modules, Admin governance business APIs |

## Dev2 M0 skeletons

- Active Project modules under `Domain` / `Application` / `Contracts` / `Api/Endpoints/ActiveProject`
- Admin governance metadata-only policy + `/v1/admin/*` skeleton routes
- Synthetic ACTIVE fixtures in `Application/TestSupport` (disabled by default; blocked in Production)

## Local commands

```bash
dotnet build BuildZync.sln
dotnet test BuildZync.sln --no-build
```

Do not enable `BuildZync:EnableSyntheticFixtures` in Production.
