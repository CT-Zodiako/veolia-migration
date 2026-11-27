using System.Text.RegularExpressions;

namespace Veolia.Api.Tests;

/// <summary>
/// T5 (odd/tasks/seguridad.md S1-S4, L20): the versioned security scripts (never executed by the tests) are
/// run by ADMIN, so every object they touch is schema-explicit. The new tables, sequences, indexes and
/// triggers live in the schema-only account VEOLIA_SEG; TARIFICADOR sees them through private synonyms
/// with the same names (the app keeps unqualified names under CURRENT_SCHEMA = TARIFICADOR) and gets only
/// the grants it needs: policy SELECT/INSERT/UPDATE, logs and audit INSERT/SELECT, sequences SELECT.
/// Columns of TARIFICADOR.AUGE_SISUSUARIO and menu 205 stay in TARIFICADOR.
/// </summary>
public sealed class SeguridadAccesosT5ScriptTests
{
    private const string F0 = "F0-T5-ESQUEMA_VEOLIA_SEG.sql";
    private const string SuperAdmin = "F6-T1-SISU_SUPERADMIN.sql";
    private const string Seed = "F6-T1-SEED_SUPERADMIN.sql";
    private const string Politica = "F2-T2-POLITICACLAVE.sql";
    private const string Menu = "F2-T2-MENU_MODULO_SEGURIDAD.sql";
    private const string LogAcceso = "F4-T3-LOGACCESO.sql";
    private const string Purga = "F4-T3-LOGACCESO_PURGA.sql";
    private const string Fechas = "F5-T4-SISU_FECHAS.sql";
    private const string Auditoria = "F5-T4-AUDITORIA.sql";

    private static readonly string[] AllScripts = [F0, SuperAdmin, Seed, Politica, Menu, LogAcceso, Purga, Fechas, Auditoria];

    public static TheoryData<string> Scripts() => new(AllScripts);

    public static TheoryData<string> TarificadorScripts() => new([SuperAdmin, Seed, Menu, Fechas]);

    private static string Folder => Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Veolia.Api", "Database", "SeguridadAccesos");

    private static string Raw(string name) => File.ReadAllText(Path.Combine(Folder, name));

    private static string Collapse(string text) => Regex.Replace(text, @"\s+", " ");

    // What SQL Developer runs: line comments removed, whitespace collapsed.
    private static string Executable(string name) => Collapse(Regex.Replace(Raw(name), @"--[^\n]*", " "));

