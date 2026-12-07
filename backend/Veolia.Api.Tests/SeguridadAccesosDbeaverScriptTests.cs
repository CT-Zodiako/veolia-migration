using System.Text.RegularExpressions;

namespace Veolia.Api.Tests;

/// <summary>
/// T7 follow-up (odd/tasks/seguridad.md S1-S4, L41-L49): DBeaver ran the main scripts badly when whole (ORA-00922
/// with ALTER SESSION merged into a block, ORA-00933 with several GRANTs at once, PLS-00103 compiling a block), so
/// Database/SeguridadAccesos/dbeaver/ keeps one version per deployment script made only of single plain statements
/// (run one by one with Cmd/Ctrl+Enter): no SQL*Plus commands and no anonymous PL/SQL blocks; the insert-only triggers
/// stay as CREATE OR REPLACE TRIGGER. Each version applies exactly the objects, grants and synonyms of its main script.
/// A separate file holds the 4 AUGE_LOGACCESO column comments still pending on the test database (L45).
/// </summary>
public sealed class SeguridadAccesosDbeaverScriptTests
{
    private const string Header = "-- ejecutar cada sentencia por separado con Cmd/Ctrl+Enter; en el diálogo de :OLD elegir Ignore";
    private const string LogAcceso = "F4-T3-LOGACCESO.sql";
    private const string Menu = "F2-T2-MENU_MODULO_SEGURIDAD.sql";
    private const string Fechas = "F5-T4-SISU_FECHAS.sql";
    private const string Pendientes = "F4-T3-LOGACCESO_COMENTARIOS_PENDIENTES.dbeaver.sql";

    private static readonly string[] Deployment =
    [
        "F0-T5-ESQUEMA_VEOLIA_SEG.sql", "F6-T1-SISU_SUPERADMIN.sql", "F2-T2-POLITICACLAVE.sql", Menu, LogAcceso, Fechas, "F5-T4-AUDITORIA.sql",
        "F1-T2-ROLES.sql", "F1-T2b-MENU_ROLES.sql",
        // T9 (S2, S6): optional deactivation of menu 205.
        "F2-T9-MENU_205_DESACTIVAR.sql",
        // odd/tasks/doble-factor.md T2: second-factor tables in VEOLIA_SEG.
        "F3-T2-SEGUNDO_FACTOR.sql",
        // odd/tasks/apikeys.md T2: API key table shared with APItarifasOCI in VEOLIA_SEG.
        "F7-T2-APIKEYS.sql",
        // odd/tasks/doble-factor-por-usuario.md T1: per-user 2FA flag on TARIFICADOR.AUGE_SISUSUARIO.
        "F8-T1-SISU_DOBLEFACTOR.sql",
        // odd/tasks/politica-clave-parametrizable.md T1: counts and lockout attempts on VEOLIA_SEG.AUGE_POLITICACLAVE.
        "F9-T1-POLITICACLAVE_CANTIDADES.sql",
        // odd/tasks/politica-clave-parametrizable.md T2: lockout columns on TARIFICADOR.AUGE_SISUSUARIO.
        "F9-T2-SISU_BLOQUEO.sql",
    ];

    public static TheoryData<string> MainScripts() => new(Deployment);

    public static TheoryData<string> DbeaverFiles() => new(Deployment.Select(DbeaverName).Append(Pendientes));

    private static string DbeaverName(string main) => Path.GetFileNameWithoutExtension(main) + ".dbeaver.sql";

    private static string Folder => Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Veolia.Api", "Database", "SeguridadAccesos");

    private static string DbeaverFolder => Path.Combine(Folder, "dbeaver");

    private static string Main(string name) => File.ReadAllText(Path.Combine(Folder, name));

    private static string Dbeaver(string name) => File.ReadAllText(Path.Combine(DbeaverFolder, name));

    private static string Collapse(string text) => Regex.Replace(text, @"\s+", " ");

    private static string Executable(string text) => Collapse(Regex.Replace(text, @"--[^\n]*", " "));

    private static HashSet<string> Created(string executable) =>
        Regex.Matches(executable, @"CREATE (?:OR REPLACE )?(?:UNIQUE )?(TABLE|INDEX|SEQUENCE|TRIGGER|SYNONYM|USER) (\S+?)(?=[\s(;]|$)")
            .Select(m => $"{m.Groups[1].Value} {m.Groups[2].Value}")
            .ToHashSet();

