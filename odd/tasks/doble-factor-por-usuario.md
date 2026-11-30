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
| T1b | S3 | Review advisories R3-001/R3-002: assert against F3 that SEFA_ESTADO 1 = ACTIVO; README/script note that the UPDATE may wait on row locks | worker | |
| T2 | S6 | API login: read the flag; flag off → validate-credentials returns a server-minted proof so login proceeds without code step; flag on unchanged; tests | worker | |
| T3 | S4, S5, S7 | API superadmin: list exposes the flag; POST activar/desactivar doble factor (superadmins only); desactivar deletes enrolment + recovery codes in one locked transaction; audit + access log; tests | worker | |
| T4 | S5-S7 | Frontend: login handles the no-2FA path; Superadministradores "Doble factor" toggle with confirmation (warn that turning off deletes the enrolment); help text update; tests | worker | |

Risk: item 1 (UPDATE on stored user rows, DDL), item 2 (authentication guard), item 3 (changes the mandatory-2FA contract already in production).

## Log

- **L1** — User request (verbatim): "quiero en el super administrador de eso poder decidir quein ingresa con doble factroe y quien no y que por defecto sea desactivado el doble factor"
- **L2** — Decisions (ask_user_question, 2026-11-30): existing enrolled users → "Los ya enrolados siguen activos"; turning off → "Se borra"; who decides → "Solo el superadministrador".
- **L3** — Exploration: 2FA is TOTP ("SegundoFactor"), mandatory today via LoginController validate-credentials (always starts the step) and login (requires a proof from SegundoFactorSesiones.ConsumirComprobante); proof minted by SegundoFactorSesiones.Completar. `/superadministradores` already lists every user with a "Doble factor" column. Pre-existing uncommitted change in backend/Veolia.Api/appsettings.json is not part of this feature.
- **L4** — T1 (writer): F8-T1-SISU_DOBLEFACTOR.sql + DBeaver twin, README step 13, BITACORA pending item 8, 9 script tests; RED 21 failed → GREEN 171 passed; full suite 2889 passed / 5 skipped. Parent spot check: same filter 171 passed. Commit 2337ea3. Native review (risk, reliability; escalated item 1) approved, lineage review-d578a262fd83fc4b; advisories R3-001 (tests do not prove SEFA_ESTADO = 1 means ACTIVO against F3) and R3-002 (UPDATE row-lock wait is not bounded by DDL_LOCK_TIMEOUT; README note claims ORA-00054) → follow-up T1b. Script not yet run in Oracle (user runs it before deploying T2/T3).