    // Only the comment lines (header, verification notes and the commented rollback).
    private static string Comments(string name) => string.Join("\n",
        Raw(name).Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith("--", StringComparison.Ordinal)));

    // Object grants only: the privilege list is plain words and commas (a quoted system privilege name such as
    // 'GRANT ANY OBJECT PRIVILEGE' in a verification query is not a grant).
    private static HashSet<string> Grants(string name) => Regex.Matches(Executable(name), @"\bGRANT\s+([A-Z][A-Z, ]*?)\s+ON\s+([\w.]+)\s+TO\s+(\w+)\s*;")
        .Select(m => $"{m.Groups[1].Value} ON {m.Groups[2].Value} TO {m.Groups[3].Value}")
        .ToHashSet();

    private static HashSet<string> Synonyms(string name) => Regex.Matches(Executable(name), @"CREATE OR REPLACE SYNONYM (\S+) FOR ([^;\s]+)\s*;")
        .Select(m => $"{m.Groups[1].Value} FOR {m.Groups[2].Value}")
        .ToHashSet();

    // Real database (user report): TARIFICADOR's default tablespace is USERS and there is no DATA tablespace
    // (not an Autonomous Database); the scripts run as an administrator user such as TARIFICADOR_ADMIN.
    [Fact]
    public void F0_CreatesVeoliaSegAsSchemaOnlyAccount_Idempotently_WithQuotaOnUsers()
    {
        var sql = Executable(F0);
        var comments = Comments(F0);

        Assert.Contains("FROM ALL_USERS WHERE USERNAME = 'VEOLIA_SEG'", sql);
        Assert.Contains("'CREATE USER VEOLIA_SEG NO AUTHENTICATION DEFAULT TABLESPACE USERS QUOTA UNLIMITED ON USERS'", sql);
        Assert.Contains("'ALTER USER VEOLIA_SEG QUOTA UNLIMITED ON USERS'", sql);
        Assert.DoesNotMatch(@"\bDATA\b", sql);
        Assert.DoesNotContain("IDENTIFIED", sql);
        Assert.Matches(@"-- .*IDENTIFIED BY .*ACCOUNT LOCK", comments);
        Assert.Contains("usuario administrador con privilegios ANY (por ejemplo TARIFICADOR_ADMIN)", Collapse(comments.Replace("--", " ")));
        Assert.DoesNotContain("Autonomous", comments);
        Assert.DoesNotMatch(@"\bDATA\b", comments);
        Assert.DoesNotMatch(@"\bGRANT\s+[A-Z, ]+\s+TO\s+VEOLIA_SEG\b", sql);
        Assert.Contains("FROM ALL_USERS WHERE USERNAME = 'TARIFICADOR'", sql);
    }

    [Fact]
    public void F0_VerifiesAccountQuotaAndAdminPrivileges_AndKeepsRollbackCommented()
    {
        var sql = Executable(F0);

        Assert.Contains("FROM DBA_USERS WHERE USERNAME = 'VEOLIA_SEG'", sql);
        Assert.Contains("FROM DBA_TS_QUOTAS WHERE USERNAME = 'VEOLIA_SEG'", sql);
        Assert.Contains("FROM SESSION_PRIVS", sql);
        Assert.Contains("SELECT USERNAME, AUTHENTICATION_TYPE,", sql);
        foreach (var privilege in new[] { "CREATE ANY TABLE", "CREATE ANY INDEX", "CREATE ANY SEQUENCE", "CREATE ANY TRIGGER", "CREATE ANY SYNONYM", "GRANT ANY OBJECT PRIVILEGE", "DELETE ANY TABLE" })
        {
            Assert.Contains($"'{privilege}'", sql);
        }

        Assert.Contains("-- DROP USER VEOLIA_SEG CASCADE;", Comments(F0));
        Assert.Contains("DEFAULT_TABLESPACE = USERS", Comments(F0));
        Assert.Contains("Verificacion 2: cuota en USERS", Comments(F0));
    }

    // Verification 4 lists objects of whoever runs the script (e.g. TARIFICADOR_ADMIN), not a literal ADMIN.
    [Fact]
    public void F0_Verification4_ListsObjectsOfTheConnectedUser()
    {
        var sql = Executable(F0);

        Assert.Contains("WHERE OWNER IN ('TARIFICADOR', 'VEOLIA_SEG', SYS_CONTEXT('USERENV', 'SESSION_USER'))", sql);
        Assert.DoesNotContain("'ADMIN'", sql);
    }

    [Theory]
    [MemberData(nameof(Scripts))]
    public void EveryAugeObject_IsSchemaQualified(string name)
    {
        var sql = Executable(name);

        var unqualified = Regex.Matches(sql, @"(?<![\w.'])S?AUGE_\w+").Select(m => m.Value).ToList();
        Assert.True(unqualified.Count == 0, $"{name}: unqualified {string.Join(", ", unqualified)}");

        var foreignOwner = Regex.Matches(sql, @"(\w+)\.S?AUGE_\w+")
            .Where(m => m.Groups[1].Value is not ("TARIFICADOR" or "VEOLIA_SEG"))
            .Select(m => m.Value)
            .ToList();
        Assert.True(foreignOwner.Count == 0, $"{name}: unexpected owner {string.Join(", ", foreignOwner)}");

        var createdUnqualified = Regex.Matches(sql, @"CREATE (?:OR REPLACE )?(?:UNIQUE )?(?:TABLE|INDEX|SEQUENCE|TRIGGER|SYNONYM|VIEW) (\S+)")
            .Select(m => m.Groups[1].Value)
            .Where(objectName => !objectName.Contains('.'))
            .ToList();
        Assert.True(createdUnqualified.Count == 0, $"{name}: created without schema {string.Join(", ", createdUnqualified)}");
    }

    [Theory]
    [MemberData(nameof(Scripts))]
    public void DictionaryChecks_FilterByOwner_NeverUserViews(string name)
    {
        var sql = Executable(name);

        Assert.DoesNotMatch(@"\bUSER_(TABLES|SEQUENCES|INDEXES|TRIGGERS|TAB_COLUMNS|CONSTRAINTS|SYNONYMS|OBJECTS|TAB_PRIVS)\b", sql);
        foreach (Match match in Regex.Matches(sql, @"FROM (?:ALL|DBA)_(?:TABLES|SEQUENCES|INDEXES|TRIGGERS|SYNONYMS|TAB_COLUMNS|CONSTRAINTS|OBJECTS)\b"))
        {
            var end = sql.IndexOf(';', match.Index);
            var clause = sql[match.Index..(end < 0 ? sql.Length : end)];
            Assert.True(clause.Contains("OWNER = '", StringComparison.Ordinal) || clause.Contains("OWNER IN ('", StringComparison.Ordinal),
                $"{name}: no OWNER filter in '{clause}'");
        }
    }

    [Theory]
    [MemberData(nameof(Scripts))]
    public void EveryScript_SaysItRunsAsAdmin_AndNeverDropsOrRevokesOutsideTheCommentedRollback(string name)
    {
        // F0 names the administrator generically (the real database runs them as TARIFICADOR_ADMIN).
        Assert.Contains(name == F0 ? "Ejecutar como un usuario administrador con privilegios ANY" : "Ejecutar como ADMIN", Comments(name));
        // 'DROP ANY TABLE' and similar quoted system privilege names in verification queries are not statements.
        Assert.DoesNotMatch(@"\b(DROP|REVOKE|TRUNCATE)\s+(?!ANY\b)", Executable(name));
        Assert.DoesNotContain("PUBLIC", Executable(name));
        Assert.DoesNotContain("WITH GRANT OPTION", Executable(name));
    }

    [Theory]
    [InlineData(Politica, "AUGE_POLITICACLAVE")]
    [InlineData(LogAcceso, "AUGE_LOGACCESO")]
    [InlineData(Auditoria, "AUGE_AUDITORIA")]
    public void NewTables_AreCreatedInVeoliaSeg_Idempotently_AfterCheckingTheSchemaAndNameClashes(string name, string table)
    {
        var sql = Executable(name);

        Assert.Contains($"FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = '{table}'", sql);
        Assert.Contains($"CREATE TABLE VEOLIA_SEG.{table} (", sql);
        Assert.DoesNotContain("CREATE TABLE TARIFICADOR.", sql);
        Assert.Contains("FROM ALL_USERS WHERE USERNAME = 'VEOLIA_SEG'", sql);
        Assert.Contains("FROM ALL_OBJECTS WHERE OWNER = 'TARIFICADOR'", sql);
        Assert.Contains("OBJECT_TYPE <> 'SYNONYM'", sql);
    }

    [Theory]
    [InlineData(LogAcceso, "SAUGE_LOGACCESO")]
    [InlineData(Auditoria, "SAUGE_AUDITORIA")]
    public void Sequences_AreCreatedInVeoliaSeg_Idempotently(string name, string sequence)
    {
        var sql = Executable(name);

        Assert.Contains($"FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'VEOLIA_SEG' AND SEQUENCE_NAME = '{sequence}'", sql);
        Assert.Contains($"'CREATE SEQUENCE VEOLIA_SEG.{sequence} START WITH 1 INCREMENT BY 1 CACHE 20 NOCYCLE'", sql);
    }

    [Theory]
    [InlineData(LogAcceso, "TRG_LOGACCESO_SOLO_INSERCION", "AUGE_LOGACCESO", "IX_LOAC_FECHA")]
    [InlineData(Auditoria, "TRG_AUDITORIA_SOLO_INSERCION", "AUGE_AUDITORIA", "IX_AUDI_FECHA")]
    public void InsertOnlyTriggersAndIndexes_LiveInVeoliaSeg(string name, string trigger, string table, string index)
    {
        var sql = Executable(name);

        Assert.Contains($"CREATE OR REPLACE TRIGGER VEOLIA_SEG.{trigger} BEFORE UPDATE OR DELETE ON VEOLIA_SEG.{table} FOR EACH ROW", sql);
        Assert.Contains($"FROM ALL_INDEXES WHERE OWNER = 'VEOLIA_SEG' AND INDEX_NAME = '{index}'", sql);
        Assert.Contains($"CREATE INDEX VEOLIA_SEG.{index} ON VEOLIA_SEG.{table} (", sql);
        Assert.Contains($"FROM ALL_TRIGGERS WHERE OWNER = 'VEOLIA_SEG' AND TRIGGER_NAME = '{trigger}'", sql);
    }

    // Least privilege (L12, L20): the policy is editable, logs and audit only take INSERT and SELECT, so
    // TARIFICADOR can neither modify nor delete them; sequences only need SELECT for NEXTVAL.
    [Fact]
    public void Grants_AreExactlyTheLeastPrivilegeSets()
    {
        Assert.Equal(["SELECT, INSERT, UPDATE ON VEOLIA_SEG.AUGE_POLITICACLAVE TO TARIFICADOR"], Grants(Politica));
        Assert.Equal(
            ["SELECT ON VEOLIA_SEG.SAUGE_LOGACCESO TO TARIFICADOR", "SELECT, INSERT ON VEOLIA_SEG.AUGE_LOGACCESO TO TARIFICADOR"],
            Grants(LogAcceso).OrderBy(grant => grant, StringComparer.Ordinal));
        Assert.Equal(
            ["SELECT ON VEOLIA_SEG.SAUGE_AUDITORIA TO TARIFICADOR", "SELECT, INSERT ON VEOLIA_SEG.AUGE_AUDITORIA TO TARIFICADOR"],
            Grants(Auditoria).OrderBy(grant => grant, StringComparer.Ordinal));

        foreach (var name in new[] { F0, SuperAdmin, Seed, Menu, Purga, Fechas })
        {
            Assert.Empty(Grants(name));
        }
    }

    [Fact]
    public void Synonyms_KeepTheSameNamesInTarificador()
    {
        Assert.Equal(["TARIFICADOR.AUGE_POLITICACLAVE FOR VEOLIA_SEG.AUGE_POLITICACLAVE"], Synonyms(Politica));
        Assert.Equal(
            ["TARIFICADOR.AUGE_LOGACCESO FOR VEOLIA_SEG.AUGE_LOGACCESO", "TARIFICADOR.SAUGE_LOGACCESO FOR VEOLIA_SEG.SAUGE_LOGACCESO"],
            Synonyms(LogAcceso).OrderBy(synonym => synonym, StringComparer.Ordinal));
        Assert.Equal(
            ["TARIFICADOR.AUGE_AUDITORIA FOR VEOLIA_SEG.AUGE_AUDITORIA", "TARIFICADOR.SAUGE_AUDITORIA FOR VEOLIA_SEG.SAUGE_AUDITORIA"],
            Synonyms(Auditoria).OrderBy(synonym => synonym, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(Politica, "AUGE_POLITICACLAVE", "'INSERT', 'SELECT', 'UPDATE'")]
    [InlineData(LogAcceso, "AUGE_LOGACCESO", "'INSERT', 'SELECT'")]
    [InlineData(Auditoria, "AUGE_AUDITORIA", "'INSERT', 'SELECT'")]
    public void Verification_ChecksGrantsSynonymsAndNoExtraPrivilege(string name, string table, string allowed)
    {
        var sql = Executable(name);

        Assert.Contains($"FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME = '{table}'", sql);
        Assert.Contains($"AND PRIVILEGE NOT IN ({allowed})", sql);
        Assert.Contains($"FROM ALL_SYNONYMS WHERE OWNER = 'TARIFICADOR' AND SYNONYM_NAME IN ('{table}'", sql);
    }

    // UPDATE ANY / DELETE ANY / DROP ANY TABLE (TRUNCATE) or ALTER ANY TRIGGER on TARIFICADOR would bypass the
    // object grants: the log and audit scripts list them (expected 0 rows), directly or through roles.
    [Theory]
    [InlineData(LogAcceso)]
    [InlineData(Auditoria)]
    public void Verification_ListsSystemPrivilegesThatWouldBypassInsertOnly(string name)
    {
        var sql = Executable(name);

        Assert.Contains("FROM DBA_SYS_PRIVS", sql);
        Assert.Contains("FROM DBA_ROLE_PRIVS", sql);
        foreach (var privilege in new[] { "UPDATE ANY TABLE", "DELETE ANY TABLE", "DROP ANY TABLE", "ALTER ANY TABLE", "ALTER ANY TRIGGER", "DROP ANY TRIGGER" })
        {
            Assert.Contains($"'{privilege}'", sql);
        }
    }

    [Theory]
    [InlineData(Politica, new[] { "AUGE_POLITICACLAVE" }, new string[0])]
    [InlineData(LogAcceso, new[] { "AUGE_LOGACCESO" }, new[] { "SAUGE_LOGACCESO" })]
    [InlineData(Auditoria, new[] { "AUGE_AUDITORIA" }, new[] { "SAUGE_AUDITORIA" })]
    public void Rollback_IsCommented_DropsSynonymsThenRevokesThenDropsObjects(string name, string[] tables, string[] sequences)
    {
        var comments = Comments(name);

        foreach (var table in tables)
        {
            var dropSynonym = comments.IndexOf($"-- DROP SYNONYM TARIFICADOR.{table};", StringComparison.Ordinal);
            var revoke = comments.IndexOf($"FROM TARIFICADOR;", StringComparison.Ordinal);
            var dropTable = comments.IndexOf($"-- DROP TABLE VEOLIA_SEG.{table} PURGE;", StringComparison.Ordinal);
            Assert.True(dropSynonym >= 0 && revoke > dropSynonym && dropTable > revoke, $"{name}: rollback order for {table}");
            Assert.Matches($@"-- REVOKE [A-Z, ]+ ON VEOLIA_SEG\.{table} FROM TARIFICADOR;", comments);
        }

        foreach (var sequence in sequences)
        {
            Assert.Contains($"-- DROP SYNONYM TARIFICADOR.{sequence};", comments);
            Assert.Contains($"-- REVOKE SELECT ON VEOLIA_SEG.{sequence} FROM TARIFICADOR;", comments);
            Assert.Contains($"-- DROP SEQUENCE VEOLIA_SEG.{sequence};", comments);
        }
    }

    // Columns of AUGE_SISUSUARIO and menu 205 stay in the application schema.
    [Theory]
    [MemberData(nameof(TarificadorScripts))]
    public void TarificadorScripts_TouchOnlyTarificadorObjects(string name)
    {
        var sql = Executable(name);

        Assert.Contains("TARIFICADOR.AUGE_", sql);
        Assert.DoesNotContain("VEOLIA_SEG", sql);
    }

    [Fact]
    public void SuperAdminFlag_IsIdempotentOnTarificador()
    {
        var sql = Executable(SuperAdmin);

        Assert.Contains("FROM ALL_TAB_COLUMNS WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO' AND COLUMN_NAME = 'SISU_SUPERADMIN'", sql);
        Assert.Contains("FROM ALL_CONSTRAINTS WHERE OWNER = 'TARIFICADOR' AND CONSTRAINT_NAME = 'CK_SISU_SUPERADMIN'", sql);
        Assert.Contains("'ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD CONSTRAINT CK_SISU_SUPERADMIN CHECK (SISU_SUPERADMIN IN (0, 1))'", sql);
    }

    [Fact]
    public void Seed_TargetsTarificadorSisUsuario()
    {
        var sql = Executable(Seed);

        Assert.Contains("UPDATE TARIFICADOR.AUGE_SISUSUARIO SET SISU_SUPERADMIN = 1 WHERE SISU_ID = v_sisu_id AND SISU_ESTADO = 1;", sql);
        Assert.Contains("FROM TARIFICADOR.AUGE_SISUSUARIO WHERE SISU_SUPERADMIN = 1", sql);
    }

    [Fact]
    public void SisuFechas_ChecksAndAltersTarificadorSisUsuario()
    {
        var sql = Executable(Fechas);

        Assert.Contains("FROM ALL_TAB_COLUMNS WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO' AND COLUMN_NAME = p_columna", sql);
        Assert.Contains("'COMMENT ON COLUMN TARIFICADOR.AUGE_SISUSUARIO.' || p_columna", sql);
    }

    // TARIFICADOR has no DELETE on the log: the retention purge runs as ADMIN against VEOLIA_SEG.
    [Fact]
    public void Purge_RunsAsAdminAgainstVeoliaSeg()
    {
        var sql = Executable(Purga);

        Assert.Contains("DELETE FROM VEOLIA_SEG.AUGE_LOGACCESO WHERE LOAC_FECHA < v_corte AND ROWNUM <= c_lote;", sql);
        Assert.Contains("TARIFICADOR no puede borrar", Comments(Purga));
    }

    [Fact]
    public void Readme_GivesRunOrderBackupsAdminCaveatAndErrorReport()
    {
        var readme = File.ReadAllText(Path.Combine(Folder, "README.md"));
        var order = readme[readme.IndexOf("## Orden de ejecución", StringComparison.Ordinal)..];

        var steps = new[] { F0, SuperAdmin, Politica, Menu, LogAcceso, Fechas, Auditoria, Seed }
            .Select(step => order.IndexOf(step, StringComparison.Ordinal))
            .ToArray();
        Assert.All(steps, position => Assert.True(position >= 0));
        Assert.Equal(steps.OrderBy(position => position), steps);

        foreach (var table in new[] { "AUGE_SISUSUARIO", "AUGE_MENU", "AUGE_USUAMENU" })
        {
            Assert.Contains($"CREATE TABLE TARIFICADOR.BK_{table}_20261126 AS SELECT * FROM TARIFICADOR.{table};", readme);
            Assert.Contains($"DROP TABLE TARIFICADOR.BK_{table}_20261126 PURGE;", readme);
        }

        Assert.Contains("hashes", readme);
        Assert.Contains("fuera del horario laboral", readme);
        Assert.Contains("DDL_LOCK_TIMEOUT", readme);
        Assert.Contains("AUTHENTICATION_TYPE = NONE", readme);
        Assert.Contains("DEFAULT_TABLESPACE = USERS", readme);
        Assert.DoesNotContain("DEFAULT_TABLESPACE = DATA", readme);
        Assert.Contains("TARIFICADOR_ADMIN", readme);
        Assert.Contains("Run Script (F5)", readme);
        Assert.Contains("solo en la primera ejecución", readme);
        Assert.Contains("ORA-20700", readme);
        Assert.Matches(@"\| ORA-01031 \|[^\n]*DELETE ANY TABLE", readme);
        Assert.Contains("UTF-8", readme);
        Assert.Contains("Tools > Preferences > Environment > Encoding", readme);

        Assert.Contains(Purga, readme);
        Assert.Contains("Si la aplicación se conecta como ADMIN", readme);
        Assert.Contains("TARIFICADOR", readme);
        Assert.Contains("ORA-", readme);
    }

    // DBeaver Community (how the user runs them): strip the SQL*Plus-only lines without saving, Alt+X, Stop on error.
    [Fact]
    public void Readme_ExplainsDBeaverCommunityExecution()
    {
        var readme = File.ReadAllText(Path.Combine(Folder, "README.md"));
        var start = readme.IndexOf("## DBeaver Community", StringComparison.Ordinal);
        Assert.True(start >= 0, "README: missing '## DBeaver Community' section");
        var next = readme.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        var section = readme[start..(next < 0 ? readme.Length : next)];

        Assert.Contains("TARIFICADOR_ADMIN", section);
        Assert.Contains("`SET SERVEROUTPUT ON`", section);
        Assert.Contains("`WHENEVER SQLERROR", section);
        Assert.Contains("no guarde", section);
        Assert.Contains("Alt+X", section);
        Assert.Contains("Execute SQL Script", section);
        Assert.Contains("Stop", section);
        Assert.Contains("`/`", section);
    }
}
