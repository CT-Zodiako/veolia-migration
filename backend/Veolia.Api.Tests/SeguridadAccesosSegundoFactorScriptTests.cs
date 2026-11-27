using System.Text.RegularExpressions;

namespace Veolia.Api.Tests;

/// <summary>
/// F3 doble factor, T2 (odd/tasks/doble-factor.md S1, S3, S5, S7; docs/requerimientos-seguridad-accesos.md §5 and §6
/// RF-F4-4). The versioned script (never executed by the tests) creates in VEOLIA_SEG, like the other security tables,
/// one second-factor row per user (encrypted TOTP secret, pending/active state, last accepted time step for replay
/// protection, failed attempts and lock-until for the S5 lockout) and the one-time recovery codes (bcrypt hashes, used
/// flag), with private synonyms and least-privilege grants to TARIFICADOR. It never changes existing data, needs no
/// change on AUGE_LOGACCESO (LOAC_EVENTO / LOAC_MOTIVO have no CHECK) and keeps a single-statement DBeaver version.
/// </summary>
public sealed class SeguridadAccesosSegundoFactorScriptTests
{
    private const string Script = "F3-T2-SEGUNDO_FACTOR.sql";
    private const string DbeaverScript = "F3-T2-SEGUNDO_FACTOR.dbeaver.sql";
    private const string LogAcceso = "F4-T3-LOGACCESO.sql";
    private const string SegundoFactor = "AUGE_SEGUNDOFACTOR";
    private const string Codigos = "AUGE_CODIGORECUPERACION";
    private const string Secuencia = "SAUGE_CODIGORECUPERACION";

    private static readonly string[] SegundoFactorColumns =
    [
        "SISU_ID NUMBER NOT NULL",
        "SEFA_SECRETO VARCHAR2(512) NOT NULL",
        "SEFA_ESTADO NUMBER(1,0) DEFAULT 0 NOT NULL",
        "SEFA_FECHA_ALTA TIMESTAMP DEFAULT SYSTIMESTAMP NOT NULL",
        "SEFA_FECHA_CONFIRMACION TIMESTAMP",
        "SEFA_ULTIMO_PASO NUMBER",
        "SEFA_INTENTOS_FALLIDOS NUMBER(5,0) DEFAULT 0 NOT NULL",
        "SEFA_FECHA_ULTIMO_FALLO TIMESTAMP",
        "SEFA_BLOQUEADO_HASTA TIMESTAMP",
        "CONSTRAINT PK_AUGE_SEGUNDOFACTOR PRIMARY KEY (SISU_ID)",
        "CONSTRAINT CK_SEFA_ESTADO CHECK (SEFA_ESTADO IN (0, 1))",
        "CONSTRAINT CK_SEFA_CONFIRMACION CHECK (SEFA_ESTADO = 0 OR SEFA_FECHA_CONFIRMACION IS NOT NULL)",
        "CONSTRAINT CK_SEFA_INTENTOS CHECK (SEFA_INTENTOS_FALLIDOS >= 0)",
    ];

    private static readonly string[] CodigosColumns =
    [
        "CORE_ID NUMBER NOT NULL",
        "SISU_ID NUMBER NOT NULL",
        "CORE_HASH VARCHAR2(100) NOT NULL",
        "CORE_USADO NUMBER(1,0) DEFAULT 0 NOT NULL",
        "CORE_FECHA_USO TIMESTAMP",
        "CORE_FECHA_CREACION TIMESTAMP DEFAULT SYSTIMESTAMP NOT NULL",
        "CONSTRAINT PK_AUGE_CODIGORECUPERACION PRIMARY KEY (CORE_ID)",
        "CONSTRAINT CK_CORE_USADO CHECK (CORE_USADO IN (0, 1))",
        "CONSTRAINT CK_CORE_FECHA_USO CHECK (CORE_USADO = 0 OR CORE_FECHA_USO IS NOT NULL)",
        "CONSTRAINT FK_CORE_SEFA FOREIGN KEY (SISU_ID) REFERENCES VEOLIA_SEG.AUGE_SEGUNDOFACTOR (SISU_ID)",
    ];

    private static string Folder => Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Veolia.Api", "Database", "SeguridadAccesos");

