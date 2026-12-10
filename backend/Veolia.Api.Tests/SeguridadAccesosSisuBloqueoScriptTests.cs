using System.Text.RegularExpressions;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/politica-clave-parametrizable.md T2 (S4, S5). The versioned script (never executed by the tests) adds the
/// per-user lockout state to TARIFICADOR.AUGE_SISUSUARIO, like the F5/F6/F8 columns of that table: the consecutive failed
/// password counter SISU_INTENTOS_FALLIDOS (NUMBER(2) DEFAULT 0 NOT NULL, CHECK >= 0), the locked flag SISU_BLOQUEADO
/// (NUMBER(1) DEFAULT 0 NOT NULL, CHECK 0/1) and the lock date SISU_FECHA_BLOQUEO (DATE, nullable), idempotently. Nobody
/// starts locked (defaults), so there is no data step. Same statements in the single-statement DBeaver version. The deploy
/// guide lists it and gives the emergency SQL to unlock an account when no administrator can sign in (S5).
/// </summary>
public sealed class SeguridadAccesosSisuBloqueoScriptTests
{
    private const string Script = "F9-T2-SISU_BLOQUEO.sql";
    private const string DbeaverScript = "F9-T2-SISU_BLOQUEO.dbeaver.sql";

    private const string AddIntentos = "ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD (SISU_INTENTOS_FALLIDOS NUMBER(2,0) DEFAULT 0 NOT NULL)";
    private const string AddBloqueado = "ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD (SISU_BLOQUEADO NUMBER(1,0) DEFAULT 0 NOT NULL)";
    private const string AddFecha = "ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD (SISU_FECHA_BLOQUEO DATE)";
    private const string CheckIntentos = "ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD CONSTRAINT CK_SISU_INTENTOS_FALLIDOS CHECK (SISU_INTENTOS_FALLIDOS >= 0)";
    private const string CheckBloqueado = "ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD CONSTRAINT CK_SISU_BLOQUEADO CHECK (SISU_BLOQUEADO IN (0, 1))";

    // docs/deployment-iis.md: the SQL a DBA runs when no administrator can sign in to unlock anyone.
    private const string EmergencyUnlock = "UPDATE TARIFICADOR.AUGE_SISUSUARIO SET SISU_BLOQUEADO = 0, SISU_INTENTOS_FALLIDOS = 0, SISU_FECHA_BLOQUEO = NULL WHERE LOWER(SISU_CORREO) = LOWER('<correo>'); COMMIT;";

    private static string Folder => Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Veolia.Api", "Database", "SeguridadAccesos");

    private static string Raw(string name) => File.ReadAllText(Path.Combine(Folder, name));

    private static string RawDbeaver() => File.ReadAllText(Path.Combine(Folder, "dbeaver", DbeaverScript));

    private static string RawDeploymentGuide() => File.ReadAllText(Path.Combine(Folder, "..", "..", "..", "..", "docs", "deployment-iis.md"));

    private static string Source(string relative) => File.ReadAllText(Path.Combine(Folder, "..", "..", relative));

    private static string Collapse(string text) => Regex.Replace(text, @"\s+", " ");

    // What SQL Developer / DBeaver run: line comments removed, whitespace collapsed.
    private static string Executable(string text) => Collapse(Regex.Replace(text, @"--[^\n]*", " "));

    private static string Sql() => Executable(Raw(Script));

    private static string Dbeaver() => Executable(RawDbeaver());

