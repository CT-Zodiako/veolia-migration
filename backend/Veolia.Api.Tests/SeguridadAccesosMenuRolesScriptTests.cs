using System.Text.RegularExpressions;

namespace Veolia.Api.Tests;

/// <summary>
/// F1 roles, T2b (odd/tasks/roles.md S1, S5): the versioned menu script (never executed by the tests) adds the AUGE_MENU
/// option 206 "Roles" (route /roles) next to 204 "Usuarios" (same parent and system, read from row 204, not hard-coded)
/// and grants it to the current active holders of 204 (the administrators), like F2-T2-MENU_MODULO_SEGURIDAD.sql did for
/// 205. Re-running it changes nothing: the option is created only when MENU_ID 206 is free, the run fails without
/// changes when 206 is another option (ORA-20811) or 204 does not exist (ORA-20812), and the grant is an insert-only
/// MERGE that never reactivates a deliberately removed grant.
/// </summary>
public sealed class SeguridadAccesosMenuRolesScriptTests
{
    private const string MenuRoles = "F1-T2b-MENU_ROLES.sql";
    private const string DbeaverMenuRoles = "F1-T2b-MENU_ROLES.dbeaver.sql";

    private const string GrantMerge =
        "MERGE INTO TARIFICADOR.AUGE_USUAMENU t USING ( SELECT DISTINCT um.SISU_ID, r.MENU_ID "
        + "FROM TARIFICADOR.AUGE_USUAMENU um "
        + "INNER JOIN TARIFICADOR.AUGE_MENU m ON m.MENU_ID = um.MENU_ID "
        + "INNER JOIN TARIFICADOR.AUGE_MENU r ON r.MENU_ID = 206 AND r.MENU_NOMBRE = 'Roles' AND r.MENU_PADRE = m.MENU_PADRE AND r.MENU_SISTEMA = m.MENU_SISTEMA "
        + "WHERE um.MENU_ID = 204 AND um.USME_ESTADO = 1 AND m.MENU_ESTADO = 1 ) src "
        + "ON (t.SISU_ID = src.SISU_ID AND t.MENU_ID = src.MENU_ID) "
        + "WHEN NOT MATCHED THEN INSERT (USME_ID, SISU_ID, MENU_ID, USME_ESTADO) VALUES (TARIFICADOR.SAUGE_USUAMENU.NEXTVAL, src.SISU_ID, src.MENU_ID, 1);";

    private static string Folder => Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Veolia.Api", "Database", "SeguridadAccesos");

    private static string Raw(string name) => File.ReadAllText(Path.Combine(Folder, name));

    private static string RawDbeaver() => File.ReadAllText(Path.Combine(Folder, "dbeaver", DbeaverMenuRoles));

    private static string Collapse(string text) => Regex.Replace(text, @"\s+", " ");

    // What SQL Developer / DBeaver run: line comments removed, whitespace collapsed.
    private static string Executable(string text) => Collapse(Regex.Replace(text, @"--[^\n]*", " "));

    private static string Sql() => Executable(Raw(MenuRoles));

    private static string Dbeaver() => Executable(RawDbeaver());