    private static HashSet<string> Grants(string executable) =>
        Regex.Matches(executable, @"\bGRANT\s+([A-Z][A-Z, ]*?)\s+ON\s+([\w.]+)\s+TO\s+(\w+)\s*;")
            .Select(m => $"{m.Groups[1].Value} ON {m.Groups[2].Value} TO {m.Groups[3].Value}")
            .ToHashSet();

    private static HashSet<string> Synonyms(string executable) =>
        Regex.Matches(executable, @"CREATE OR REPLACE SYNONYM (\S+) FOR ([^;\s]+)\s*;")
            .Select(m => $"{m.Groups[1].Value} FOR {m.Groups[2].Value}")
            .ToHashSet();

    // Every statement the main script applies, as plain text: the dynamic SQL inside its block (whole string literals
    // only, not concatenations), its insert-only trigger, and the DDL/DML it runs outside the block.
    private static List<string> AppliedStatements(string mainName)
    {
        var sql = Executable(Main(mainName));
        var statements = new List<string>();

        statements.AddRange(Regex.Matches(sql, @"EXECUTE IMMEDIATE q'\[(.*?)\]'").Select(m => m.Groups[1].Value.Trim()));
        statements.AddRange(Regex.Matches(sql, @"EXECUTE IMMEDIATE '((?:[^']|'')*)'(?!\s*\|\|)")
            .Select(m => m.Groups[1].Value.Replace("''", "'", StringComparison.Ordinal).Trim()));
        statements.AddRange(Regex.Matches(sql, @"(CREATE OR REPLACE TRIGGER .*? END); /").Select(m => m.Groups[1].Value));

        var topLevel = Regex.Replace(sql, @"DECLARE .*? END; /", " ");
        topLevel = Regex.Replace(topLevel, @"CREATE OR REPLACE TRIGGER .*? END; /", " ");
        topLevel = topLevel.Replace("SET SERVEROUTPUT ON", " ", StringComparison.Ordinal)
            .Replace("WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK", " ", StringComparison.Ordinal);
        statements.AddRange(topLevel.Split(';')
            .Select(statement => statement.Trim())
            .Where(statement => Regex.IsMatch(statement, @"^(MERGE|GRANT|CREATE|ALTER|COMMIT|INSERT|UPDATE|COMMENT)\b")));

        return statements;
    }

    [Fact]
    public void DbeaverFolder_HasOneFilePerDeploymentScript_PlusThePendingLogAccesoComments()
    {
        Assert.Equal(
            Deployment.Select(DbeaverName).Append(Pendientes).Order(StringComparer.Ordinal),
            Directory.GetFiles(DbeaverFolder, "*.sql").Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(DbeaverFiles))]
    public void EveryFile_StartsWithTheOneStatementAtATimeRule_AndHasOnlyPlainStatements(string name)
    {
        var raw = Dbeaver(name);
        var sql = Executable(raw);

        Assert.Equal(Header, raw.Split('\n')[0].TrimEnd('\r'));
        Assert.DoesNotContain("DECLARE", raw);
        Assert.DoesNotContain("SET SERVEROUTPUT", raw);
        Assert.DoesNotContain("WHENEVER", raw);
        Assert.DoesNotContain("EXECUTE IMMEDIATE", raw);
        Assert.DoesNotContain("DBMS_OUTPUT", raw);
        Assert.DoesNotContain("&&", raw);
        Assert.DoesNotMatch(@"(?im)^\s*(SET|DEFINE|UNDEFINE|PROMPT|SPOOL|VARIABLE|EXEC)\b", raw);
        Assert.DoesNotMatch(@"(?m)^\s*/\s*$", raw);
        // The only PL/SQL left is the body of the CREATE OR REPLACE TRIGGER statements.
        Assert.Equal(Regex.Count(sql, @"\bCREATE OR REPLACE TRIGGER\b"), Regex.Count(sql, @"\bBEGIN\b"));

        Assert.Contains("Ejecutar conectado como TARIFICADOR_ADMIN", Collapse(raw));
        Assert.DoesNotMatch(@"\b(DROP|REVOKE|TRUNCATE)\s+(?!ANY\b)", sql);
        var unqualified = Regex.Matches(sql, @"(?<![\w.'])S?AUGE_\w+").Select(m => m.Value).ToList();
        Assert.True(unqualified.Count == 0, $"{name}: unqualified {string.Join(", ", unqualified)}");
    }

