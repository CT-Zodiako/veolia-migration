using System.Text.RegularExpressions;
using Veolia.Api.Modules.Auth.SegundoFactor;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/doble-factor-por-usuario.md T1 (S2, S3). The versioned script (never executed by the tests) adds the
/// per-user second-factor flag TARIFICADOR.AUGE_SISUSUARIO.SISU_DOBLEFACTOR, NUMBER(1) DEFAULT 0 NOT NULL with a
/// CHECK (0, 1), idempotently like F6-T1-SISU_SUPERADMIN.sql (S2: off for new and existing users), and then turns it
/// on only for the users whose second factor is already ACTIVO (VEOLIA_SEG.AUGE_SEGUNDOFACTOR.SEFA_ESTADO = 1, S3),
/// with an explicit COMMIT. Same statements in the single-statement DBeaver version.
/// </summary>
public sealed class SeguridadAccesosDobleFactorUsuarioScriptTests
{
    private const string Script = "F8-T1-SISU_DOBLEFACTOR.sql";
    private const string DbeaverScript = "F8-T1-SISU_DOBLEFACTOR.dbeaver.sql";

    private const string AddColumn = "ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD (SISU_DOBLEFACTOR NUMBER(1,0) DEFAULT 0 NOT NULL)";
    private const string AddCheck = "ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD CONSTRAINT CK_SISU_DOBLEFACTOR CHECK (SISU_DOBLEFACTOR IN (0, 1))";
    private const string ActivosExist = "EXISTS (SELECT 1 FROM VEOLIA_SEG.AUGE_SEGUNDOFACTOR s WHERE s.SISU_ID = u.SISU_ID AND s.SEFA_ESTADO = 1)";
    private const string Update = "UPDATE TARIFICADOR.AUGE_SISUSUARIO u SET u.SISU_DOBLEFACTOR = 1 WHERE u.SISU_DOBLEFACTOR = 0 AND " + ActivosExist + ";";

    private static string Folder => Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Veolia.Api", "Database", "SeguridadAccesos");

    private static string Raw(string name) => File.ReadAllText(Path.Combine(Folder, name));

    private static string RawDbeaver() => File.ReadAllText(Path.Combine(Folder, "dbeaver", DbeaverScript));

    // Repository root is four levels above Folder (backend/Veolia.Api/Database/SeguridadAccesos).
    private static string RawDeploymentGuide() => File.ReadAllText(Path.Combine(Folder, "..", "..", "..", "..", "docs", "deployment-iis.md"));

    // A "### " subsection of the deploy guide, up to the next heading of any level.
    private static string Subsection(string text, string heading)
    {
        var start = text.IndexOf(heading, StringComparison.Ordinal);
        Assert.True(start >= 0, $"missing '{heading}' section");
        var next = text.IndexOf("\n#", start + 1, StringComparison.Ordinal);
        return text[start..(next < 0 ? text.Length : next)];
    }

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

    // S2: NUMBER(1) DEFAULT 0 NOT NULL fills every existing row with 0 and every new user gets 0; CHECK (0, 1).
    // Idempotent like F6-T1-SISU_SUPERADMIN.sql: column and constraint only when missing, comment repeatable.
    [Fact]
    public void Main_AddsTheFlagOffByDefault_Idempotently_AfterTheDdlLockTimeout()
    {
        var sql = Sql();

        Assert.Contains("WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;", sql);
        Assert.Contains("FROM ALL_TAB_COLUMNS WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO' AND COLUMN_NAME = 'SISU_DOBLEFACTOR'", sql);
        Assert.Contains("FROM ALL_CONSTRAINTS WHERE OWNER = 'TARIFICADOR' AND CONSTRAINT_NAME = 'CK_SISU_DOBLEFACTOR'", sql);
        Assert.Contains($"EXECUTE IMMEDIATE '{AddColumn}';", sql);
        Assert.Contains($"EXECUTE IMMEDIATE '{AddCheck}';", sql);
        Assert.Contains("COMMENT ON COLUMN TARIFICADOR.AUGE_SISUSUARIO.SISU_DOBLEFACTOR IS", sql);
        Assert.Contains("ya existia; no se modifico.", sql);

        var prose = Prose(Raw(Script));
        Assert.Contains("Idempotente", prose);
        Assert.Contains("usuarios nuevos", prose);
    }

    // S3 needs the enrolment table: the script fails before any change when VEOLIA_SEG.AUGE_SEGUNDOFACTOR is missing.
    [Fact]
    public void Main_ChecksTheSecondFactorTableBeforeTheFirstChange()
    {
        var sql = Sql();

        var check = sql.IndexOf("FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_SEGUNDOFACTOR'", StringComparison.Ordinal);
        var error = sql.IndexOf("RAISE_APPLICATION_ERROR(-20320,", StringComparison.Ordinal);
        var firstChange = sql.IndexOf("EXECUTE IMMEDIATE", StringComparison.Ordinal);
        Assert.True(check >= 0 && error > check && firstChange > error, "the AUGE_SEGUNDOFACTOR check must precede the first EXECUTE IMMEDIATE");
        Assert.Contains("F3-T2-SEGUNDO_FACTOR.sql", sql[error..firstChange]);
    }

