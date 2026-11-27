# Feature: doble-factor (F3 — segundo factor TOTP)

F3 of the security plan on branch `seguridad`. Source of truth: `docs/requerimientos-seguridad-accesos.md` §5 "F3 — Doble factor de autenticación" (RF-F3-*, reglas, RNF, criterios de aceptación) and §6 RF-F4-4 (2FA events in the access log), plus the decisions below.
Never execute DDL/DML against any Oracle database: scripts are versioned only; the user applies them in DBeaver one statement at a time (backend/Veolia.Api/Database/SeguridadAccesos/README.md) and every run is logged in BITACORA-BD.md.

## Specs

- **S1** — Method (user, verbatim, 2026-11-27): "quiero la opcion A" — TOTP (RFC 6238) usable with Google Authenticator and Microsoft Authenticator (or any TOTP app); no Google/Microsoft accounts, APIs or SSO. Parameters for compatibility: SHA-1, 6 digits, 30 s period; QR `otpauth://totp/Veolia:{correo}?secret=…&issuer=Veolia` plus the manual key; activation only after a first valid code.
- **S2** — D8 (verbatim): "Si entra" — F3 is in this phase.
- **S3** — D5 (verbatim): "paraaa todos obligatorio" — mandatory for every user (normal users, admins and superadmins): a user without an active second factor must enroll right after a correct password, before getting a session.
- **S4** — D7 (verbatim): "A" — TOTP.
- **S5** — Lockout (verbatim): "almenos por codigo" — failed second-factor codes lock the second step temporarily after N attempts (brute-force protection); password lockout stays out unless decided later.
- **S6** — Remember device (verbatim): "no por ahora no recordar" — every login asks for the code; no trusted-device option.
- **S7** — Defaults agreed in the proposal (to apply unless the user changes them): D6 tolerance ±1 interval (30 s); a used code cannot be reused (replay protection); secrets stored encrypted with a key kept outside the database and the repository (environment/secret store), never hashed; 8–10 one-time recovery codes shown once and stored hashed, regenerable; reset of a user's second factor by an admin for normal users and by a superadmin for superadmin accounts (same rule as T8b), audited; RF-F4-4 events in the access log (code ok/fail, recovery code used, lockout) and audit rows for enrolment, reset and recovery-code regeneration; the pending-2FA step uses a short-lived single-purpose token, never the full session token; server clock synchronized (NTP).

## Tasks

| ID | Specs | Task | Route | Commit |
|---|---|---|---|---|
| T1 | S1, S3, S5-S7 | Mockups in design/doble-factor/: login code step, forced enrolment (QR + manual key + first code), recovery codes screen, lockout message, lost-phone / recovery-code login, admin and superadmin "Restablecer doble factor" actions | worker | |
| T2 | S1, S3, S5, S7 | DB scripts (VEOLIA_SEG): second-factor table (encrypted secret, active, dates, last used step, failed attempts / lock until), recovery-codes table (hashed, used), synonyms + least-privilege grants to TARIFICADOR, DBeaver version, README, BITACORA, tests | worker | |
| T3 | S1, S4, S5, S7 | API core: TOTP library + QR, secret encryption with an external key, enrol (start/confirm), verify with ±1 window, replay and lockout, recovery codes; tests with RFC 6238 vectors and a fixed clock | worker | |
| T4 | S3, S5-S7 | Login flow: password ok → pending-2FA token → code step (or forced enrolment) → session; RF-F4-4 log events; audit; superadmin exclusive profile kept | worker | |
| T5 | S7 | Reset second factor: admin for normal users (Usuarios), superadmin for superadmin accounts (Superadministradores); audited | worker | |
| T6 | S1, S3, S5-S7 | Frontend per chosen artboard: login code step, enrolment, recovery codes, reset actions; tests | worker | |

## Log

- **L1** — User request (verbatim, 2026-11-27): "quiero ahcer es de doble factor con google y microsfoft que dbemos tenr encuenta para eso ?  que toca tener encuenta pra que eso quede bien". After the proposal (option A TOTP vs option B Microsoft SSO), answers (verbatim): "quiero la opcion A , Si entra, paraaa todos obligatorio, A, almenos por codigo, no por ahora no recordar" → S1–S6.
- **L2** — T2 (writer, first pass): F3-T2-SEGUNDO_FACTOR.sql + dbeaver in VEOLIA_SEG: AUGE_SEGUNDOFACTOR (PK SISU_ID, SEFA_SECRETO VARCHAR2(512) encrypted, SEFA_ESTADO 0/1, dates, SEFA_ULTIMO_PASO, SEFA_INTENTOS_FALLIDOS, SEFA_BLOQUEADO_HASTA; CK_SEFA_ESTADO/INTENTOS/CONFIRMACION), AUGE_CODIGORECUPERACION (CORE_HASH, CORE_USADO, FK_CORE_SEFA, IX_CORE_SISU) + SAUGE_CODIGORECUPERACION; no cross-schema FK to AUGE_SISUSUARIO (same as other VEOLIA_SEG tables); TARIFICADOR synonyms + SELECT/INSERT/UPDATE/DELETE grants; AUGE_LOGACCESO needs no constraint change (event/reason names documented). Writer: SeguridadAccesos 217/217, full 2137 passed / 5 skipped / 0 failed. Parent decisions: add SEFA_FECHA_ULTIMO_FALLO (10-minute lockout window); reset deletes codes then the enrolment row (history in AUGE_AUDITORIA), so SEFA_FECHA_RESTABLECIMIENTO is removed — sent back to the writer.
- **L3** — T2 adjustments: SEFA_FECHA_ULTIMO_FALLO TIMESTAMP added; SEFA_FECHA_RESTABLECIMIENTO removed; header: reset deletes codes then the enrolment row in one transaction. Writer: SeguridadAccesos 218/218, full 2138 passed / 5 skipped / 0 failed; parent spot check below.