    private static string Comments(string text) => string.Join("\n",
        text.Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith("--", StringComparison.Ordinal)));

    private static string Section(string text, string heading)
    {
        var start = text.IndexOf(heading, StringComparison.Ordinal);
        Assert.True(start >= 0, $"missing '{heading}' section");
        var next = text.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        return text[start..(next < 0 ? text.Length : next)];
    }

    [Fact]
    public void Scripts_Exist_InTheSeguridadAccesosFolder_AndItsDbeaverFolder()
    {
        Assert.True(File.Exists(Path.Combine(Folder, MenuRoles)), $"{MenuRoles} missing");
        Assert.True(File.Exists(Path.Combine(Folder, "dbeaver", DbeaverMenuRoles)), $"dbeaver/{DbeaverMenuRoles} missing");
    }

    // S5: "Roles" lives under Configuración, i.e. the parent and system of 204 "Usuarios", read from row 204.
    [Fact]
    public void MenuOption_Is206Roles_WithTheParentAndSystemReadFromMenu204()
    {
        var sql = Sql();

        Assert.Contains("SELECT MENU_PADRE, MENU_SISTEMA INTO v_padre, v_sistema FROM TARIFICADOR.AUGE_MENU WHERE MENU_ID = 204;", sql);
        Assert.Contains("INSERT INTO TARIFICADOR.AUGE_MENU (MENU_ID, MENU_NOMBRE, MENU_PADRE, MENU_PATH, MENU_ESTADO, MENU_SISTEMA) VALUES (206, 'Roles', v_padre, '/roles', 1, v_sistema);", sql);
        foreach (var script in new[] { sql, Dbeaver() })
        {
            Assert.DoesNotMatch(@"MENU_(PADRE|SISTEMA) = \d", script);
            Assert.DoesNotMatch(@"VALUES \(206, 'Roles', \d", script);
        }
    }

    // Idempotent like F2-T2-MENU_MODULO_SEGURIDAD.sql: the checks that fail run before the INSERT, so a failing run
    // changes nothing; an existing 206 "Roles" under the same parent and system is kept as is.
    [Fact]
    public void Script_IsIdempotent_AndFailsClearlyBeforeInserting()
    {
        var sql = Sql();
        var insert = sql.IndexOf("INSERT INTO TARIFICADOR.AUGE_MENU", StringComparison.Ordinal);
        Assert.True(insert > 0, "no INSERT INTO TARIFICADOR.AUGE_MENU");

        var missing204 = sql.IndexOf("RAISE_APPLICATION_ERROR(-20812, 'No existe la opcion de menu 204 \"Usuarios\"; no se creo la opcion Roles.');", StringComparison.Ordinal);
        Assert.True(missing204 >= 0 && missing204 < insert, "ORA-20812 missing or after the INSERT");
        Assert.Contains("RAISE_APPLICATION_ERROR(-20811, 'MENU_ID 206 ya esta ocupado por otra opcion; no se creo la opcion Roles.');", sql);
        Assert.Contains("SELECT COUNT(*) INTO v_total FROM TARIFICADOR.AUGE_MENU WHERE MENU_ID = 206;", sql);
        Assert.Contains("WHERE MENU_ID = 206 AND MENU_NOMBRE = 'Roles' AND MENU_PADRE = v_padre AND MENU_SISTEMA = v_sistema;", sql);
        Assert.Contains("IF v_total = 0 THEN INSERT", sql);
        Assert.Contains("ELSIF v_propio = 1 THEN DBMS_OUTPUT.PUT_LINE('Opcion de menu 206 ya existia; no se modifico.'); ELSE RAISE_APPLICATION_ERROR(-20811,", sql);
        Assert.Contains("SET SERVEROUTPUT ON WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK DECLARE", sql);
    }

    // The grant goes to the current active holders of 204, only into the "Roles" option under their parent and system
    // (so a 206 that belongs to another option is never granted), and only inserts the missing rows.
    [Fact]
    public void MenuGrant_IsAnInsertOnlyMerge_ForActiveHoldersOfMenu204_InBothVersions()
    {
        foreach (var script in new[] { Sql(), Dbeaver() })
        {
            Assert.Contains(GrantMerge + " COMMIT;", script);
            Assert.DoesNotContain("WHEN MATCHED", script);
            Assert.DoesNotMatch(@"\b(UPDATE|DELETE|TRUNCATE|DROP|ALTER|CREATE|GRANT)\b", script);
        }
    }

    // Plain DBeaver version: the insert reads the parent and system of 204 in an insert-only MERGE, after a pre-check
    // that shows 204, 206 and any option already on /roles. Nothing but the mandatory first line carries ':'.
    [Fact]
    public void Dbeaver_InsertsRow206WithAnInsertOnlyMergeReading204_AfterThePreCheck()
    {
        var raw = RawDbeaver();
        var sql = Dbeaver();

        var precheck = sql.IndexOf("SELECT MENU_ID, MENU_NOMBRE, MENU_PADRE, MENU_PATH, MENU_ESTADO, MENU_SISTEMA FROM TARIFICADOR.AUGE_MENU WHERE MENU_ID IN (204, 206) OR MENU_PATH = '/roles' ORDER BY MENU_ID;", StringComparison.Ordinal);
        var menuMerge = sql.IndexOf(
            "MERGE INTO TARIFICADOR.AUGE_MENU t USING ( SELECT 206 AS MENU_ID, u.MENU_PADRE, u.MENU_SISTEMA FROM TARIFICADOR.AUGE_MENU u WHERE u.MENU_ID = 204 ) src "
            + "ON (t.MENU_ID = src.MENU_ID) WHEN NOT MATCHED THEN INSERT (MENU_ID, MENU_NOMBRE, MENU_PADRE, MENU_PATH, MENU_ESTADO, MENU_SISTEMA) "
            + "VALUES (206, 'Roles', src.MENU_PADRE, '/roles', 1, src.MENU_SISTEMA);",
            StringComparison.Ordinal);
        var grant = sql.IndexOf("MERGE INTO TARIFICADOR.AUGE_USUAMENU", StringComparison.Ordinal);
        Assert.True(precheck >= 0 && menuMerge > precheck && grant > menuMerge, "DBeaver: pre-check, menu MERGE, grant MERGE in this order");

        Assert.DoesNotMatch(@"\b(DECLARE|BEGIN|EXECUTE)\b", sql);
        Assert.DoesNotContain(":", string.Join("\n", raw.Split('\n').Skip(1)));
        Assert.Contains("Version DBeaver de ../F1-T2b-MENU_ROLES.sql", Collapse(raw));
        Assert.Contains("ORA-20811", Collapse(raw));
    }

    [Fact]
    public void Verification_ShowsTheOptionNextTo204_AndTheMissingGrants()
    {
        var sql = Sql();

        Assert.Contains("SELECT MENU_ID, MENU_NOMBRE, MENU_PADRE, MENU_PATH, MENU_ESTADO, MENU_SISTEMA FROM TARIFICADOR.AUGE_MENU WHERE MENU_ID IN (204, 206) OR MENU_PATH = '/roles' ORDER BY MENU_ID;", sql);
        Assert.Contains("SELECT um.SISU_ID FROM TARIFICADOR.AUGE_USUAMENU um WHERE um.MENU_ID = 204 AND um.USME_ESTADO = 1 AND NOT EXISTS ( SELECT 1 FROM TARIFICADOR.AUGE_USUAMENU s WHERE s.SISU_ID = um.SISU_ID AND s.MENU_ID = 206 );", sql);
        Assert.Contains("SELECT s.SISU_ID FROM TARIFICADOR.AUGE_USUAMENU s WHERE s.MENU_ID = 206 AND s.USME_ESTADO = 0;", sql);

        var dbeaver = Dbeaver();
        Assert.Contains("AS ADMINS_CON_204", dbeaver);
        Assert.Contains("AND EXISTS (SELECT 1 FROM TARIFICADOR.AUGE_USUAMENU s WHERE s.SISU_ID = um.SISU_ID AND s.MENU_ID = 206)) AS CON_206", dbeaver);
    }

    // Commented rollback: role items first (FK_ROME_MENU from F1-T2-ROLES.sql), then the grants, then the option.
    [Fact]
    public void Rollback_IsCommented_RemovesRoleItemsAndGrantsBeforeTheOption()
    {
        var comments = Comments(Raw(MenuRoles));
        var steps = new[]
            {
                "-- DELETE FROM TARIFICADOR.AUGE_ROLMENU WHERE MENU_ID = 206;", "-- DELETE FROM TARIFICADOR.AUGE_USUAMENU WHERE MENU_ID = 206;",
                "-- DELETE FROM TARIFICADOR.AUGE_MENU WHERE MENU_ID = 206;", "-- COMMIT;",
            }
            .Select(step => comments.IndexOf(step, StringComparison.Ordinal))
            .ToArray();

        Assert.All(steps, position => Assert.True(position >= 0));
        Assert.Equal(steps.OrderBy(position => position), steps);
        Assert.Contains("Reversion, ver el script principal.", Collapse(Comments(RawDbeaver()).Replace("--", " ")));
    }

    [Fact]
    public void Header_SaysWhereTheOptionGoes_HowToRun_AndTheFrontendMapping()
    {
        var header = Collapse(Comments(Raw(MenuRoles)).Replace("--", " "));

        Assert.Contains("odd/tasks/roles.md T2b (S1, S5)", header);
        Assert.Contains("Ejecutar conectado como TARIFICADOR_ADMIN", header);
        Assert.Contains("menuId 206 -> /roles", header);
        Assert.Contains("ORA-20811", header);
        Assert.Contains("ORA-20812", header);
    }

    [Fact]
    public void Readme_ListsTheMenuScriptRightAfterTheRolesScript_AndItsErrors()
    {
        var readme = Raw("README.md");
        var order = Section(readme, "## Orden de ejecución");

        var roles = order.IndexOf("`F1-T2-ROLES.sql`", StringComparison.Ordinal);
        var menu = order.IndexOf($"`{MenuRoles}`", StringComparison.Ordinal);
        var seed = order.IndexOf("`F6-T1-SEED_SUPERADMIN.sql`", StringComparison.Ordinal);
        Assert.True(roles >= 0 && menu > roles && seed > menu, "README: menu script must follow F1-T2-ROLES.sql and precede the seed");
        Assert.Matches($@"(?m)^9\. `{Regex.Escape(MenuRoles)}`: .*206.*Roles.*/roles", order);
        Assert.Contains("204", order[menu..seed]);

        var errors = Section(readme, "## Si aparece un error ORA-");
        foreach (var code in new[] { "ORA-20811", "ORA-20812" })
        {
            Assert.Matches($@"(?m)^\| (?:[^|\n]*, )?{code}[ ,|]", errors);
        }
    }

    // roles.md L19, L23: one run row for the test database (TARIFICADOR_ADMIN, DBeaver statements, verification output
    // not pasted) and Pendiente step 5 struck through and marked applied; steps 1-4 stay.
    [Fact]
    public void Bitacora_RecordsTheMenuRolesRun_AndMarksThePendingStepDone()
    {
        var bitacora = Raw("BITACORA-BD.md");
        var pending = Section(bitacora, "## Pendiente").Split('\n');

        var step = Assert.Single(pending, line => line.StartsWith("5. ", StringComparison.Ordinal));
        Assert.StartsWith("5. ~~", step);
        Assert.Contains(MenuRoles, step);
        Assert.Contains($"dbeaver/{DbeaverMenuRoles}", step);
        Assert.Contains("TARIFICADOR_ADMIN", step);
        Assert.Contains("(aplicado 2026-11-27; falta pegar la verificación)", step);
        foreach (var number in new[] { "1. ", "2. ", "3. ", "4. " })
        {
            Assert.Single(pending, line => line.StartsWith(number, StringComparison.Ordinal));
        }

        var run = Assert.Single(bitacora.Split('\n'), line => line.StartsWith("| 2026-", StringComparison.Ordinal) && line.Contains(MenuRoles, StringComparison.Ordinal));
        Assert.StartsWith("| 2026-11-27 | `192.168.13.35:1521` | TARIFICADOR_ADMIN |", run);
        Assert.Contains($"dbeaver/{DbeaverMenuRoles}", run);
        Assert.Contains("soporte@gmail.com", run);
        Assert.Contains("Salida de las verificaciones 5 y 6 no registrada", run);
    }
}
