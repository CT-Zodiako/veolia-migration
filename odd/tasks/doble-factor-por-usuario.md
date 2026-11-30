# Feature: doble-factor-por-usuario (2FA optional per user, decided by the superadmin)

Changes the 2FA rule of `odd/tasks/doble-factor.md` (S3 "paraaa todos obligatorio" is superseded): the superadmin decides per user whether the login asks for the TOTP second factor; off by default. Branch `seguridad`.
Never execute DDL/DML against any Oracle database: scripts are versioned only; the user applies them in DBeaver one statement at a time (backend/Veolia.Api/Database/SeguridadAccesos/README.md) and every run is logged in BITACORA-BD.md.

## Specs

- **S1** — Request (user, verbatim, 2026-11-30): "quiero en el super administrador de eso poder decidir quein ingresa con doble factroe y quien no y que por defecto sea desactivado el doble factor"
- **S2** — Default: the per-user flag is off (no second factor) for new users and for every existing user, except S3.
- **S3** — Existing enrolments (user choice, verbatim): "Los ya enrolados siguen activos" — users whose second factor is already ACTIVO when the script runs keep the flag on; everyone else starts off.
- **S4** — Turning it off (user choice, verbatim): "Se borra" — when the superadmin turns a user's second factor off, the enrolment (secret and recovery codes) is deleted; if it is turned on again the user must scan a new QR (forced enrolment at the next login).
- **S5** — Who decides (user choice, verbatim): "Solo el superadministrador" — the toggle exists only on the superadmin screen `/superadministradores`, enforced by the API (superadmins only); admins' Usuarios screen gets no toggle.
- **S6** — Login: flag off → password ok leads straight to the system step, no code step and no enrolment; flag on → today's flow unchanged (code step, or forced enrolment when not enrolled; lockout, recovery codes, no remember device). The session is still issued only after the server has validated the password (the 2FA proof for a flag-off user is minted by the server after the password check, never supplied by the client).
- **S7** — Every flag change is audited (who, target, old/new value) and the help text that says 2FA is mandatory for every account (`frontend/src/app/services/documentacion/seguridad.docs.ts`) is updated to the new rule.

## Tasks

| ID | Specs | Task | Route | Commit |
|---|---|---|---|---|
| T1 | S2, S3 | DB script: `AUGE_SISUSUARIO.SISU_DOBLEFACTOR NUMBER(1) DEFAULT 0 NOT NULL` + CHECK (0,1), idempotent like F6-T1-SISU_SUPERADMIN.sql; UPDATE to 1 for users with ACTIVO second factor; DBeaver twin, README, BITACORA entry (pending run), script tests | worker | 2337ea3 |
| T1b | S3 | Review advisories R3-001/R3-002: assert against F3 that SEFA_ESTADO 1 = ACTIVO; README/script note that the UPDATE may wait on row locks | worker | 739ce66 |
| T2 | S6 | API login: read the flag; flag off → validate-credentials returns a server-minted proof so login proceeds without code step; flag on unchanged; tests | worker | 374c62d |
| T3 | S4, S5, S7 | API superadmin: list exposes the flag; POST activar/desactivar doble factor (superadmins only); desactivar deletes enrolment + recovery codes in one locked transaction; audit + access log; tests | worker | |
| T5 | S6 | Deploy notes (review R3-001/R4-001/R4-002): README step 13 + BITACORA/deploy docs: script before API, API+frontend ship together, column rollback unsafe while the API is live | worker | |
| T4a | S6 | Frontend login: handle `segundoFactor.requerido: false` (send segundoFactorToken straight to login, go to the system step); flag-1 flow unchanged; tests | worker | |
| T4b | S4, S5, S7 | Frontend Superadministradores: "Doble factor" on/off toggle with confirmation (warn that turning off deletes the enrolment); help text update (seguridad.docs.ts) and docs/deployment-iis.md §4/§6 that still say every user must enroll at next login; tests | worker | |

Risk: item 1 (UPDATE on stored user rows, DDL), item 2 (authentication guard), item 3 (changes the mandatory-2FA contract already in production).

## Log

- **L1** — User request (verbatim): "quiero en el super administrador de eso poder decidir quein ingresa con doble factroe y quien no y que por defecto sea desactivado el doble factor"
- **L2** — Decisions (ask_user_question, 2026-11-30): existing enrolled users → "Los ya enrolados siguen activos"; turning off → "Se borra"; who decides → "Solo el superadministrador".
- **L3** — Exploration: 2FA is TOTP ("SegundoFactor"), mandatory today via LoginController validate-credentials (always starts the step) and login (requires a proof from SegundoFactorSesiones.ConsumirComprobante); proof minted by SegundoFactorSesiones.Completar. `/superadministradores` already lists every user with a "Doble factor" column. Pre-existing uncommitted change in backend/Veolia.Api/appsettings.json is not part of this feature.
- **L4** — T1 (writer): F8-T1-SISU_DOBLEFACTOR.sql + DBeaver twin, README step 13, BITACORA pending item 8, 9 script tests; RED 21 failed → GREEN 171 passed; full suite 2889 passed / 5 skipped. Parent spot check: same filter 171 passed. Commit 2337ea3. Native review (risk, reliability; escalated item 1) approved, lineage review-d578a262fd83fc4b; advisories R3-001 (tests do not prove SEFA_ESTADO = 1 means ACTIVO against F3) and R3-002 (UPDATE row-lock wait is not bounded by DDL_LOCK_TIMEOUT; README note claims ORA-00054) → follow-up T1b. Script not yet run in Oracle (user runs it before deploying T2/T3).
- **L5** — T1b (writer): R3-001 test ties SEFA_ESTADO 1 to F3 comment/CHECK and SegundoFactorFila.EstadoActivo; R3-002 README/script row-lock notes; filtered 173 passed. Commit 739ce66.
- **L6** — T2 (writer): validate-credentials reads SISU_DOBLEFACTOR (fail-closed: only exact 0 skips); flag 0 → `segundoFactor: { requerido: false, segundoFactorToken, expiraEnSegundos: 300 }` minted by SegundoFactorSesiones.EmitirComprobanteSinSegundoFactor; flag 1 unchanged + `requerido: true`; 11 new tests RED 10 failed → GREEN; full suite 2902 passed / 5 skipped. Parent spot check 42 passed. Commit 374c62d. Native review of 2337ea3..374c62d (risk, resilience, reliability; escalated item 2) approved, lineage review-58e2c3f70daa1c39. Advisories: R3-002 flag-0 proof stays spendable 300 s after activar → sent to T3 (revoke on flag change); R3-001/R4-001 every login fails with ORA-00904 if the API runs without the column, and the README rollback "borrar la columna" becomes unsafe once the API is live; R4-002 API and frontend T4 must ship together → T5 deploy notes.
- **L7** — T5 (writer): ordering note (script → API + frontend together; ORA-00904 without the column; column rollback unsafe while the API is live) in README step 13, both F8 script headers (comments only) and docs/deployment-iis.md §3/§6 (row 13 for F8); pinned by a new test; filtered RED 1 failed → GREEN 174 passed. Parent spot check 58 passed. Stale "every user must enroll" text in docs/deployment-iis.md §4/§6 moved to T4b.
- **L8** — T4a (writer): auth.service maps `requerido === false` + non-empty segundoFactorToken to SinSegundoFactor (else null → existing error); LoginComponent sends the server proof to irSistemas (no code/enrolment step, "Paso 3 de 3"); expired proof → password step. RED 4 failed → GREEN 98 passed; full frontend 1415 passed / 1 skipped. Parent spot check 98 passed.
