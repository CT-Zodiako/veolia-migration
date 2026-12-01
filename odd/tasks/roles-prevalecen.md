# Feature: roles-prevalecen (a user's role overrides individual permissions)

Supersedes `odd/tasks/roles.md` S1 (effective = union of roles + direct permissions) and S2 ("removing a role never removes direct permissions"; "migration does not modify direct permissions") and RF-F1-8 of docs/requerimientos-seguridad-accesos.md. Branch `seguridad`.
Never execute DDL/DML against any Oracle database from an agent; no schema change is expected (AUGE_ROL, AUGE_ROLMENU, AUGE_USUAROL, AUGE_USUAMENU stay as they are).

## Specs

- **S1** — Request (user, verbatim, 2026-11-30): "ahora pasa algo con los roels acutalemtne si le asignamos un rol y digmoas el rol solo tien dos opcioneos pero si tiene asgiando por permisos todos las opciones la idea es que prebalasca el rol es decir si no tiene rol puede tenr cualqueir opcion pero si tiene rol solo peuede tener las del rol osea que cunado se le da rol activa las del roll el resto las desactiva"
- **S2** — Mechanism (user choice, verbatim): "Al asignar el rol, desactivar el resto" — when a role is assigned to a user, in every system where the user's active roles have options, the user's individual permissions (AUGE_USUAMENU) that are not options of their active roles are deactivated in the database (audited, same transaction). Removing the role later does not bring them back.
- **S3** — Effective options: in a system where the user has at least one active role with options of that system, the user's effective options are exactly the union of the options of their active roles in that system (individual permissions do not add anything there, so later edits to a role apply as they are). In a system where none of the user's active roles has options, the user's individual permissions apply as today. A user without roles keeps any individual options. Several roles per user remain allowed (their options are united).
- **S4** — System scope (user choice, verbatim): "Solo si el rol tiene opciones de ese sistema (Recomendado)".
- **S5** — Individual switches (user choice, verbatim): "Bloqueados con aviso (Recomendado)" — in Usuarios > Permisos, for a system where the user has a role, the individual switches are disabled with a notice that the role prevails; the API refuses to save individual permissions of that system for that user.
- **S6** — Admins (user choice, verbatim): "El rol manda también para admins" — the admin options (Configuración > Usuarios, menu 204; Roles 206) follow the same rule: a role without them removes them.
- **S7** — Help/documentation and roles.md reflect the new rule.

## Tasks

| ID | Specs | Task | Route | Commit |
|---|---|---|---|---|
| T1 | S2-S4, S6 | API: effective-menu rule per system (role prevails), role assignment deactivates individual menus outside the user's active roles in those systems (audited, same transaction), uptUserMenu refuses a system where the user has a role; tests replace the union tests | worker | |
| T2 | S3, S5, S7 | Frontend Permisos: effective view per new rule, locked switches with notice per system, badges, assign/remove dialogs (assign turns off individual permissions outside the role; removing does not restore them); help texts; roles.md note; tests | worker | |

Risk: item 1 (deactivates stored permissions, not restorable), item 2 (authorization: effective menus and admin 204), item 3 (changes the union contract in production).

## Log

- **L1** — User request (verbatim): see S1.
- **L2** — Decisions (ask_user_question, 2026-11-30): mechanism "Al asignar el rol, desactivar el resto"; scope "Solo si el rol tiene opciones de ese sistema (Recomendado)"; switches "Bloqueados con aviso (Recomendado)"; admins "El rol manda también para admins".
- **L3** — Exploration: today MenuRepository.MenuEfectivoSql (MenuRepository.cs:44-59) = active AUGE_USUAMENU UNION active-role menus per MENU_SISTEMA, used by getUserMenu and UserAdminAuthorization.IsAdminAsync (menu 204 in system 1); roles are global (AUGE_ROL has no system), several roles per user (AUGE_USUAROL); RolesRepository.CambiarAsignacionAsync (:383-436) only inserts/deletes AUGE_USUAROL; UptUserMenuAsync (:198-247) zeroes then merges per system; frontend roles-matriz.ts menuEfectivo/recalcularRoles union, origin badges Rol/Directo/Ambos, permisos.component hint and Retirar text. Union pinned by RolesMenuEfectivoTests, RolesT3bTests, roles-matriz.spec, permisos.component.spec.
- **L4** — Parent design note: write-time deactivation (S2) plus the read-time rule (S3) is needed so a menu later removed from a role is not kept through a still-active individual row. Risk accepted by the user (S6): an admin can lose menu 204 through a role, including the last admin.
- **L5** — T2 (writer): Permisos per-system rule (sistemasConRolActivo from active roles' items, parents included, via catalog MENU_SISTEMA), locked switches showing role options + notice "Manda el rol: …", locked systems never sent to uptUserMenu, assign confirmation and new Retirar text, reload of individual permissions after role changes; help texts; roles.md S1/S2 marked superseded (L26). RED 10 failed → GREEN 58; full frontend 1466 passed / 1 skipped. Parent spot check passed. Open: roles-matriz.ts menuEfectivo doc/test still describe the union (outside surfaces); client system rule must match T1's SQL.
- **L6** — T1 (writer): MenuEfectivoSql per system (active roles with active-menu options in system → union of role options; else active individual); assignment: lock → insert link → snapshot → UPDATE USME_ESTADO=0 outside roles in role systems → snapshot → ASIGNACION_MENUS audit per changed system; removal restores nothing; uptUserMenu refused 409 "Este usuario tiene un rol con opciones en este sistema: sus permisos los define el rol. Retire el rol para editar los permisos individuales."; GET roles/usuarios/{sisuId} roles gain `sistemas` (MENU_SISTEMA of active options). RED 11 failed → GREEN; full suite 3062 passed / 5 skipped. Not yet run on real Oracle.