    // S3: only users with an ACTIVO enrolment (SEFA_ESTADO = 1) get the flag; rerunnable (only rows still at 0), after
    // the column exists (outside the block) and followed by an explicit COMMIT. Nothing else is changed.
    [Fact]
    public void DataStep_TurnsOnOnlyActiveEnrolments_ThenCommits_InBothVersions()
    {
        foreach (var sql in new[] { Sql(), Dbeaver() })
        {
            Assert.Single(Regex.Matches(sql, @"\bUPDATE\b"));
            var update = sql.IndexOf(Update, StringComparison.Ordinal);
            Assert.True(update >= 0, $"missing '{Update}'");
            Assert.True(update > sql.LastIndexOf("ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD", StringComparison.Ordinal), "the UPDATE must follow the DDL");
            Assert.Matches(@"^ COMMIT;", sql[(update + Update.Length)..]);
            Assert.DoesNotMatch(@"\b(INSERT INTO|DELETE FROM|MERGE INTO|TRUNCATE|DROP|REVOKE)\b", sql);
        }

        Assert.True(Sql().IndexOf(Update, StringComparison.Ordinal) > Sql().IndexOf("END; /", StringComparison.Ordinal), "the UPDATE runs after the PL/SQL block");
        var prose = Prose(Raw(Script));
        Assert.Contains("COMMIT", prose);
        Assert.Contains("SEFA_ESTADO = 1", prose);
    }

    // T1b R3-001: the S3 predicate is the value F3 defines as "activo" (CK_SEFA_ESTADO and the SEFA_ESTADO column comment)
    // and the one the API reads as Activo (SegundoFactorFila.EstadoActivo): a different encoding fails here.
    [Fact]
    public void DataStep_ActiveValue_IsTheF3AndApiDefinitionOfActivo_InBothVersions()
    {
        var f3 = Executable(Raw("F3-T2-SEGUNDO_FACTOR.sql"));
        Assert.Contains("CONSTRAINT CK_SEFA_ESTADO CHECK (SEFA_ESTADO IN (0, 1))", f3);
        var definition = Regex.Match(f3, @"COMMENT ON COLUMN VEOLIA_SEG\.AUGE_SEGUNDOFACTOR\.SEFA_ESTADO IS '(\d) = pendiente de confirmar, (\d) = activo");
        Assert.True(definition.Success, "F3: the SEFA_ESTADO comment must define pendiente and activo");
        Assert.Equal(SegundoFactorFila.EstadoPendiente, int.Parse(definition.Groups[1].Value));
        Assert.Equal(SegundoFactorFila.EstadoActivo, int.Parse(definition.Groups[2].Value));

        foreach (var sql in new[] { Sql(), Dbeaver() })
        {
            // Pre-check, UPDATE and verification 4.
            var values = Regex.Matches(sql, @"\bSEFA_ESTADO\s*=\s*(\d+)").Select(m => int.Parse(m.Groups[1].Value)).ToList();
            Assert.Equal(3, values.Count);
            Assert.All(values, value => Assert.Equal(SegundoFactorFila.EstadoActivo, value));
        }
    }

    // T1b R3-002: DDL_LOCK_TIMEOUT bounds only the ALTER TABLE; the UPDATE is DML and waits on row locks without limit.
    [Fact]
    public void UpdateRowLockWait_IsDocumented_InBothVersionsAndTheReadme()
    {
        foreach (var prose in new[] { Prose(Raw(Script)), Prose(RawDbeaver()) })
        {
            Assert.Contains("DDL_LOCK_TIMEOUT no limita la espera del UPDATE", prose);
            Assert.Contains("login en curso", prose);
            Assert.Contains("No interrumpirlo a la mitad", prose);
        }

        var readme = Raw("README.md");
        var general = Assert.Single(readme.Split('\n'), line => line.StartsWith("- Se recomienda ejecutarlos fuera del horario laboral", StringComparison.Ordinal));
        Assert.Contains("sus `ALTER TABLE` esperan hasta 30 segundos", general);
        Assert.Contains("`DDL_LOCK_TIMEOUT` no limita la espera del `UPDATE` de `F8-T1-SISU_DOBLEFACTOR.sql`", general);
        Assert.Contains("login en curso", general);

        var step = Section(readme, "## Orden de ejecución");
        step = step[step.IndexOf($"13. `{Script}`", StringComparison.Ordinal)..];
        Assert.DoesNotContain("Fuera del horario laboral (`DDL_LOCK_TIMEOUT = 30`, ORA-00054).", step);
        Assert.Contains("no lo interrumpa a la mitad", step);
    }

