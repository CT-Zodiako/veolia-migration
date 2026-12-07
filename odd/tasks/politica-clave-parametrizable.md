# Feature: politica-clave-parametrizable (password policy with counts and lockout)

Fully configurable password policy from the "Módulo de Seguridad" screen: minimum length, minimum digits, minimum special characters and failed attempts before lockout, plus manual unlock and forced change of non-compliant passwords. Branch `feat/politica-clave-parametrizable` from `developer` (2814d56). Extends `odd/tasks/seguridad.md` S2 (F2) and its conventions.
Never execute DDL/DML scripts against any Oracle database: scripts are versioned under `backend/Veolia.Api/Database/SeguridadAccesos/` (next prefix F9), registered in `BITACORA-BD.md`, and applied by a human.

## Specs

- **S1** — User request (verbatim): "la idea es que sea totalmente apramizable 15 caracteres". Minimum length is configurable by the administrator; default **15**.
- **S2** — User request (verbatim): "Caracteres especiales x default 3 pero parametizable". Minimum number of special characters is configurable; default **3**. 0 means none required.
- **S3** — User request (verbatim): "igual lo de los números". Decision (verbatim): "Sí, 3 números por defecto". Minimum number of digits is configurable; default **3**. 0 means none required.
- **S4** — User request (verbatim): "la cantidad de intentos para bloquear 3 por default pero parametrizable". Failed password attempts before the account is locked are configurable; default **3**. Consecutive failures count per user; a successful login resets the counter; a locked account cannot log in even with the correct password (the response does not reveal whether the password was right).
- **S5** — Decision (verbatim): "Solo manual por el admin". A locked user stays locked until an administrator unlocks it from the users screen (audited). No automatic time-based unlock. A superadmin account can be unlocked by another superadmin; the deployment docs include the SQL to unlock an account when no administrator can log in.
- **S6** — Decision (verbatim): "Forzar cambio en el próximo login". At login, when the typed (correct) password does not comply with the current policy, the user must change it before entering the system; the new password must comply with the current policy.
- **S7** — Decision (verbatim): "Con mínimos de seguridad". Limits the screen and API enforce: length ≥ 10 (existing floor) and ≤ 72 (bcrypt ceiling); attempts between 1 and 10; digits and specials ≥ 0 and digits + specials ≤ length. Out-of-range values are rejected with a clear Spanish message and nothing is stored.
- **S8** — Every policy change is audited (previous and new values, as today), the policy validation shown in the frontend forms (create user, change password, admin reset) states the counts, and help text/docs describing the policy are updated.

## Tasks

| ID | Specs | Task | Route | Commit |
|---|---|---|---|---|
| T1 | S1, S2, S3, S4 (storage only), S7, S8 | F9 script: counts + attempts columns on AUGE_POLITICACLAVE with defaults 15/3/3/3 (existing row migrated to the new defaults); `PoliticaClave` record, validator (counts), generator, GET/PUT `seguridad/politicaClave`, audit, Módulo de Seguridad screen, frontend form validation, docs, tests | worker | |
| T2 | S4, S5 | Lockout: per-user failed-attempt counter + locked flag (F9 script on AUGE_SISUSUARIO), login enforcement, access-log events, manual unlock endpoint and button in the users screen (audited), emergency unlock SQL in docs, tests | worker | |
| T3 | S6 | Forced password change at login when the password does not comply with the current policy: login response, change screen, then the normal flow (2FA included), tests | worker | |

## Log

- **L1** — User (verbatim, 2026-12-07): "vamos hacer esto para la politica de la pass esto lo entiendes , la idea es que sea totalmente apramizable 15 caracteres 
Caracteres especiales x default 3 pero parametizable igual lo de los números y la cantidad de intentos para bloquear 3 por default pero parametrizable"
- **L2** — Decisions (2026-12-07, ask): digits default "Sí, 3 números por defecto"; unlock "Solo manual por el admin"; existing passwords "Forzar cambio en el próximo login"; limits "Con mínimos de seguridad".
- **L3** — Exploration: today AUGE_POLITICACLAVE stores POCL_LONGMIN (floor 10), POCL_NUMEROS and POCL_ESPECIAL as yes/no flags (`backend/Veolia.Api/Modules/Auth/Seguridad/`); there is no lockout for failed passwords (only the 2FA one in `SegundoFactor`) and no forced-change flow.
