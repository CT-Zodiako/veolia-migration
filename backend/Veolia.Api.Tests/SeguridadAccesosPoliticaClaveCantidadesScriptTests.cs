using System.Text.RegularExpressions;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/politica-clave-parametrizable.md T1 (S1-S3, S4 storage only, S7). The versioned script (never executed by
/// the tests) adds to VEOLIA_SEG.AUGE_POLITICACLAVE the minimum digits, minimum specials and lockout attempts columns
/// (NOT NULL, default 3), moves the POCL_LONGMIN default to 15, adds the S7 CHECK constraints and migrates the existing
/// row to 15/3/3/3 exactly once (POCL_INTENTOS, added last, marks the migration as done), keeping a stricter stored
/// length (GREATEST, T1b). The F2 switches POCL_NUMEROS and POCL_ESPECIAL are kept (set to 1 by the migration and kept
/// in sync by the new API on every save) so the previous API keeps working during the deployment and after an API
/// rollback. Same statements in the single-statement DBeaver version, whose UPDATE guards itself (T1b).
/// </summary>
public sealed class SeguridadAccesosPoliticaClaveCantidadesScriptTests
{
    private const string Script = "F9-T1-POLITICACLAVE_CANTIDADES.sql";
    private const string DbeaverScript = "F9-T1-POLITICACLAVE_CANTIDADES.dbeaver.sql";
    private const string Tabla = "VEOLIA_SEG.AUGE_POLITICACLAVE";

    private const string AddNumeros = "ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE ADD (POCL_MINNUMEROS NUMBER(2,0) DEFAULT 3 NOT NULL)";
    private const string AddEspeciales = "ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE ADD (POCL_MINESPECIALES NUMBER(2,0) DEFAULT 3 NOT NULL)";
    private const string AddIntentos = "ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE ADD (POCL_INTENTOS NUMBER(2,0) DEFAULT 3 NOT NULL)";
    private const string DefaultLongitud = "ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE MODIFY (POCL_LONGMIN DEFAULT 15)";
    // T1b: a stricter stored length is kept (GREATEST), never lowered to 15; the UPDATE only touches the row while
    // POCL_INTENTOS (added after it) does not exist yet, so the DBeaver version guards itself (same statement in both).
    private const string Migracion = "UPDATE VEOLIA_SEG.AUGE_POLITICACLAVE SET POCL_LONGMIN = GREATEST(POCL_LONGMIN, 15), POCL_MINNUMEROS = 3, POCL_MINESPECIALES = 3, POCL_NUMEROS = 1, POCL_ESPECIAL = 1 WHERE POCL_ID = 1 AND NOT EXISTS (SELECT 1 FROM ALL_TAB_COLUMNS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE' AND COLUMN_NAME = 'POCL_INTENTOS')";

    private static readonly string[] Checks =
    [
        "ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE ADD CONSTRAINT CK_POCL_MINNUMEROS CHECK (POCL_MINNUMEROS >= 0)",
        "ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE ADD CONSTRAINT CK_POCL_MINESPECIALES CHECK (POCL_MINESPECIALES >= 0)",
        "ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE ADD CONSTRAINT CK_POCL_INTENTOS CHECK (POCL_INTENTOS BETWEEN 1 AND 10)",
        "ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE ADD CONSTRAINT CK_POCL_CANTIDADES CHECK (POCL_MINNUMEROS + POCL_MINESPECIALES <= POCL_LONGMIN)",
    ];

    private static string Folder => Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Veolia.Api", "Database", "SeguridadAccesos");

    private static string Raw(string name) => File.ReadAllText(Path.Combine(Folder, name));

    private static string RawDbeaver() => File.ReadAllText(Path.Combine(Folder, "dbeaver", DbeaverScript));

    private static string Source(string relative) => File.ReadAllText(Path.Combine(Folder, "..", "..", relative));

    private static string RawDeploymentGuide() => File.ReadAllText(Path.Combine(Folder, "..", "..", "..", "..", "docs", "deployment-iis.md"));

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

    [Fact]
    public void Scripts_Exist_InTheSeguridadAccesosFolder_AndItsDbeaverFolder()
    {
        Assert.True(File.Exists(Path.Combine(Folder, Script)), $"{Script} missing");
        Assert.True(File.Exists(Path.Combine(Folder, "dbeaver", DbeaverScript)), $"dbeaver/{DbeaverScript} missing");
    }

    // S1-S4: three NOT NULL columns with default 3 (Oracle fills the existing row) and the length default moved to 15;
    // each column and constraint only when missing, so the script can be repeated.
    [Fact]
    public void Main_AddsTheColumnsAndDefaults_Idempotently_AfterTheDdlLockTimeout()
    {
        var sql = Sql();

        Assert.Contains("WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;", sql);
        foreach (var column in new[] { "POCL_MINNUMEROS", "POCL_MINESPECIALES", "POCL_INTENTOS" })
        {
            Assert.Contains($"FROM ALL_TAB_COLUMNS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE' AND COLUMN_NAME = '{column}'", sql);
        }

        foreach (var statement in new[] { AddNumeros, AddEspeciales, AddIntentos, DefaultLongitud }.Concat(Checks))
        {
            Assert.Contains($"EXECUTE IMMEDIATE '{statement}';", sql);
        }

        foreach (var constraint in new[] { "CK_POCL_MINNUMEROS", "CK_POCL_MINESPECIALES", "CK_POCL_INTENTOS", "CK_POCL_CANTIDADES" })
        {
            Assert.Contains($"FROM ALL_CONSTRAINTS WHERE OWNER = 'VEOLIA_SEG' AND CONSTRAINT_NAME = '{constraint}'", sql);
        }

        Assert.Contains("ya existia; no se modifico.", sql);
        Assert.Contains("Idempotente", Prose(Raw(Script)));
    }

    // The F2 table must exist: the script fails before any change otherwise.
    [Fact]
    public void Main_ChecksThePolicyTableBeforeTheFirstChange()
    {
        var sql = Sql();

        var check = sql.IndexOf("FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE'", StringComparison.Ordinal);
        var error = sql.IndexOf("RAISE_APPLICATION_ERROR(-20950,", StringComparison.Ordinal);
        var firstChange = sql.IndexOf("EXECUTE IMMEDIATE", StringComparison.Ordinal);
        Assert.True(check >= 0 && error > check && firstChange > error, "the AUGE_POLITICACLAVE check must precede the first EXECUTE IMMEDIATE");
        Assert.Contains("F2-T2-POLITICACLAVE.sql", sql[error..firstChange]);
    }

    // The existing row becomes 15/3/3 (+ attempts 3 by the column default) only on the run that adds POCL_INTENTOS:
    // the UPDATE runs between the two count columns and POCL_INTENTOS, under "POCL_INTENTOS was missing at the start",
    // so a repeat never overwrites a policy a superadmin changed later. It commits before the last ALTER TABLE.
    [Fact]
    public void Migration_RunsOnlyOnTheRunThatAddsTheAttemptsColumn_BeforeAddingIt()
    {
        var sql = Sql();

        var marker = sql.IndexOf("COLUMN_NAME = 'POCL_INTENTOS'", StringComparison.Ordinal);
        var especiales = sql.IndexOf($"EXECUTE IMMEDIATE '{AddEspeciales}';", StringComparison.Ordinal);
        var update = sql.IndexOf($"EXECUTE IMMEDIATE q'[{Migracion}]';", StringComparison.Ordinal);
        var intentos = sql.IndexOf($"EXECUTE IMMEDIATE '{AddIntentos}';", StringComparison.Ordinal);
        Assert.True(marker >= 0 && especiales > marker && update > especiales && intentos > update,
            "order: read the POCL_INTENTOS marker, add the count columns, migrate, then add POCL_INTENTOS");
        Assert.Matches(@"IF v_migrado = 0 THEN EXECUTE IMMEDIATE q'\[UPDATE ", sql);
        Assert.Contains("COMMIT;", sql[update..intentos]);
        Assert.Single(Regex.Matches(sql, @"\bUPDATE VEOLIA_SEG\.AUGE_POLITICACLAVE\b"));
        Assert.DoesNotMatch(@"\b(INSERT INTO|DELETE FROM|MERGE INTO|TRUNCATE|DROP|REVOKE|GRANT)\b", sql);

        var prose = Prose(Raw(Script));
        Assert.Contains("15", prose);
        Assert.Contains("POCL_NUMEROS", prose);
        Assert.Contains("POCL_ESPECIAL", prose);
        Assert.Contains("una sola vez", prose);
    }

    // The F2 switches stay (the previous API reads them during the deployment and after an API rollback); never dropped.
    // T1b: the new API keeps them in sync on every save (1 when the count is above 0), documented in both versions.
    [Fact]
    public void FlagColumns_AreKept_AndDocumentedAsKeptInSyncByTheNewApi()
    {
        foreach (var (raw, sql) in new[] { (Raw(Script), Sql()), (RawDbeaver(), Dbeaver()) })
        {
            Assert.DoesNotContain("DROP (POCL_NUMEROS", sql);
            Assert.DoesNotContain("DROP COLUMN POCL_NUMEROS", sql);
            Assert.Contains("COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_NUMEROS IS 'F2: lo lee la API anterior; la API nueva lo mantiene sincronizado al guardar (1 si POCL_MINNUMEROS > 0).'", sql);
            Assert.Contains("COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_ESPECIAL IS 'F2: lo lee la API anterior; la API nueva lo mantiene sincronizado al guardar (1 si POCL_MINESPECIALES > 0).'", sql);
            Assert.Contains("API anterior", Prose(raw));
            Assert.Contains("los mantiene sincronizados", Prose(raw));
        }
    }

    // T2 (L6 follow-up of T1b): the new API writes the F2 switches on every policy save, so dropping them is only safe
    // together with an API change that stops writing them; the header must not suggest dropping them on its own.
    [Fact]
    public void FlagColumns_CanOnlyBeDroppedWithAnApiChangeThatStopsWritingThem()
    {
        var prose = Prose(Raw(Script));

        Assert.DoesNotContain("cuando ya no haga falta volver a la API anterior", prose);
        Assert.Contains("Solo se pueden borrar junto con un cambio de la API que deje de escribirlos", prose);
        Assert.Contains("guardar la politica fallaria (ORA-00904)", prose);
    }

    // The table-level grants of F2 (SELECT, INSERT, UPDATE) and the synonym already cover new columns.
    [Fact]
    public void NoGrantsOrSynonyms_InBothVersions()
    {
        foreach (var sql in new[] { Sql(), Dbeaver() })
        {
            Assert.DoesNotMatch(@"\bGRANT\b", sql);
            Assert.DoesNotContain("SYNONYM", sql);
        }
    }

    // Every column the repository reads or writes exists in the F2 CREATE TABLE or is added by F9.
    [Fact]
    public void EveryColumnTheRepositoryUses_ExistsInF2OrIsAddedByF9()
    {
        var f2 = Raw("F2-T2-POLITICACLAVE.sql");
        var create = f2[f2.IndexOf($"CREATE TABLE {Tabla} (", StringComparison.Ordinal)..f2.IndexOf("COMMENT ON TABLE", StringComparison.Ordinal)];
        var code = Source(Path.Combine("Modules", "Auth", "Seguridad", "PoliticaClaveRepository.cs"));
        var used = Regex.Matches(code, @"\bPOCL_[A-Z_]+\b").Select(m => m.Value).Distinct().ToList();
        var sql = Sql();

        Assert.Contains("POCL_MINNUMEROS", used);
        Assert.Contains("POCL_MINESPECIALES", used);
        Assert.Contains("POCL_INTENTOS", used);
        // T1b: written (never read) so a rolled-back API enforces what the admin set.
        Assert.Contains("POCL_NUMEROS", used);
        Assert.Contains("POCL_ESPECIAL", used);
        foreach (var column in used)
        {
            Assert.True(Regex.IsMatch(create, $@"\b{column}\s+(NUMBER|VARCHAR2|TIMESTAMP|DATE)") || sql.Contains($"ADD ({column} NUMBER", StringComparison.Ordinal),
                $"{column} is neither in the F2 CREATE TABLE nor added by F9");
        }
    }

    [Fact]
    public void Verification_ChecksColumnsConstraintsAndTheRow_InBothVersions()
    {
        foreach (var sql in new[] { Sql(), Dbeaver() })
        {
            Assert.Contains("SELECT COLUMN_NAME, DATA_TYPE, DATA_PRECISION, NULLABLE, DATA_DEFAULT FROM ALL_TAB_COLUMNS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE' ORDER BY COLUMN_ID;", sql);
            Assert.Contains("SELECT CONSTRAINT_NAME, STATUS, SEARCH_CONDITION FROM ALL_CONSTRAINTS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE' AND CONSTRAINT_NAME LIKE 'CK_POCL%' ORDER BY CONSTRAINT_NAME;", sql);
            Assert.Contains("SELECT POCL_ID, POCL_LONGMIN, POCL_MINNUMEROS, POCL_MINESPECIALES, POCL_INTENTOS, POCL_NUMEROS, POCL_ESPECIAL, POCL_SISU_MOD, POCL_FECHA_MOD FROM VEOLIA_SEG.AUGE_POLITICACLAVE;", sql);
        }
    }

    [Fact]
    public void Rollback_IsCommented_ConstraintsThenColumnsThenDefault()
    {
        var comments = Comments(Raw(Script));
        var constraint = comments.IndexOf("-- ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE DROP CONSTRAINT CK_POCL_CANTIDADES;", StringComparison.Ordinal);
        var columns = comments.IndexOf("-- ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE DROP (POCL_MINNUMEROS, POCL_MINESPECIALES, POCL_INTENTOS);", StringComparison.Ordinal);
        var longitud = comments.IndexOf("-- ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE MODIFY (POCL_LONGMIN DEFAULT 10);", StringComparison.Ordinal);

        Assert.True(constraint >= 0 && columns > constraint && longitud > columns, "rollback: constraints, then columns, then the length default");
        var prose = Prose(Raw(Script));
        Assert.Contains("revertir primero la API", prose);
        // T1b: after an API rollback the previous API enforces the switches the new API kept in sync.
        Assert.Contains("los mantiene sincronizados", prose[prose.IndexOf("Reversion (", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void DbeaverVersion_HasTheStandardHeader_TheSameStatements_AndChecksBeforeTheFirstChange()
    {
        var raw = RawDbeaver();
        var sql = Dbeaver();

        Assert.Equal("-- ejecutar cada sentencia por separado con Cmd/Ctrl+Enter; en el diálogo de :OLD elegir Ignore", raw.Split('\n')[0].TrimEnd('\r'));
        Assert.Contains($"Version DBeaver de ../{Script}", Collapse(raw));
        Assert.Contains("ORA-01430", raw);
        Assert.Contains("ORA-02264", raw);
        Assert.Contains("ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;", sql);

        var check = sql.IndexOf("SELECT TABLE_NAME FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE';", StringComparison.Ordinal);
        var columns = sql.IndexOf("SELECT COLUMN_NAME FROM ALL_TAB_COLUMNS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE' AND COLUMN_NAME IN ('POCL_MINNUMEROS', 'POCL_MINESPECIALES', 'POCL_INTENTOS');", StringComparison.Ordinal);
        Assert.True(check >= 0 && columns > check && sql.IndexOf("ALTER TABLE", StringComparison.Ordinal) > columns, "DBeaver: the checks must precede the first ALTER TABLE");

        var positions = new[] { AddNumeros, AddEspeciales, Migracion, "COMMIT", AddIntentos }
            .Select(statement => sql.IndexOf(statement + ";", StringComparison.Ordinal))
            .ToArray();
        Assert.All(positions, position => Assert.True(position >= 0));
        Assert.Equal(positions.Order(), positions);

        // T1b: the UPDATE guards itself (no manual skip): repeating it once POCL_INTENTOS exists changes no row.
        Assert.Single(Regex.Matches(sql, @"\bUPDATE VEOLIA_SEG\.AUGE_POLITICACLAVE\b"));
        Assert.DoesNotContain("no ejecutar el UPDATE", Prose(raw));
        Assert.DoesNotContain("omitir el UPDATE", Prose(raw));
    }

    [Fact]
    public void Readme_ListsTheScriptAfterTheF8Step_AndItsError()
    {
        var readme = Raw("README.md");
        var order = Section(readme, "## Orden de ejecución");

        var previous = order.IndexOf("`F8-T1-SISU_DOBLEFACTOR.sql`", StringComparison.Ordinal);
        var step = order.IndexOf($"`{Script}`", StringComparison.Ordinal);
        Assert.True(previous >= 0 && step > previous, "README: the F9 step must follow step 13");
        Assert.Matches($@"(?m)^14\. `{Regex.Escape(Script)}`: .*AUGE_POLITICACLAVE", order);
        Assert.Contains($"dbeaver/{DbeaverScript}", order);
        Assert.Contains("15", order[step..]);
        Assert.Contains("ORA-00904", order[step..]);
        // T1b: stricter stored length kept, self-guarded DBeaver UPDATE, flags kept in sync for an API rollback.
        Assert.Contains("si ya era mayor, la conserva", order[step..]);
        Assert.DoesNotContain("omita el `UPDATE`", order[step..]);
        Assert.Contains("los mantiene sincronizados", order[step..]);

        var errors = Section(readme, "## Si aparece un error ORA-");
        Assert.Matches(@"(?m)^\| (?:[^|\n]*, )?ORA-20950[ ,|]", errors);
    }

    [Fact]
    public void DeploymentGuide_ListsTheScriptAsRow14()
    {
        var guide = RawDeploymentGuide();

        var row = Assert.Single(guide.Split('\n'), line => line.StartsWith($"| 14 | `{Script}` |", StringComparison.Ordinal));
        Assert.Contains("15", row);
        Assert.Contains("ORA-00904", row);
        // T1b: a longer stored minimum is kept; the new API keeps the F2 switches in sync for an API rollback.
        Assert.Contains("a longer stored minimum length is kept", row);
        Assert.Contains("keeps the F2 switch columns in sync", row);
    }

    // Run on the test database on 2026-12-09 (DBeaver statements): one run row with the verification results and the
    // Pendiente step 9 struck through and marked done; the stale "omit the UPDATE" note is gone (the UPDATE guards itself).
    [Fact]
    public void Bitacora_RecordsTheRun_AndMarksThePendingStepDone()
    {
        var bitacora = Raw("BITACORA-BD.md");
        var pending = Section(bitacora, "## Pendiente").Split('\n');

        var step = Assert.Single(pending, line => line.StartsWith("9. ", StringComparison.Ordinal));
        Assert.StartsWith("9. ~~", step);
        Assert.Contains(Script, step);
        Assert.Contains($"dbeaver/{DbeaverScript}", step);
        Assert.Contains("TARIFICADOR_ADMIN", step);
        Assert.Contains("Hecho el 2026-12-09", step);
        Assert.DoesNotContain("pendiente de ejecutar", step);
        Assert.DoesNotContain("omita el `UPDATE`", bitacora);

        var run = Assert.Single(bitacora.Split('\n'), line => line.StartsWith("| 2026-", StringComparison.Ordinal) && line.Contains(Script, StringComparison.Ordinal));
        Assert.StartsWith("| 2026-12-09 | `192.168.13.35:1521` | TARIFICADOR_ADMIN |", run);
        Assert.Contains($"dbeaver/{DbeaverScript}", run);
        Assert.Contains("`1 \\| 15 \\| 3 \\| 3 \\| 3 \\| 1 \\| 1`", run);
        Assert.Contains("8 restricciones CK_POCL_", run);
    }
}