    [Theory]
    [MemberData(nameof(MainScripts))]
    public void ObjectNamesGrantsAndSynonyms_MatchTheMainScript(string main)
    {
        var expected = Executable(Main(main));
        var actual = Executable(Dbeaver(DbeaverName(main)));

        Assert.Equal(Created(expected).Order(StringComparer.Ordinal), Created(actual).Order(StringComparer.Ordinal));
        Assert.Equal(Grants(expected).Order(StringComparer.Ordinal), Grants(actual).Order(StringComparer.Ordinal));
        Assert.Equal(Synonyms(expected).Order(StringComparer.Ordinal), Synonyms(actual).Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(MainScripts))]
    public void EveryStatementTheMainScriptApplies_IsAPlainStatementOfTheDbeaverVersion(string main)
    {
        var actual = Executable(Dbeaver(DbeaverName(main)));

        foreach (var statement in AppliedStatements(main))
        {
            Assert.True(actual.Contains(statement + ";", StringComparison.Ordinal), $"{DbeaverName(main)}: missing '{statement};'");
        }
    }

    // The menu block inserts row 205 only when MENU_ID 205 is free: the plain version is an insert-only MERGE.
    [Fact]
    public void Menu_InsertsRow205WithAnInsertOnlyMerge()
    {
        var actual = Executable(Dbeaver(DbeaverName(Menu)));

        Assert.Contains("MERGE INTO TARIFICADOR.AUGE_MENU t USING (SELECT 205 AS MENU_ID FROM DUAL) src ON (t.MENU_ID = src.MENU_ID) WHEN NOT MATCHED THEN "
            + "INSERT (MENU_ID, MENU_NOMBRE, MENU_PADRE, MENU_PATH, MENU_ESTADO, MENU_SISTEMA) VALUES (205, 'Módulo de Seguridad', 200, '/seguridad', 1, 1);", actual);
        Assert.DoesNotContain("WHEN MATCHED", actual);
    }

    // L47: the three DATE columns in one ALTER TABLE ADD plus the 3 column comments of the main script.
    [Fact]
    public void SisuFechas_AddsTheThreeDateColumns_WithTheCommentsOfTheMainScript()
    {
        var calls = Regex.Matches(Executable(Main(Fechas)), @"agregar\('(\w+)', '([^']*)'\);").ToList();
        var actual = Executable(Dbeaver(DbeaverName(Fechas)));

        Assert.Equal(3, calls.Count);
        Assert.Contains("ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD (" + string.Join(", ", calls.Select(c => $"{c.Groups[1].Value} DATE")) + ");", actual);
        foreach (var call in calls)
        {
            Assert.Contains($"COMMENT ON COLUMN TARIFICADOR.AUGE_SISUSUARIO.{call.Groups[1].Value} IS '{call.Groups[2].Value}';", actual);
        }
    }

    // L45: the shortened block skipped the 4 COMMENT ON COLUMN of AUGE_LOGACCESO; the pending file has exactly those.
    [Fact]
    public void PendingFile_HasExactlyTheFourLogAccesoColumnComments()
    {
        var expected = AppliedStatements(LogAcceso).Where(s => s.StartsWith("COMMENT ON COLUMN VEOLIA_SEG.AUGE_LOGACCESO.", StringComparison.Ordinal)).ToList();
        var sql = Executable(Dbeaver(Pendientes));
        var actual = Regex.Matches(sql, @"(COMMENT ON COLUMN \S+ IS '[^']*');").Select(m => m.Groups[1].Value).ToList();

        Assert.Equal(4, expected.Count);
        Assert.Equal(expected, actual);
        // Nothing else is applied: only the comments and a verification SELECT.
        Assert.DoesNotMatch(@"\b(CREATE|ALTER|GRANT|MERGE|INSERT|UPDATE|DELETE|COMMIT)\b", Regex.Replace(sql, @"COMMENT ON COLUMN \S+ IS '[^']*';", " "));
    }

    [Fact]
    public void Readme_PointsToTheDbeaverFolder_AndTheOneStatementAtATimeRule()
    {
        var readme = File.ReadAllText(Path.Combine(Folder, "README.md"));
        var start = readme.IndexOf("## DBeaver: una sentencia por vez", StringComparison.Ordinal);
        Assert.True(start >= 0, "README: missing DBeaver one-statement section");
        var next = readme.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        var section = readme[start..(next < 0 ? readme.Length : next)];

        Assert.Contains("](dbeaver/)", section);
        Assert.Contains("Cmd/Ctrl+Enter", section);
        Assert.Contains("Ignore", section);
        Assert.Contains(Pendientes, section);
        foreach (var error in new[] { "ORA-00922", "ORA-00933", "PLS-00103" })
        {
            Assert.Contains(error, section);
        }
    }
}