    private static string Raw(string name) => File.ReadAllText(Path.Combine(Folder, name));

    private static string RawDbeaver() => File.ReadAllText(Path.Combine(Folder, "dbeaver", DbeaverScript));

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

    // The column list of one CREATE TABLE statement (dynamic SQL of the main script or the plain DBeaver statement).
    private static List<string> TableBody(string sql, string table)
    {
        var match = Regex.Match(sql, $@"CREATE TABLE VEOLIA_SEG\.{table} \( (.*?) \)'?;");
        Assert.True(match.Success, $"missing CREATE TABLE VEOLIA_SEG.{table}");
        return Regex.Split(match.Groups[1].Value, @",(?![^()]*\))").Select(part => Regex.Replace(part.Trim(), @"\s+", " ")).ToList();
    }

    private static HashSet<string> Grants(string sql) => Regex.Matches(sql, @"\bGRANT\s+([A-Z][A-Z, ]*?)\s+ON\s+([\w.]+)\s+TO\s+(\w+)\s*;")
        .Select(m => $"{m.Groups[1].Value} ON {m.Groups[2].Value} TO {m.Groups[3].Value}")
        .ToHashSet();

    private static HashSet<string> Synonyms(string sql) => Regex.Matches(sql, @"CREATE OR REPLACE SYNONYM (\S+) FOR ([^;\s]+)\s*;")
        .Select(m => $"{m.Groups[1].Value} FOR {m.Groups[2].Value}")
        .ToHashSet();

    [Fact]
    public void Scripts_Exist_InTheSeguridadAccesosFolder_AndItsDbeaverFolder()
    {
        Assert.True(File.Exists(Path.Combine(Folder, Script)), $"{Script} missing");
        Assert.True(File.Exists(Path.Combine(Folder, "dbeaver", DbeaverScript)), $"dbeaver/{DbeaverScript} missing");
    }

    // S1/S5/S7: one row per user with the encrypted secret (never hashed), pending (0) or active (1) only after a first
    // valid code, last accepted step (replay), failed attempts, last failure (RF-F3-10 window) and lock-until (lockout).
    // No reset date: a reset deletes the row (decision on T2 review).
    [Fact]
    public void SegundoFactorTable_HasExactlyTheAgreedColumnsAndConstraints_InBothVersions()
    {
        Assert.Equal(SegundoFactorColumns, TableBody(Sql(), SegundoFactor));
        Assert.Equal(SegundoFactorColumns, TableBody(Dbeaver(), SegundoFactor));
    }

    // S7: recovery codes stored as bcrypt hashes with a used flag; they belong to the user's enrolment (same-schema FK,
    // no cascade) and are looked up by user.
    [Fact]
    public void CodigosTable_HasExactlyTheAgreedColumnsAndConstraints_InBothVersions()
    {
        Assert.Equal(CodigosColumns, TableBody(Sql(), Codigos));
        Assert.Equal(CodigosColumns, TableBody(Dbeaver(), Codigos));
        foreach (var sql in new[] { Sql(), Dbeaver() })
        {
            Assert.DoesNotContain("ON DELETE", sql);
            Assert.Contains($"CREATE INDEX VEOLIA_SEG.IX_CORE_SISU ON VEOLIA_SEG.{Codigos} (SISU_ID)", sql);
            Assert.Contains($"CREATE SEQUENCE VEOLIA_SEG.{Secuencia} START WITH 1 INCREMENT BY 1 CACHE 20 NOCYCLE", sql);
        }
    }

    // Decision on T2 review: a reset deletes the user's recovery codes first and then the enrolment row (FK_CORE_SEFA
    // order); the history lives in AUGE_AUDITORIA, so there is no reset-date column. The last-failure date lets the API
    // restart the counter when the previous failure is older than the RF-F3-10 window.
    [Fact]
    public void Header_DescribesResetAsDeleteCodesThenRow_AndTheLastFailureWindow()
    {
        var raw = Raw(Script);
        var prose = Prose(raw);

        Assert.DoesNotContain("SEFA_FECHA_RESTABLECIMIENTO", raw);
        Assert.DoesNotContain("SEFA_FECHA_RESTABLECIMIENTO", RawDbeaver());
        Assert.Contains("restablecimiento borra primero los codigos del usuario y despues su fila de AUGE_SEGUNDOFACTOR", prose);
        Assert.Contains("el usuario debe enrolarse de nuevo", prose);
        Assert.Contains("AUGE_AUDITORIA", prose);
        Assert.Contains("SEFA_FECHA_ULTIMO_FALLO", prose);
        Assert.Contains("10 minutos", prose);
        foreach (var sql in new[] { Sql(), Dbeaver() })
        {
            Assert.Contains("COMMENT ON COLUMN VEOLIA_SEG.AUGE_SEGUNDOFACTOR.SEFA_FECHA_ULTIMO_FALLO IS", sql);
        }
    }

