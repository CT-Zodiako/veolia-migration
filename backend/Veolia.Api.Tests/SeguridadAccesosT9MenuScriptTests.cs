using System.Text.RegularExpressions;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/seguridad.md T9 (S2, S6; user, verbatim: "lo de modulo de seguridad paso a lo de superusuarios a ese
/// menu"): the Módulo de Seguridad moved to the static Superadministrador section, so the legacy AUGE_MENU option
/// 205 under Configuración is no longer used. The optional versioned script (never executed by the tests) only
/// deactivates that row (MENU_ESTADO = 0): idempotent, identified by id, path, parent and system (not by the accented
/// name, whose encoding on the test database is still unconfirmed, L44), with verification and a commented rollback.
/// It never deletes the row nor touches AUGE_USUAMENU.
/// </summary>
public sealed class SeguridadAccesosT9MenuScriptTests
{
    private const string Script = "F2-T9-MENU_205_DESACTIVAR.sql";
    private const string DbeaverScript = "F2-T9-MENU_205_DESACTIVAR.dbeaver.sql";
    private const string Update = "UPDATE TARIFICADOR.AUGE_MENU SET MENU_ESTADO = 0 WHERE MENU_ID = 205 AND MENU_PATH = '/seguridad' "
        + "AND MENU_PADRE = 200 AND MENU_SISTEMA = 1 AND MENU_ESTADO <> 0;";
    private const string Rollback = "-- UPDATE TARIFICADOR.AUGE_MENU SET MENU_ESTADO = 1 WHERE MENU_ID = 205 AND MENU_PATH = '/seguridad' "
        + "AND MENU_PADRE = 200 AND MENU_SISTEMA = 1;";

    private static string Folder => Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Veolia.Api", "Database", "SeguridadAccesos");

    private static string Raw(string name) => File.ReadAllText(Path.Combine(Folder, name));

    private static string Collapse(string text) => Regex.Replace(text, @"\s+", " ");

    private static string Executable(string text) => Collapse(Regex.Replace(text, @"--[^\n]*", " "));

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
    public void Script_OnlyDeactivatesMenu205_Idempotently_AndCommits()
    {
        var sql = Executable(Raw(Script));

        Assert.Single(Regex.Matches(sql, @"\bUPDATE\b"));
        Assert.Contains(Update, sql);
        Assert.Contains("COMMIT;", sql);
        Assert.DoesNotMatch(@"\b(INSERT|DELETE|MERGE|DROP|ALTER|CREATE|GRANT|REVOKE|TRUNCATE)\b", sql);
        Assert.DoesNotContain("AUGE_USUAMENU", sql.Replace("SELECT COUNT(*) AS ASIGNACIONES_205_ACTIVAS FROM TARIFICADOR.AUGE_USUAMENU", "", StringComparison.Ordinal));
        Assert.DoesNotContain("MENU_NOMBRE =", sql);
    }

    [Fact]
    public void Script_VerifiesTheRow_AndKeepsTheRollbackCommented()
    {
        var raw = Raw(Script);
        var sql = Executable(raw);
        var comments = Collapse(Comments(raw));

        Assert.Contains("SELECT MENU_ID, MENU_NOMBRE, MENU_PADRE, MENU_PATH, MENU_ESTADO, MENU_SISTEMA FROM TARIFICADOR.AUGE_MENU WHERE MENU_ID = 205;", sql);
        Assert.Contains("SELECT COUNT(*) AS ASIGNACIONES_205_ACTIVAS FROM TARIFICADOR.AUGE_USUAMENU WHERE MENU_ID = 205 AND USME_ESTADO = 1;", sql);
        Assert.Contains("Verificacion", comments);
        Assert.Contains(Collapse(Rollback), comments);
        Assert.Contains("-- COMMIT;", comments);
        Assert.Contains("opcional", comments, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("T9", comments);
        Assert.Contains("Ejecutar conectado como TARIFICADOR_ADMIN", Collapse(Comments(raw).Replace("--", " ")));
    }

    [Fact]
    public void DbeaverVersion_HasTheSameUpdateAndCommit_AsPlainStatements()
    {
        var raw = File.ReadAllText(Path.Combine(Folder, "dbeaver", DbeaverScript));
        var sql = Executable(raw);

        Assert.Contains(Update, sql);
        Assert.Contains("COMMIT;", sql);
        Assert.Single(Regex.Matches(sql, @"\bUPDATE\b"));
        Assert.Contains("Version DBeaver de ../" + Script, Collapse(raw));
    }

    [Fact]
    public void Readme_ListsTheOptionalStepAfterTheRolesMenu()
    {
        var order = Section(Raw("README.md"), "## Orden de ejecución");

        var roles = order.IndexOf("F1-T2b-MENU_ROLES.sql", StringComparison.Ordinal);
        var step = order.IndexOf(Script, StringComparison.Ordinal);
        Assert.True(roles >= 0 && step > roles, "README: the T9 step must come after F1-T2b-MENU_ROLES.sql");
        var line = order[(order.LastIndexOf('\n', step) + 1)..order.IndexOf('\n', step)];
        Assert.Contains("pcional", line);
        Assert.Contains("MENU_ESTADO = 0", line);
    }

    // Append only: the script has not run anywhere, so it is a new Pendiente step 6 and no run row; steps 1-5 stay.
    [Fact]
    public void Bitacora_AddsThePendingStep_WithoutARunRow()
    {
        var bitacora = Raw("BITACORA-BD.md");
        var pending = Section(bitacora, "## Pendiente").Split('\n');

        var step = Assert.Single(pending, line => line.StartsWith("6. ", StringComparison.Ordinal));
        Assert.Contains(Script, step);
        Assert.Contains($"dbeaver/{DbeaverScript}", step);
        Assert.Contains("TARIFICADOR_ADMIN", step);
        foreach (var number in new[] { "1. ", "2. ", "3. ", "4. ", "5. " })
        {
            Assert.Single(pending, line => line.StartsWith(number, StringComparison.Ordinal));
        }

        Assert.DoesNotContain(bitacora.Split('\n'), line => line.StartsWith("| 2026-", StringComparison.Ordinal) && line.Contains(Script, StringComparison.Ordinal));
    }
}