    private static string Comments(string text) => string.Join("\n",
        text.Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith("--", StringComparison.Ordinal)));

    private static string Prose(string text) => Collapse(Comments(text).Replace("--", " "));

    private static string Section(string text, string heading)
    {
        var start = text.IndexOf(heading, StringComparison.Ordinal);
        Assert.True(start >= 0, $"missing '{heading}' section");
        var next = text.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        return text[start..(next < 0 ? text.Length : next)];
    }

    // A "### " subsection of the deploy guide, up to the next heading of any level.
    private static string Subsection(string text, string heading)
    {
        var start = text.IndexOf(heading, StringComparison.Ordinal);
        Assert.True(start >= 0, $"missing '{heading}' section");
        var next = text.IndexOf("\n#", start + 1, StringComparison.Ordinal);
        return text[start..(next < 0 ? text.Length : next)];
    }

    [Fact]
    public void Scripts_Exist_InTheSeguridadAccesosFolder_AndItsDbeaverFolder()
    {
        Assert.True(File.Exists(Path.Combine(Folder, Script)), $"{Script} missing");
        Assert.True(File.Exists(Path.Combine(Folder, "dbeaver", DbeaverScript)), $"dbeaver/{DbeaverScript} missing");
    }

    // S4: counter and flag NOT NULL with default 0 (every existing and new user starts unlocked), lock date nullable;
    // each column and constraint only when missing, so the script can be repeated.
    [Fact]
    public void Main_AddsTheLockoutColumns_Idempotently_AfterTheDdlLockTimeout()
    {
        var sql = Sql();

        Assert.Contains("WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;", sql);
        foreach (var column in new[] { "SISU_INTENTOS_FALLIDOS", "SISU_BLOQUEADO", "SISU_FECHA_BLOQUEO" })
        {
            Assert.Contains($"FROM ALL_TAB_COLUMNS WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO' AND COLUMN_NAME = '{column}'", sql);
            Assert.Contains($"COMMENT ON COLUMN TARIFICADOR.AUGE_SISUSUARIO.{column} IS", sql);
        }

        foreach (var constraint in new[] { "CK_SISU_INTENTOS_FALLIDOS", "CK_SISU_BLOQUEADO" })
        {
            Assert.Contains($"FROM ALL_CONSTRAINTS WHERE OWNER = 'TARIFICADOR' AND CONSTRAINT_NAME = '{constraint}'", sql);
        }

        foreach (var statement in new[] { AddIntentos, AddBloqueado, AddFecha, CheckIntentos, CheckBloqueado })
        {
            Assert.Contains($"EXECUTE IMMEDIATE '{statement}';", sql);
        }

        Assert.Contains("ya existia; no se modifico.", sql);
        Assert.Contains("Idempotente", Prose(Raw(Script)));
    }

    // Defaults leave everyone unlocked: no data step, nothing else touched, no grant or synonym (TARIFICADOR owns the table).
    [Fact]
    public void NoDataStep_NoGrantsOrSynonyms_InBothVersions()
    {
        foreach (var sql in new[] { Sql(), Dbeaver() })
        {
            Assert.DoesNotMatch(@"\b(UPDATE|INSERT INTO|DELETE FROM|MERGE INTO|TRUNCATE|DROP|REVOKE|GRANT)\b", sql);
            Assert.DoesNotContain("SYNONYM", sql);
            Assert.DoesNotContain("VEOLIA_SEG", sql);
        }
    }

    // Every lockout column the API reads or writes is added by this script (login, lists, unlock).
    [Fact]
    public void EveryLockoutColumnTheApiUses_IsAddedByTheScript()
    {
        var code = string.Join("\n", new[]
        {
            Path.Combine("Modules", "Auth", "Login", "CuentaBloqueo.cs"),
            Path.Combine("Modules", "Auth", "Login", "LoginRepository.cs"),
            Path.Combine("Modules", "Auth", "Usuarios", "UsuarioEscritura.cs"),
            Path.Combine("Modules", "Auth", "Usuarios", "UsuariosRepository.cs"),
            Path.Combine("Modules", "Auth", "SuperAdmin", "SuperAdminPerfilRepository.cs"),
        }.Select(Source));
        var used = Regex.Matches(code, @"\bSISU_(?:INTENTOS_FALLIDOS|BLOQUEADO|FECHA_BLOQUEO)\b").Select(m => m.Value).Distinct().Order(StringComparer.Ordinal).ToList();

        Assert.Equal(["SISU_BLOQUEADO", "SISU_FECHA_BLOQUEO", "SISU_INTENTOS_FALLIDOS"], used);
        var sql = Sql();
        foreach (var column in used)
        {
            Assert.Contains($"ADD ({column} ", sql);
        }
    }

    [Fact]
    public void Verification_ChecksColumnsConstraintsAndLockedUsers_InBothVersions()
    {
        foreach (var sql in new[] { Sql(), Dbeaver() })
        {
            Assert.Contains("SELECT COLUMN_NAME, DATA_TYPE, DATA_PRECISION, NULLABLE, DATA_DEFAULT FROM ALL_TAB_COLUMNS WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO' "
                + "AND COLUMN_NAME IN ('SISU_INTENTOS_FALLIDOS', 'SISU_BLOQUEADO', 'SISU_FECHA_BLOQUEO') ORDER BY COLUMN_NAME;", sql);
            Assert.Contains("SELECT CONSTRAINT_NAME, STATUS FROM ALL_CONSTRAINTS WHERE OWNER = 'TARIFICADOR' AND CONSTRAINT_NAME IN ('CK_SISU_INTENTOS_FALLIDOS', 'CK_SISU_BLOQUEADO') ORDER BY CONSTRAINT_NAME;", sql);
            Assert.Contains("SELECT SISU_BLOQUEADO, COUNT(*) AS USUARIOS FROM TARIFICADOR.AUGE_SISUSUARIO GROUP BY SISU_BLOQUEADO ORDER BY SISU_BLOQUEADO;", sql);
        }
    }

    [Fact]
    public void Rollback_IsCommented_ConstraintsThenColumns_AfterTheApi()
    {
        var comments = Comments(Raw(Script));
        var intentos = comments.IndexOf("-- ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO DROP CONSTRAINT CK_SISU_INTENTOS_FALLIDOS;", StringComparison.Ordinal);
        var bloqueado = comments.IndexOf("-- ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO DROP CONSTRAINT CK_SISU_BLOQUEADO;", StringComparison.Ordinal);
        var columns = comments.IndexOf("-- ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO DROP (SISU_INTENTOS_FALLIDOS, SISU_BLOQUEADO, SISU_FECHA_BLOQUEO);", StringComparison.Ordinal);

        Assert.True(intentos >= 0 && bloqueado > intentos && columns > bloqueado, "rollback: constraints, then columns");
        Assert.Contains("revertir primero la API", Prose(Raw(Script)));
    }

    // Deployment: without the columns the new API logs in without lockout (warned once); with them it enforces it.
    [Fact]
    public void Header_ExplainsTheDeploymentAndTheEmergencyUnlock_InBothVersions()
    {
        foreach (var prose in new[] { Prose(Raw(Script)), Prose(RawDbeaver()) })
        {
            Assert.Contains("sin bloqueo por intentos", prose);
            Assert.Contains("docs/deployment-iis.md", prose);
        }

        var main = Prose(Raw(Script));
        Assert.Contains("Ejecutar conectado como TARIFICADOR_ADMIN", main);
        Assert.Contains("Solo manual", main);
    }

    // odd/tasks/politica-clave-parametrizable.md T2b (L7): the script goes BEFORE the API, and every place that explains the
    // deployment says plainly that without it there is no lockout (no "before or after" choice any more).
    [Fact]
    public void Docs_SayTheScriptRunsBeforeTheApi_AndThatWithoutItThereIsNoLockout()
    {
        foreach (var prose in new[] { Prose(Raw(Script)), Prose(RawDbeaver()) })
        {
            Assert.Contains("ANTES de desplegar la API", prose);
            Assert.Contains("NO HAY BLOQUEO por intentos fallidos", prose);
            Assert.DoesNotContain("antes o despues", prose);
        }

        var order = Section(Raw("README.md"), "## Orden de ejecución");
        var paso = order[order.IndexOf($"15. `{Script}`", StringComparison.Ordinal)..];
        Assert.Contains("**antes** de desplegar la API", paso);
        Assert.Contains("**no hay bloqueo** por intentos fallidos", paso);
        Assert.DoesNotContain("antes o después", paso);

        var guide = RawDeploymentGuide();
        var row = Assert.Single(guide.Split('\n'), line => line.StartsWith($"| 15 | `{Script}` |", StringComparison.Ordinal));
        var bullet = Assert.Single(guide.Split('\n'), line => line.StartsWith("- Without the F9-T2 lockout columns", StringComparison.Ordinal));
        foreach (var texto in new[] { row, bullet })
        {
            Assert.Contains("**before** deploying the API", texto);
            Assert.Contains("there is **no lockout**", texto);
        }
    }

    [Fact]
    public void DbeaverVersion_HasTheStandardHeader_TheSameDdl_AndChecksBeforeTheFirstChange()
    {
        var raw = RawDbeaver();
        var sql = Dbeaver();

        Assert.Equal("-- ejecutar cada sentencia por separado con Cmd/Ctrl+Enter; en el diálogo de :OLD elegir Ignore", raw.Split('\n')[0].TrimEnd('\r'));
        Assert.Contains($"Version DBeaver de ../{Script}", Collapse(raw));
        Assert.Contains("ORA-01430", raw);
        Assert.Contains("ORA-02264", raw);
        Assert.Contains("ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;", sql);
        foreach (var statement in new[] { AddIntentos, AddBloqueado, AddFecha, CheckIntentos, CheckBloqueado })
        {
            Assert.Contains($"{statement};", sql);
        }

        var check = sql.IndexOf("SELECT COLUMN_NAME FROM ALL_TAB_COLUMNS WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO' "
            + "AND COLUMN_NAME IN ('SISU_INTENTOS_FALLIDOS', 'SISU_BLOQUEADO', 'SISU_FECHA_BLOQUEO');", StringComparison.Ordinal);
        Assert.True(check >= 0 && sql.IndexOf("ALTER TABLE", StringComparison.Ordinal) > check, "DBeaver: the pre-check must precede the first ALTER TABLE");
    }

    [Fact]
    public void Readme_ListsTheScriptAfterTheF9T1Step_AsATarificadorTableChange()
    {
        var readme = Raw("README.md");
        var order = Section(readme, "## Orden de ejecución");

        var previous = order.IndexOf("`F9-T1-POLITICACLAVE_CANTIDADES.sql`", StringComparison.Ordinal);
        var step = order.IndexOf($"`{Script}`", StringComparison.Ordinal);
        Assert.True(previous >= 0 && step > previous, "README: the F9-T2 step must follow step 14");
        Assert.Matches($@"(?m)^15\. `{Regex.Escape(Script)}`: .*SISU_BLOQUEADO", order);
        Assert.Contains($"dbeaver/{DbeaverScript}", order);
        Assert.Contains("sin bloqueo por intentos", order[step..]);
        Assert.Contains("docs/deployment-iis.md", order[step..]);

        var general = Assert.Single(readme.Split('\n'), line => line.StartsWith("- Se recomienda ejecutarlos fuera del horario laboral", StringComparison.Ordinal));
        Assert.Contains($"`{Script}`", general);
    }

    [Fact]
    public void DeploymentGuide_ListsTheScriptAsRow15_AndGivesTheEmergencyUnlockSql()
    {
        var guide = RawDeploymentGuide();

        var row = Assert.Single(guide.Split('\n'), line => line.StartsWith($"| 15 | `{Script}` |", StringComparison.Ordinal));
        Assert.Contains("without lockout", row);
        var scripts = Subsection(guide, "### 3. Oracle scripts on the production database");
        Assert.Contains("| 15 |", scripts);

        var emergency = Subsection(guide, "### 7. Emergency: unlock an account when no administrator can sign in");
        Assert.Contains(EmergencyUnlock, Collapse(emergency));
        Assert.Contains("TARIFICADOR_ADMIN", emergency);
        Assert.Contains("BITACORA-BD.md", emergency);
        Assert.Contains("audit", emergency);
    }

    // Run on the test database on 2026-12-09 (DBeaver statements): one run row with the verification results, after the
    // F9-T1 run, and the Pendiente step 10 struck through and marked done.
    [Fact]
    public void Bitacora_RecordsTheRun_AndMarksThePendingStepDone()
    {
        var bitacora = Raw("BITACORA-BD.md");
        var pending = Section(bitacora, "## Pendiente").Split('\n');

        var step = Assert.Single(pending, line => line.StartsWith("10. ", StringComparison.Ordinal));
        Assert.StartsWith("10. ~~", step);
        Assert.Contains(Script, step);
        Assert.Contains($"dbeaver/{DbeaverScript}", step);
        Assert.Contains("TARIFICADOR_ADMIN", step);
        Assert.Contains("Hecho el 2026-12-09", step);
        Assert.DoesNotContain("pendiente de ejecutar", step);

        var rows = bitacora.Split('\n').Where(line => line.StartsWith("| 2026-", StringComparison.Ordinal)).ToList();
        var run = Assert.Single(rows, line => line.Contains(Script, StringComparison.Ordinal));
        Assert.StartsWith("| 2026-12-09 | `192.168.13.35:1521` | TARIFICADOR_ADMIN |", run);
        Assert.Contains($"dbeaver/{DbeaverScript}", run);
        foreach (var name in new[] { "SISU_INTENTOS_FALLIDOS", "SISU_BLOQUEADO", "SISU_FECHA_BLOQUEO", "CK_SISU_INTENTOS_FALLIDOS", "CK_SISU_BLOQUEADO", "ENABLED" })
        {
            Assert.Contains(name, run);
        }

        var politicaRun = rows.FindIndex(line => line.Contains("F9-T1-POLITICACLAVE_CANTIDADES.sql", StringComparison.Ordinal));
        Assert.True(politicaRun >= 0, "F9-T1-POLITICACLAVE_CANTIDADES run row missing");
        Assert.True(rows.IndexOf(run) > politicaRun, "F9-T2-SISU_BLOQUEO run row must come after the F9-T1 row");
    }
}