    // Like LOAC_SISU_ID, AUDI_SISU_* and POCL_SISU_MOD, no cross-schema FK to TARIFICADOR.AUGE_SISUSUARIO; the header says why.
    [Fact]
    public void NoCrossSchemaForeignKey_AndTheHeaderExplainsWhy()
    {
        foreach (var sql in new[] { Sql(), Dbeaver() })
        {
            Assert.DoesNotContain("REFERENCES TARIFICADOR", sql);
            Assert.DoesNotMatch(@"\bAUGE_SISUSUARIO\b", sql);
        }

        var prose = Prose(Raw(Script));
        Assert.Contains("Sin clave foranea hacia TARIFICADOR.AUGE_SISUSUARIO", prose);
        Assert.Contains("GRANT REFERENCES", prose);
        Assert.Contains("LOAC_SISU_ID", prose);
    }

    // S7: secret encrypted with a key outside the database and the repository; codes hashed; no plain-text column.
    [Fact]
    public void Header_StatesSecretEncryptionAndCodeHashing_AndNoSecretInLogs()
    {
        var prose = Prose(Raw(Script));

        Assert.Contains("cifrado", prose);
        Assert.Contains("fuera de la base de datos y del repositorio", prose);
        Assert.Contains("bcrypt", prose);
        Assert.Contains("nunca se guarda en claro", prose);
        Assert.DoesNotMatch(@"\b(SEFA|CORE)_(CODIGO|CLAVE|PLANO)\b", Sql());
    }

    // Least privilege: the app reads, enrols, confirms, counts failures and deletes on reset / deactivation / code
    // regeneration (DELETE justified in the header: neither table is an audit table); sequence SELECT only.
    [Fact]
    public void Grants_AreExactlyTheLeastPrivilegeSets_InBothVersions_AndDeleteIsJustified()
    {
        string[] expected =
        [
            $"SELECT ON VEOLIA_SEG.{Secuencia} TO TARIFICADOR",
            $"SELECT, INSERT, UPDATE, DELETE ON VEOLIA_SEG.{Codigos} TO TARIFICADOR",
            $"SELECT, INSERT, UPDATE, DELETE ON VEOLIA_SEG.{SegundoFactor} TO TARIFICADOR",
        ];
        Assert.Equal(expected, Grants(Sql()).Order(StringComparer.Ordinal));
        Assert.Equal(expected, Grants(Dbeaver()).Order(StringComparer.Ordinal));
        Assert.DoesNotMatch(@"\bGRANT\b[^;]*\b(ALL|ALTER|INDEX|REFERENCES)\b", Sql());

        var prose = Prose(Raw(Script));
        Assert.Contains("DELETE", prose);
        Assert.Contains("no son tablas de auditoria", prose);
    }

    [Fact]
    public void Synonyms_KeepTheSameNamesInTarificador_InBothVersions()
    {
        string[] expected =
        [
            $"TARIFICADOR.{Codigos} FOR VEOLIA_SEG.{Codigos}",
            $"TARIFICADOR.{SegundoFactor} FOR VEOLIA_SEG.{SegundoFactor}",
            $"TARIFICADOR.{Secuencia} FOR VEOLIA_SEG.{Secuencia}",
        ];
        Assert.Equal(expected, Synonyms(Sql()).Order(StringComparer.Ordinal));
        Assert.Equal(expected, Synonyms(Dbeaver()).Order(StringComparer.Ordinal));
    }

