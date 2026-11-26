# Feature: seguridad (superadmin base, contraseñas seguras, logs de acceso, auditoría)

Steps 1–4 of the security plan, on branch `seguridad` (from `main` 68fa595). Source of truth for every requirement: `docs/requerimientos-seguridad-accesos.md` (commit a88ba4f). F1 Roles and F3 2FA are out of this feature until the client decides D1/D2 and D5/D7/D8.
Never execute DDL/DML scripts against any Oracle database (dev, wallet or production): scripts are versioned only; applying them is a separate human decision.

## Specs

- **S1** — F6 base (doc §8 "F6 — Perfil Superadmin", RF-F6-1, RF-F6-2, RF-F6-4, RF-F6-5, RF-F6-8, verbatim in the doc). User (verbatim): "la idea es que estos log auditorio esten un un superadmin". Decisions (verbatim): "Solo logs y auditoría"; "Otro superadmin desde la app". Superadmin is a dedicated flag on `AUGE_SISUSUARIO`, never a menu or an F1 role; server-side guard; first superadmin seeded by deployment script.
- **S2** — F2 Contraseñas seguras (doc §4, all RF-F2-*, reglas, RNF and criterios de aceptación, verbatim in the doc). Defaults where the client has not answered: D3 = any character that is not a letter or digit; D4 extras not included.
- **S3** — F4 Logs de acceso (doc §6, all RF-F4-* except RF-F4-4 which waits for F3; RF-F4-9 superadmin-only). D9 default: 12 months retention.
- **S4** — F5 Auditoría y fechas de usuario (doc §7, all RF-F5-*; RF-F5-11 superadmin-only) plus F6 grant/revoke screen (doc §8 RF-F6-3, RF-F6-6, RF-F6-7). D10 default "No disponible"; D11 default: clear the deactivation date on reactivation and keep history in the audit.
- **S5** — Open D14 (superadmin also admin?) default until the client answers: separate profile — the superadmin guard checks only the superadmin flag; being superadmin grants no admin rights and being admin grants no superadmin rights.

## Tasks

| ID | Specs | Task | Route | Commit |
|---|---|---|---|---|
| T1 | S1, S5 | Superadmin flag script + seed script, `ISuperAdminAuthorization` guard next to `UserAdminAuthorization`, flag exposed to the frontend session, contract tests | worker | d10ece6 |
| T1b | S1 | Review advisories (L5): login degrades `esSuperAdmin` to false with a warning log when the flag lookup fails (guard stays fail-closed and still propagates); warning log on ORA-00904; dispose connection when open fails; log unknown SISU_ID shapes | worker | 809ad68 |
| T2 | S2 | Password policy table/script, server-side validator on register/change/admin reset, "Módulo de Seguridad" screen (admin), frontend validation, tests | worker | see L8 |
| T3 | S1, S3 | Access log table/script (insert-only), writes from login ok/fail/logout, superadmin-only query/export screen, tests | worker | pending |
| T4 | S1, S4 | User dates + audit table/scripts, audit writes on user/assignment changes, superadmin-only audit screen, superadmin grant/revoke screen (audited, last-superadmin rule), tests | worker | pending |

High risk (items 1 data/schema, 2 security): each task gets its own commit, an independent verifier and native review.

## Log

- **L1** — User request (verbatim): "dame una estimacion de tiempo real para un desarollador implemtnar esto en el sistema Posibilidad de Creación de roles para agrupar funcionalidades / Soportar temas de contraseñas seguras / Módulo de Segu..." (2026-11-20); "la idea es que estos log auditorio esten un un superadmin"; "como vmoas a implentar lo que te dije que demos hacer como es el plan como lo modificamos ?"; chose "Arrancar ya con pasos 1–4"; "esto que vamos hacer saclo para un rama que se llame seguridad".
- **L2** — Current admin = any user holding menu 204 "Usuarios" of system 1 (`backend/Veolia.Api/Shared/Auth/UserAdminAuthorization.cs:7`). Auth module: `backend/Veolia.Api/Modules/Auth/{Login,Menu,Usuarios,Asignaciones}`; tables `AUGE_SISUSUARIO`, `AUGE_USUASISTEMA`, `AUGE_SISTEMA`, `AUGE_USUAMENU`, `AUGE_MENU`, `AUGE_DEADTOKEN`; DB scripts under `backend/Veolia.Api/Database/`; tests in `backend/Veolia.Api.Tests` (e.g. `AuthAuthorizationContractTests.cs`).
- **L3** — Requirements doc committed as a88ba4f (449 lines, past the ~400-line slice by itself; documentation only).
- **L4** — T1 evidence: writer full backend suite 1172 passed / 5 skipped (real-Oracle) / 0 failed; frontend 892 passed; parent spot check 50/50 (SuperAdmin + AuthAuthorization contract tests); independent verifier: S1 (RF-F6-1, -2, -4) met, S5 met, no blockers; its 13 probes kept as `SuperAdminRepositoryFailClosedTests.cs`. Column `AUGE_SISUSUARIO.SISU_SUPERADMIN NUMBER(1,0) DEFAULT 0 NOT NULL`; login adds `usuario.esSuperAdmin`; frontend `AuthService.isSuperAdmin()`. Scripts not executed against any DB.
- **L5** — Native review of d10ece6 (lineage review-0e84edb2856f8059, lenses risk/resilience/reliability): approved and acknowledged. Advisory findings (non-blocking): R3-001/R4 login now returns 500 if the UI-only flag lookup hits a transient Oracle error; R4 ORA-00904 fallback has no log; R3-002 unknown SISU_ID shapes map to 0 silently; R3-003 connection not disposed when open fails. Addressed by T1b.
- **L6** — T1b evidence: full backend suite 1195 passed / 5 skipped / 0 failed (writer); parent spot check `--filter SuperAdmin` 45/45. Login now degrades `esSuperAdmin` to false with a warning (SISU_ID only) on lookup failure; request cancellation still propagates; guard unchanged (fail-closed, propagates).
- **L7** — T1b native review (lineage review-d3cf137c55597803): approved and acknowledged. Independent verifier: S1 (T1b scope) met by the full suite (1195/5/0) and code reading; its extra probes could not run (safety guard blocked a probe file with a fake password literal). Open follow-ups (non-blocking): ORA-01013 driver cancellation is degraded instead of propagated; ORA-00904 warning logs on every call until the script is applied (throttle once per process); no test for the async `DbConnection.OpenAsync` dispose branch.
- **L8** — T2 evidence: table `AUGE_POLITICACLAVE` (single row, defaults 10/number/special, ceiling 72 for bcrypt), menu 205 "Módulo de Seguridad" (route `/seguridad`, admin-only, granted to active holders of menu 204; re-run only inserts missing rows), shared `PoliticaClaveValidator` on registro/setChangePass/resetPass before any write, endpoints `GET api/v1/auth/politicaClave` (signed-in) and `GET/PUT api/v1/auth/seguridad/politicaClave` (admin). Decision A: RF-F2-9 (audit of policy changes) deferred to T4; `UpdateAsync` returns `PoliticaClaveCambio` (anterior, nueva, SisuId). Writer suites: backend 1287 passed / 5 skipped / 0 failed, frontend 945 passed / 1 skipped, dev build OK; parent spot check `--filter PoliticaClave` 65/65. Independent verifier: RF-F2-1..8 and criteria 1–6 met, RF-F2-9 deferred, no blockers; probes kept as `PoliticaClaveVerifierProbeTests.cs` and `politica-clave.verifier-probes.spec.ts`. Open client points: D3 literal makes a space count as special; forms fall back to strict defaults if the policy GET fails.
