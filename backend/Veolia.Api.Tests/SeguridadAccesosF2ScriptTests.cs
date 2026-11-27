using System.Text.RegularExpressions;

namespace Veolia.Api.Tests;

/// <summary>
/// F2 (odd/tasks/seguridad.md S2, RF-F2-1): the versioned menu script for the "Módulo de Seguridad"
/// (never executed by the tests). Re-running it only adds the missing grants of menu 205: an
/// AUGE_USUAMENU row that already exists, including one deliberately deactivated, is never updated.
/// </summary>
public sealed class SeguridadAccesosF2ScriptTests
{
    private static string ReadScript(string name)
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Veolia.Api", "Database", "SeguridadAccesos", name));

    private static string Collapse(string sql) => Regex.Replace(sql, @"\s+", " ");

    private static string GrantMerge()
    {
        var script = ReadScript("F2-T2-MENU_MODULO_SEGURIDAD.sql");
        var start = script.IndexOf("MERGE INTO TARIFICADOR.AUGE_USUAMENU", StringComparison.Ordinal);
        Assert.True(start >= 0, "MERGE INTO TARIFICADOR.AUGE_USUAMENU not found");
        var end = script.IndexOf(';', start);
        return Collapse(script[start..end]);
    }

    [Fact]
    public void MenuGrant_ReRun_OnlyInsertsMissingRows_NeverReactivatesRemovedAccess()
    {
        var merge = GrantMerge();

        Assert.Contains("ON (t.SISU_ID = src.SISU_ID AND t.MENU_ID = src.MENU_ID)", merge);
        Assert.Contains("WHEN NOT MATCHED THEN INSERT (USME_ID, SISU_ID, MENU_ID, USME_ESTADO) VALUES (TARIFICADOR.SAUGE_USUAMENU.NEXTVAL, src.SISU_ID, src.MENU_ID, 1)", merge);
        Assert.DoesNotContain("WHEN MATCHED", merge);
        Assert.DoesNotContain("UPDATE", merge);
    }

    [Fact]
    public void MenuGrant_TargetsActiveHoldersOfMenu204_WithMenu205()
    {
        var merge = GrantMerge();

        Assert.Contains("SELECT DISTINCT um.SISU_ID, 205 AS MENU_ID", merge);
        Assert.Contains("FROM TARIFICADOR.AUGE_USUAMENU um INNER JOIN TARIFICADOR.AUGE_MENU m ON m.MENU_ID = um.MENU_ID", merge);
        Assert.Contains("um.MENU_ID = 204", merge);
        Assert.Contains("um.USME_ESTADO = 1", merge);
        Assert.Contains("m.MENU_SISTEMA = 1", merge);
    }

    // Same id and path the frontend maps (sidebar-menu.service.ts menuId 205 -> /seguridad).
    [Fact]
    public void MenuOption_Is205UnderConfiguracionOfSystem1()
    {
        var script = Collapse(ReadScript("F2-T2-MENU_MODULO_SEGURIDAD.sql"));

        Assert.Contains("INSERT INTO TARIFICADOR.AUGE_MENU (MENU_ID, MENU_NOMBRE, MENU_PADRE, MENU_PATH, MENU_ESTADO, MENU_SISTEMA) VALUES (205, 'Módulo de Seguridad', 200, '/seguridad', 1, 1)", script);
    }
}