    // Idempotent: schema and name-clash checks fail before any change; each object is created only when missing.
    [Fact]
    public void Main_ChecksSchemaAndNameClashesFirst_AndCreatesEachObjectOnlyIfMissing()
    {
        var sql = Sql();

        var schema = sql.IndexOf("RAISE_APPLICATION_ERROR(-20300,", StringComparison.Ordinal);
        var clash = sql.IndexOf("RAISE_APPLICATION_ERROR(-20301,", StringComparison.Ordinal);
        var firstCreate = sql.IndexOf("EXECUTE IMMEDIATE", StringComparison.Ordinal);
        Assert.True(schema >= 0 && clash > schema && firstCreate > clash, "checks must precede the first EXECUTE IMMEDIATE");
        Assert.Contains($"AND OBJECT_NAME IN ('{SegundoFactor}', '{Codigos}', '{Secuencia}') AND OBJECT_TYPE <> 'SYNONYM'", sql);

        Assert.Contains($"FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = '{SegundoFactor}'", sql);
        Assert.Contains($"FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = '{Codigos}'", sql);
        Assert.Contains($"FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'VEOLIA_SEG' AND SEQUENCE_NAME = '{Secuencia}'", sql);
        Assert.Contains("FROM ALL_INDEXES WHERE OWNER = 'VEOLIA_SEG' AND INDEX_NAME = 'IX_CORE_SISU'", sql);
        Assert.Contains("ya existia; no se modifico.", sql);
        // The enrolment table is created before the codes table that references it.
        Assert.True(sql.IndexOf($"CREATE TABLE VEOLIA_SEG.{SegundoFactor}", StringComparison.Ordinal)
            < sql.IndexOf($"CREATE TABLE VEOLIA_SEG.{Codigos}", StringComparison.Ordinal));
        // Default tablespace of VEOLIA_SEG (USERS): no TABLESPACE clause, no lock on the login table.
        Assert.DoesNotContain("TABLESPACE", sql);
        Assert.DoesNotContain("DDL_LOCK_TIMEOUT", sql);
    }

    // Nothing modifies existing data: no DML, no ALTER of an existing table; AUGE_LOGACCESO is only read by the checks.
    [Fact]
    public void Scripts_NeverModifyExistingData()
    {
        foreach (var sql in new[] { Sql(), Dbeaver() })
        {
            Assert.DoesNotMatch(@"\b(INSERT INTO|UPDATE \S+ SET|DELETE FROM|MERGE INTO|ALTER TABLE|TRUNCATE|DROP|REVOKE)\b", sql);
            foreach (Match use in Regex.Matches(sql, @"[^;]*AUGE_LOGACCESO[^;]*;"))
            {
                Assert.StartsWith("SELECT ", use.Value.TrimStart());
            }
        }
    }

    // RF-F4-4: the 2FA events and reasons the API will write; they fit the existing columns and no CHECK rejects them.
    [Fact]
    public void AccessLogValues_AreDocumented_FitTheColumns_AndNeedNoConstraintChange()
    {
        var prose = Prose(Raw(Script));
        foreach (var evento in new[] { "SEGUNDO_FACTOR", "SEGUNDO_FACTOR_ACTIVADO", "SEGUNDO_FACTOR_DESACTIVADO", "SEGUNDO_FACTOR_RESTABLECIDO",
                     "CODIGOS_REGENERADOS", "CODIGO_RECUPERACION", "BLOQUEO_SEGUNDO_FACTOR" })
        {
            Assert.Contains(evento, prose);
            Assert.True(evento.Length <= 30, $"{evento} does not fit LOAC_EVENTO VARCHAR2(30)");
        }

        foreach (var motivo in new[] { "SEGUNDO_FACTOR_INVALIDO", "CODIGO_RECUPERACION_INVALIDO", "SEGUNDO_FACTOR_BLOQUEADO" })
        {
            Assert.Contains(motivo, prose);
            Assert.True(motivo.Length <= 40, $"{motivo} does not fit LOAC_MOTIVO VARCHAR2(40)");
        }

        Assert.Contains("no hace falta modificar AUGE_LOGACCESO", prose);

        // Evidence in the F4 script: LOAC_EVENTO VARCHAR2(30), LOAC_MOTIVO VARCHAR2(40), CHECK only on resultado and superadmin.
        var f4 = Executable(Raw(LogAcceso));
        Assert.Contains("LOAC_EVENTO VARCHAR2(30) NOT NULL", f4);
        Assert.Contains("LOAC_MOTIVO VARCHAR2(40),", f4);
        Assert.Equal(["CK_LOAC_RESULTADO", "CK_LOAC_SUPERADMIN"], Regex.Matches(f4, @"CONSTRAINT (CK_LOAC_\w+) CHECK").Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal));
        Assert.DoesNotMatch(@"CHECK \((LOAC_EVENTO|LOAC_MOTIVO)\b", f4);