    // The column lives in TARIFICADOR's own table: no grant, no synonym.
    [Fact]
    public void NoGrantsOrSynonyms_InBothVersions()
    {
        foreach (var sql in new[] { Sql(), Dbeaver() })
        {
            Assert.DoesNotMatch(@"\bGRANT\b", sql);
            Assert.DoesNotContain("SYNONYM", sql);
        }
    }

    [Fact]
    public void Verification_ChecksColumnConstraintCountsAndMismatches_InBothVersions()
    {
        foreach (var sql in new[] { Sql(), Dbeaver() })
        {
            Assert.Contains("SELECT COLUMN_NAME, DATA_TYPE, DATA_PRECISION, NULLABLE, DATA_DEFAULT FROM ALL_TAB_COLUMNS WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO' AND COLUMN_NAME = 'SISU_DOBLEFACTOR';", sql);
            Assert.Contains("SELECT CONSTRAINT_NAME, STATUS FROM ALL_CONSTRAINTS WHERE OWNER = 'TARIFICADOR' AND CONSTRAINT_NAME = 'CK_SISU_DOBLEFACTOR';", sql);
            Assert.Contains("SELECT SISU_DOBLEFACTOR, COUNT(*) AS USUARIOS FROM TARIFICADOR.AUGE_SISUSUARIO GROUP BY SISU_DOBLEFACTOR ORDER BY SISU_DOBLEFACTOR;", sql);
            Assert.Contains("FROM TARIFICADOR.AUGE_SISUSUARIO u LEFT JOIN VEOLIA_SEG.AUGE_SEGUNDOFACTOR s ON s.SISU_ID = u.SISU_ID AND s.SEFA_ESTADO = 1 "
                + "WHERE (u.SISU_DOBLEFACTOR = 1 AND s.SISU_ID IS NULL) OR (u.SISU_DOBLEFACTOR = 0 AND s.SISU_ID IS NOT NULL)", sql);
        }
    }

    [Fact]
    public void Rollback_IsCommented_ConstraintThenColumn()
    {
        var comments = Comments(Raw(Script));
        var constraint = comments.IndexOf("-- ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO DROP CONSTRAINT CK_SISU_DOBLEFACTOR;", StringComparison.Ordinal);
        var column = comments.IndexOf("-- ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO DROP COLUMN SISU_DOBLEFACTOR;", StringComparison.Ordinal);

        Assert.True(constraint >= 0 && column > constraint, "rollback: drop the constraint, then the column");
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
        Assert.Contains($"{AddColumn};", sql);
        Assert.Contains($"{AddCheck};", sql);
        var check = sql.IndexOf("SELECT TABLE_NAME FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_SEGUNDOFACTOR';", StringComparison.Ordinal);
        Assert.True(check >= 0 && sql.IndexOf("ALTER TABLE", StringComparison.Ordinal) > check, "DBeaver: the AUGE_SEGUNDOFACTOR check must precede the first ALTER TABLE");
    }

    [Fact]
    public void Readme_ListsTheScriptAfterApiKeys_AndItsError()
    {
        var readme = Raw("README.md");
        var order = Section(readme, "## Orden de ejecución");

        var previous = order.IndexOf("`F7-T2-APIKEYS.sql`", StringComparison.Ordinal);
        var step = order.IndexOf($"`{Script}`", StringComparison.Ordinal);
        Assert.True(previous >= 0 && step > previous, "README: the F8 step must follow step 12");
        Assert.Matches($@"(?m)^13\. `{Regex.Escape(Script)}`: .*SISU_DOBLEFACTOR", order);
        Assert.Contains($"dbeaver/{DbeaverScript}", order);
        Assert.Contains("COMMIT", order);

        var errors = Section(readme, "## Si aparece un error ORA-");
        Assert.Matches(@"(?m)^\| (?:[^|\n]*, )?ORA-20320[ ,|]", errors);
    }

