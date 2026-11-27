# Feature: roles (F1 — agrupar funcionalidades en roles)

F1 of the security plan on branch `seguridad`. Source of truth for every requirement: `docs/requerimientos-seguridad-accesos.md` §3 "F1 — Roles" (RF-F1-1 … RF-F1-10, reglas de negocio, RNF, criterios de aceptación, verbatim in the doc).
Never execute DDL/DML against any Oracle database: scripts are versioned only; the user applies them in DBeaver (one statement at a time, see backend/Veolia.Api/Database/SeguridadAccesos/README.md) and every run is logged in BITACORA-BD.md.

## Specs

- **S1** — F1 functional scope: doc §3 RF-F1-1 to RF-F1-10 (create role with case-insensitive unique name and optional description; edit name/description/menu items; pick items from the AUGE_MENU tree; deactivate/reactivate; a role assigned to users cannot be deleted, only deactivated; a deactivated role stops granting access at the next login or menu query; assign/remove roles to a user from the Usuarios screen; effective permissions = union of active roles + existing direct permissions; roles list shows state and assigned-user count; only administrators manage roles).
- **S2** — Business rules and RNF (doc §3): migration does not modify direct permissions (every existing user keeps exactly the same access); removing a role never removes direct permissions; a permission granted twice counts once; server-side admin validation; no perceptible slowdown of login/menu; deactivated roles are kept, never physically deleted; existing users/permissions keep working.
- **S3** — Decisions (user, verbatim choices, 2026-11-27): D1 "Varios roles por usuario (recomendado)"; D2 "Solo menú (recomendado)"; tables location "TARIFICADOR (junto a AUGE_MENU/AUGE_USUAMENU)"; process "Mockup primero".
- **S4** — Audit (doc §7 F5, RF-F5 role history): role create/edit/deactivate/reactivate and role assignment/removal per user are written to AUGE_AUDITORIA (types ROL_*), like the existing user/assignment audit.

## Tasks

| ID | Specs | Task | Route | Commit |
|---|---|---|---|---|
| T1 | S1, S3 | Mockups in design/roles/: roles admin screen (list with state + user count, create/edit with menu tree, deactivate) and roles assignment in the Usuarios screen | worker | |
| T2 | S1-S3 | DB scripts in TARIFICADOR (roles, role–menu, user–role, sequences, constraints, verification, commented rollback), DBeaver plain-statement version, README run order, BITACORA "Pendiente"; script tests | worker | |
| T3 | S1, S2, S4 | API: roles CRUD + activate/deactivate, user role assignment, effective menu = union (login/menu tree/permission checks), admin guard, audit ROL_*; tests | worker | |
| T4 | S1, S3 | Frontend: roles screen + role assignment in Usuarios per chosen artboard; tests | worker | |

## Log

- **L1** — User request (verbatim, 2026-11-27): "con que ocnitnaimoscon roles ?" after the pending-work summary (F1 5–7 días, needs D1/D2). Answers recorded as S3.
- **L2** — T2 (writer): F1-T2-ROLES.sql + dbeaver version in TARIFICADOR (AUGE_ROL with UX_ROL_NOMBRE on UPPER(ROL_NOMBRE), CK_ROL_ESTADO, dates/actor columns; AUGE_ROLMENU PK (ROL_ID, MENU_ID) FK to AUGE_MENU; AUGE_USUAROL PK (SISU_ID, ROL_ID) FKs to AUGE_SISUSUARIO and AUGE_ROL; SAUGE_ROL; IX_USRO_ROL, IX_ROME_MENU; pre-checks ORA-20801/20802/20803; no DML, no cascades). README step 8, BITACORA Pendiente 4, 16 script tests; T5 AllScripts count 9→10 (approved). Writer: SeguridadAccesos 152/152, full 1828 passed / 5 skipped / 0 failed. Notes for T3: link rows are physically deleted; role delete must fail when assigned (ORA-02292 / RF-F1-5); FK_ROME_MENU blocks the commented F2 rollback if menu 205 is in a role.