        // The F3 script re-checks it on the target database.
        var sql = Sql();
        Assert.Contains("FROM ALL_CONSTRAINTS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_LOGACCESO' AND CONSTRAINT_TYPE = 'C' AND GENERATED = 'USER NAME'", sql);
        Assert.Contains("FROM ALL_TAB_COLUMNS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_LOGACCESO' AND COLUMN_NAME IN ('LOAC_EVENTO', 'LOAC_MOTIVO')", sql);
    }

    [Fact]
    public void Verification_ChecksObjectsConstraintsGrantsSynonymsAndEmptyTables()
    {
        var sql = Sql();

        Assert.Contains($"SELECT OWNER, TABLE_NAME FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME IN ('{SegundoFactor}', '{Codigos}')", sql);
        Assert.Contains($"FROM ALL_INDEXES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME IN ('{SegundoFactor}', '{Codigos}') ORDER BY", sql);
        Assert.Contains($"SELECT SEQUENCE_OWNER, SEQUENCE_NAME, CACHE_SIZE FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'VEOLIA_SEG' AND SEQUENCE_NAME = '{Secuencia}';", sql);
        Assert.Contains($"FROM ALL_CONSTRAINTS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME IN ('{SegundoFactor}', '{Codigos}') AND GENERATED = 'USER NAME'", sql);
        Assert.Contains("PRIVILEGE NOT IN ('DELETE', 'INSERT', 'SELECT', 'UPDATE')", sql);
        Assert.Contains($"FROM ALL_SYNONYMS WHERE OWNER = 'TARIFICADOR' AND SYNONYM_NAME IN ('{SegundoFactor}', '{Codigos}', '{Secuencia}')", sql);
        Assert.Contains($"(SELECT COUNT(*) FROM VEOLIA_SEG.{SegundoFactor}) AS SEGUNDOFACTOR, (SELECT COUNT(*) FROM VEOLIA_SEG.{Codigos}) AS CODIGOS FROM DUAL;", sql);
    }

    // Commented rollback: synonyms first, then grants, then the codes table (it references the enrolment table).
    [Fact]
    public void Rollback_IsCommented_InDependencyOrder()
    {
        var comments = Comments(Raw(Script));
        string[] steps =
        [
            $"-- DROP SYNONYM TARIFICADOR.{SegundoFactor};",
            $"-- DROP SYNONYM TARIFICADOR.{Codigos};",
            $"-- DROP SYNONYM TARIFICADOR.{Secuencia};",
            $"-- REVOKE SELECT, INSERT, UPDATE, DELETE ON VEOLIA_SEG.{SegundoFactor} FROM TARIFICADOR;",
            $"-- REVOKE SELECT, INSERT, UPDATE, DELETE ON VEOLIA_SEG.{Codigos} FROM TARIFICADOR;",
            $"-- REVOKE SELECT ON VEOLIA_SEG.{Secuencia} FROM TARIFICADOR;",
            $"-- DROP TABLE VEOLIA_SEG.{Codigos} PURGE;",
            $"-- DROP TABLE VEOLIA_SEG.{SegundoFactor} PURGE;",
            $"-- DROP SEQUENCE VEOLIA_SEG.{Secuencia};",
        ];
        var positions = steps.Select(step => comments.IndexOf(step, StringComparison.Ordinal)).ToArray();

        Assert.All(positions, position => Assert.True(position >= 0));
        Assert.Equal(positions.Order(), positions);
    }

    [Fact]
    public void DbeaverVersion_HasTheStandardHeader_AndChecksBeforeTheFirstCreate()
    {
        var raw = RawDbeaver();
        var sql = Dbeaver();

        Assert.Equal("-- ejecutar cada sentencia por separado con Cmd/Ctrl+Enter; en el diálogo de :OLD elegir Ignore", raw.Split('\n')[0].TrimEnd('\r'));
        Assert.Contains($"Version DBeaver de ../{Script}", Collapse(raw));
        Assert.DoesNotMatch(@"\b(BEGIN|DECLARE|EXECUTE IMMEDIATE)\b", raw);
        var schema = sql.IndexOf("SELECT USERNAME FROM ALL_USERS WHERE USERNAME = 'VEOLIA_SEG';", StringComparison.Ordinal);
        var clash = sql.IndexOf($"AND OBJECT_NAME IN ('{SegundoFactor}', '{Codigos}', '{Secuencia}') AND OBJECT_TYPE <> 'SYNONYM';", StringComparison.Ordinal);
        var firstCreate = sql.IndexOf("CREATE ", StringComparison.Ordinal);
        Assert.True(schema >= 0 && clash > schema && firstCreate > clash, "DBeaver: checks must precede the first CREATE");
    }

    [Fact]
    public void Readme_ListsTheScriptAfterTheOptionalMenuStep_AndItsErrors()
    {
        var readme = Raw("README.md");
        var order = Section(readme, "## Orden de ejecución");

        var previous = order.IndexOf("`F2-T9-MENU_205_DESACTIVAR.sql`", StringComparison.Ordinal);
        var step = order.IndexOf($"`{Script}`", StringComparison.Ordinal);
        Assert.True(previous >= 0 && step > previous, "README: the F3 step must follow step 10");
        Assert.Matches($@"(?m)^11\. `{Regex.Escape(Script)}`: .*{SegundoFactor}.*{Codigos}", order);
        Assert.Contains($"dbeaver/{DbeaverScript}", order);
        Assert.Contains("SELECT, INSERT, UPDATE y DELETE", order);

        var errors = Section(readme, "## Si aparece un error ORA-");
        foreach (var code in new[] { "ORA-20300", "ORA-20301" })
        {
            Assert.Matches($@"(?m)^\| (?:[^|\n]*, )?{code}[ ,|]", errors);
        }
    }

    // doble-factor.md L5, L6: one run row for the test database (TARIFICADOR_ADMIN, DBeaver statements, 17-row check not
    // pasted) and Pendiente step 7 struck through and marked applied; steps 1-6 stay. Chronological, append-only: it comes
    // after the F1-T2b-MENU_ROLES run; no test pins which row is last.
    [Fact]
    public void Bitacora_RecordsTheSegundoFactorRun_AndMarksThePendingStepDone()
    {
        var bitacora = Raw("BITACORA-BD.md");
        var pending = Section(bitacora, "## Pendiente").Split('\n');

        var step = Assert.Single(pending, line => line.StartsWith("7. ", StringComparison.Ordinal));
        Assert.StartsWith("7. ~~", step);
        Assert.Contains(Script, step);
        Assert.Contains($"dbeaver/{DbeaverScript}", step);
        Assert.Contains("TARIFICADOR_ADMIN", step);
        Assert.Contains("(aplicado 2026-11-27; falta pegar la verificación)", step);
        foreach (var number in new[] { "1. ", "2. ", "3. ", "4. ", "5. ", "6. " })
        {
            Assert.Single(pending, line => line.StartsWith(number, StringComparison.Ordinal));
        }

        var rows = bitacora.Split('\n').Where(line => line.StartsWith("| 2026-", StringComparison.Ordinal)).ToList();
        var run = Assert.Single(rows, line => line.Contains(Script, StringComparison.Ordinal));
        Assert.StartsWith("| 2026-11-27 | `192.168.13.35:1521` | TARIFICADOR_ADMIN |", run);
        Assert.Contains($"dbeaver/{DbeaverScript}", run);
        Assert.Contains("\"ya paso todo estos scrip\"", run);
        Assert.Contains("17 filas", run);
        var menuRolesRun = rows.FindIndex(line => line.Contains("F1-T2b-MENU_ROLES.sql", StringComparison.Ordinal));
        Assert.True(menuRolesRun >= 0, "F1-T2b-MENU_ROLES run row missing");
        Assert.True(rows.IndexOf(run) > menuRolesRun, "F3-T2-SEGUNDO_FACTOR run row must come after the F1-T2b-MENU_ROLES row");
    }
}