    // T5 (S6; review R3-001/R4-001/R4-002 on T2): from T2 on, every login SELECTs SISU_DOBLEFACTOR, so the script goes
    // first, then API and frontend together (new validate-credentials shape for flag-0 users), and the column rollback
    // is unsafe while that API is live.
    [Fact]
    public void DeploymentOrder_ScriptThenApiAndFrontend_AndRollbackAfterTheApi_InReadmeAndBothVersions()
    {
        var order = Section(Raw("README.md"), "## Orden de ejecución");
        var start = order.IndexOf($"13. `{Script}`", StringComparison.Ordinal);
        Assert.True(start >= 0, "README: missing step 13");
        var end = order.IndexOf("\n\n", start, StringComparison.Ordinal);
        var step = order[start..(end < 0 ? order.Length : end)];

        Assert.Contains("cada login lee `SISU_DOBLEFACTOR`", step);
        Assert.Contains("ORA-00904", step);
        Assert.Contains("Orden: primero este script, después la API y el frontend juntos", step);
        Assert.Contains("`segundoFactor.requerido: false`", step);
        Assert.Contains("no es segura mientras esa API esté desplegada: revierta primero la API", step);
        Assert.DoesNotContain("(la reversión es borrar la columna)", step);

        foreach (var prose in new[] { Prose(Raw(Script)), Prose(RawDbeaver()) })
        {
            Assert.Contains("cada login lee SISU_DOBLEFACTOR", prose);
            Assert.Contains("ORA-00904", prose);
            Assert.Contains("Orden: primero este script, despues la API y el frontend juntos", prose);
            Assert.Contains("revertir primero la API", prose);
        }
    }

    // Native review R3-001 of T4a: the deploy guide (docs/deployment-iis.md) keeps the same F8 ordering note as the README:
    // row 13 (script, then API and frontend together; ORA-00904; the new validate-credentials shape), the ORA-00904 bullet of
    // section 3, and the rollback rule "never revert F8 while the API is live" of section 6.
    [Fact]
    public void DeploymentGuide_KeepsTheF8OrderingNote_Row13_Ora00904Bullet_AndRollbackRule()
    {
        var guide = RawDeploymentGuide();

        var row = Assert.Single(guide.Split('\n'), line => line.StartsWith($"| 13 | `{Script}` |", StringComparison.Ordinal));
        Assert.Contains("**Order: this script, then the API and frontend together.**", row);
        Assert.Contains("every login fails (ORA-00904)", row);
        Assert.Contains("`segundoFactor.requerido: false`", row);

        var scripts = Subsection(guide, "### 3. Oracle scripts on the production database");
        Assert.Contains("- Without the F8 column `SISU_DOBLEFACTOR`, every login fails (ORA-00904): the API reads it on every login.", scripts);
        var row12 = scripts.IndexOf("| 12 |", StringComparison.Ordinal);
        var row13 = scripts.IndexOf("| 13 |", StringComparison.Ordinal);
        Assert.True(row12 >= 0, "section 3: missing row 12");
        Assert.True(row13 >= 0, "section 3: missing row 13");
        Assert.True(row13 > row12, "F8 is row 13, after row 12");

        var after = Subsection(guide, "### 6. After the deployment: checks and rollback");
        Assert.Contains("Never revert F8 (drop `SISU_DOBLEFACTOR`) while the API of this release is live: every login would fail (ORA-00904). Roll back the API and frontend first.", after);
    }

    // T4b (S2, S3, S7): the deploy guide no longer says every user must enroll at the next login; only users with the flag on
    // are asked for the second factor, and after F8 only those already enrolled keep it.
    [Fact]
    public void DeploymentGuide_SaysTheSecondFactorIsPerUser_NotMandatoryForEveryone()
    {
        var guide = RawDeploymentGuide();
        var merge = Subsection(guide, "### 4. Merge: backend and frontend together");
        var after = Subsection(guide, "### 6. After the deployment: checks and rollback");

        Assert.DoesNotContain("mandatory two-factor", merge);
        Assert.DoesNotContain("**Every user** (normal users, admins and superadmins) must enroll", merge);
        Assert.Contains("off by default", merge);
        Assert.Contains("only the users whose two-factor was already active keep it on", merge);
        Assert.Contains("Superadministradores", merge);
        Assert.Contains("deletes the user's enrolment", merge);
        Assert.Contains("sign in with the password only: no code or enrolment step", after);
        Assert.DoesNotContain("sign in with the password, then two-factor enrolment", after);
        Assert.DoesNotContain("check that the second one can sign in and enroll", after);
    }

    // Not run yet: a Pendiente step, no run row (rows are only real executions).
    [Fact]
    public void Bitacora_ListsTheScriptAsPending_WithoutARunRow()
    {
        var bitacora = Raw("BITACORA-BD.md");
        var pending = Section(bitacora, "## Pendiente").Split('\n');

        var step = Assert.Single(pending, line => line.StartsWith("8. ", StringComparison.Ordinal));
        Assert.DoesNotContain("~~", step);
        Assert.Contains(Script, step);
        Assert.Contains($"dbeaver/{DbeaverScript}", step);
        Assert.Contains("TARIFICADOR_ADMIN", step);
        Assert.Contains("COMMIT", step);

        Assert.DoesNotContain(bitacora.Split('\n'), line => line.StartsWith("| 2026-", StringComparison.Ordinal) && line.Contains(Script, StringComparison.Ordinal));
    }
}
