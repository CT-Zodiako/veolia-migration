using System.Text.RegularExpressions;

namespace Veolia.Api.Tests;

/// <summary>
/// T6 (odd/tasks/seguridad.md S1-S4, L24, supersedes the T5 schema split of L20): the versioned security
/// scripts (never executed by the tests) are run connected as TARIFICADOR, the owner of the application
/// schema, and create every new object (policy, access log and audit tables, their sequences, indexes and
/// insert-only triggers) directly in TARIFICADOR. Every name is qualified with TARIFICADOR so nothing depends
/// on CURRENT_SCHEMA. There is no second schema: no synonyms, no object grants and no ANY privileges. The
/// abandoned second schema was never created in the database (L26), so neither the scripts nor the README
/// mention it; ANY privileges appear only in the README's optional note on revoking them from the admin user.
/// </summary>
public sealed class SeguridadAccesosT5ScriptTests
{
    private const string RemovedF0 = "F0-T5-ESQUEMA_VEOLIA_SEG.sql";
    private const string SuperAdmin = "F6-T1-SISU_SUPERADMIN.sql";
    private const string Seed = "F6-T1-SEED_SUPERADMIN.sql";
    private const string Politica = "F2-T2-POLITICACLAVE.sql";
    private const string Menu = "F2-T2-MENU_MODULO_SEGURIDAD.sql";
    private const string LogAcceso = "F4-T3-LOGACCESO.sql";
    private const string Purga = "F4-T3-LOGACCESO_PURGA.sql";
    private const string Fechas = "F5-T4-SISU_FECHAS.sql";
    private const string Auditoria = "F5-T4-AUDITORIA.sql";
    private const string RevokeNoteHeading = "## Opcional: retirar privilegios del usuario administrador";
    private const string SecondSchema = "VEOLIA_SEG";

    private static readonly string[] AllScripts = [SuperAdmin, Seed, Politica, Menu, LogAcceso, Purga, Fechas, Auditoria];

    public static TheoryData<string> Scripts() => new(AllScripts);

    private static string Folder => Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Veolia.Api", "Database", "SeguridadAccesos");

    private static string Raw(string name) => File.ReadAllText(Path.Combine(Folder, name));

    private static string Readme() => Raw("README.md");

    private static string Collapse(string text) => Regex.Replace(text, @"\s+", " ");

    // What SQL Developer / DBeaver run: line comments removed, whitespace collapsed.
    private static string Executable(string name) => Collapse(Regex.Replace(Raw(name), @"--[^\n]*", " "));

    // Only the comment lines (header, verification notes and the commented rollback).
    private static string Comments(string name) => string.Join("\n",
        Raw(name).Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith("--", StringComparison.Ordinal)));

    private static string Section(string readme, string heading)
    {
        var start = readme.IndexOf(heading, StringComparison.Ordinal);
        Assert.True(start >= 0, $"README: missing '{heading}' section");
        var next = readme.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        return readme[start..(next < 0 ? readme.Length : next)];
    }

    private static string ReadmeWithoutRevokeNote()
    {
        var readme = Readme();
        return readme.Replace(Section(readme, RevokeNoteHeading), string.Empty, StringComparison.Ordinal);
    }

    // The text that must never describe a second schema, synonyms, object grants or ANY privileges.
    private static void AssertNoSchemaSplit(string what, string text)
    {
        Assert.False(text.Contains(SecondSchema, StringComparison.OrdinalIgnoreCase), $"{what}: mentions {SecondSchema}");
        Assert.False(text.Contains("DROP USER", StringComparison.OrdinalIgnoreCase), $"{what}: drops a user");
        Assert.False(Regex.IsMatch(text, @"(?i)synonym|sin[oó]nimo"), $"{what}: mentions synonyms");
        Assert.False(Regex.IsMatch(text, @"\bANY\b"), $"{what}: mentions ANY privileges");
        Assert.False(Regex.IsMatch(text, @"\bGRANT\b"), $"{what}: mentions GRANT");
        Assert.False(text.Contains("F0-", StringComparison.Ordinal), $"{what}: mentions the removed F0 script");
    }

    [Fact]
    public void F0SchemaScript_IsRemoved_AndOnlyTheEightScriptsRemain()
    {
        Assert.False(File.Exists(Path.Combine(Folder, RemovedF0)), $"{RemovedF0} must be removed");
        Assert.Equal(
            AllScripts.Order(StringComparer.Ordinal),
            Directory.GetFiles(Folder, "*.sql").Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Scripts))]
    public void NoScript_MentionsASecondSchemaSynonymsGrantsOrAnyPrivileges(string name)
    {
        var raw = Raw(name);

        AssertNoSchemaSplit(name, raw);
        // DBA_ views need privileges that TARIFICADOR does not have; PUBLIC would widen access.
        Assert.DoesNotContain("DBA_", raw);
        Assert.DoesNotContain("PUBLIC", Executable(name));
        Assert.False(Regex.IsMatch(raw, @"\bADMIN\b"), $"{name}: still says it runs as ADMIN");
    }

    [Theory]
    [MemberData(nameof(Scripts))]
    public void EveryAugeObject_IsQualifiedWithTarificador(string name)
    {
        var sql = Executable(name);

        var unqualified = Regex.Matches(sql, @"(?<![\w.'])S?AUGE_\w+").Select(m => m.Value).ToList();
        Assert.True(unqualified.Count == 0, $"{name}: unqualified {string.Join(", ", unqualified)}");

        var foreignOwner = Regex.Matches(sql, @"(\w+)\.S?AUGE_\w+")
            .Where(m => m.Groups[1].Value != "TARIFICADOR")
            .Select(m => m.Value)
            .ToList();
        Assert.True(foreignOwner.Count == 0, $"{name}: unexpected owner {string.Join(", ", foreignOwner)}");

        var notInTarificador = Regex.Matches(sql, @"CREATE (?:OR REPLACE )?(?:UNIQUE )?(?:TABLE|INDEX|SEQUENCE|TRIGGER|VIEW) (\S+)")
            .Select(m => m.Groups[1].Value)
            .Where(objectName => !objectName.StartsWith("TARIFICADOR.", StringComparison.Ordinal))
            .ToList();
        Assert.True(notInTarificador.Count == 0, $"{name}: created outside TARIFICADOR {string.Join(", ", notInTarificador)}");

        foreach (Match on in Regex.Matches(sql, @"\bON (\S+) \("))
        {
            Assert.StartsWith("TARIFICADOR.", on.Groups[1].Value, StringComparison.Ordinal);
        }
    }

    // ALL_ views filtered by OWNER = 'TARIFICADOR' give the same answer whoever is connected (never USER_ views).
    [Theory]
    [MemberData(nameof(Scripts))]
    public void DictionaryChecks_FilterByTarificadorOwner_NeverUserViews(string name)
    {
        var sql = Executable(name);

        Assert.DoesNotMatch(@"\bUSER_(TABLES|SEQUENCES|INDEXES|TRIGGERS|TAB_COLUMNS|CONSTRAINTS|SYNONYMS|OBJECTS|TAB_PRIVS)\b", sql);
        foreach (Match match in Regex.Matches(sql, @"FROM ALL_(?:TABLES|SEQUENCES|INDEXES|TRIGGERS|TAB_COLUMNS|CONSTRAINTS|OBJECTS)\b"))
        {
            var end = sql.IndexOf(';', match.Index);
            var clause = sql[match.Index..(end < 0 ? sql.Length : end)];
            Assert.True(clause.Contains("OWNER = 'TARIFICADOR'", StringComparison.Ordinal), $"{name}: no TARIFICADOR owner filter in '{clause}'");
        }
    }

    [Theory]
    [MemberData(nameof(Scripts))]
    public void EveryScript_SaysItRunsConnectedAsTarificador_AndNeverDropsOrRevokesOutsideTheCommentedRollback(string name)
    {
        Assert.Contains("Ejecutar conectado como TARIFICADOR", Collapse(Comments(name).Replace("--", " ")));
        Assert.DoesNotMatch(@"\b(DROP|REVOKE|TRUNCATE)\s", Executable(name));
        Assert.DoesNotContain("WITH GRANT OPTION", Executable(name));
    }

    // Real database (L23): TARIFICADOR's default tablespace is USERS and there is no DATA tablespace.
    [Theory]
    [MemberData(nameof(Scripts))]
    public void Scripts_NeverNameTheDataTablespace(string name)
    {
        var raw = Raw(name);

        Assert.DoesNotMatch(@"\bDATA\b", raw);
        foreach (Match tablespace in Regex.Matches(raw, @"TABLESPACE\s+(\w+)"))
        {
            Assert.Equal("USERS", tablespace.Groups[1].Value);
        }
    }

    [Theory]
    [InlineData(Politica, "AUGE_POLITICACLAVE")]
    [InlineData(LogAcceso, "AUGE_LOGACCESO")]
    [InlineData(Auditoria, "AUGE_AUDITORIA")]
    public void NewTables_AreCreatedInTarificador_Idempotently(string name, string table)
    {
        var sql = Executable(name);

        Assert.Contains($"FROM ALL_TABLES WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = '{table}'", sql);
        Assert.Contains($"CREATE TABLE TARIFICADOR.{table} (", sql);
        Assert.Contains($"COMMENT ON TABLE TARIFICADOR.{table} IS", sql);
        Assert.Contains("ya existia; no se modifico.", sql);
    }

    [Theory]
    [InlineData(LogAcceso, "SAUGE_LOGACCESO")]
    [InlineData(Auditoria, "SAUGE_AUDITORIA")]
    public void Sequences_AreCreatedInTarificador_Idempotently(string name, string sequence)
    {
        var sql = Executable(name);

        Assert.Contains($"FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'TARIFICADOR' AND SEQUENCE_NAME = '{sequence}'", sql);
        Assert.Contains($"'CREATE SEQUENCE TARIFICADOR.{sequence} START WITH 1 INCREMENT BY 1 CACHE 20 NOCYCLE'", sql);
    }

    [Theory]
    [InlineData(LogAcceso, "TRG_LOGACCESO_SOLO_INSERCION", "AUGE_LOGACCESO", new[] { "IX_LOAC_FECHA", "IX_LOAC_SISU_FECHA", "IX_LOAC_CORREO_FECHA" })]
    [InlineData(Auditoria, "TRG_AUDITORIA_SOLO_INSERCION", "AUGE_AUDITORIA", new[] { "IX_AUDI_FECHA", "IX_AUDI_ACTOR_FECHA", "IX_AUDI_TIPO_FECHA", "IX_AUDI_OBJETIVO_FECHA" })]
    public void InsertOnlyTriggersAndIndexes_LiveInTarificador_AndAreVerified(string name, string trigger, string table, string[] indexes)
    {
        var sql = Executable(name);

        Assert.Contains($"CREATE OR REPLACE TRIGGER TARIFICADOR.{trigger} BEFORE UPDATE OR DELETE ON TARIFICADOR.{table} FOR EACH ROW", sql);
        foreach (var index in indexes)
        {
            Assert.Contains($"FROM ALL_INDEXES WHERE OWNER = 'TARIFICADOR' AND INDEX_NAME = '{index}'", sql);
            Assert.Contains($"CREATE INDEX TARIFICADOR.{index} ON TARIFICADOR.{table} (", sql);
        }

        // Verification at the end: table, indexes and the trigger ENABLED, all in TARIFICADOR.
        Assert.Contains($"FROM ALL_TABLES WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = '{table}';", sql);
        Assert.Contains($"FROM ALL_INDEXES WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = '{table}' ORDER BY INDEX_NAME;", sql);
        Assert.Contains($"SELECT OWNER, TRIGGER_NAME, STATUS FROM ALL_TRIGGERS WHERE OWNER = 'TARIFICADOR' AND TRIGGER_NAME = '{trigger}';", sql);
    }

    [Fact]
    public void Politica_SeedsTheDefaultRowInTarificador_AndVerifiesIt()
    {
        var sql = Executable(Politica);

        Assert.Contains("MERGE INTO TARIFICADOR.AUGE_POLITICACLAVE t USING (SELECT 1 AS POCL_ID FROM DUAL) src ON (t.POCL_ID = src.POCL_ID) WHEN NOT MATCHED THEN", sql);
        Assert.DoesNotContain("WHEN MATCHED", sql);
        Assert.Contains("FROM TARIFICADOR.AUGE_POLITICACLAVE;", sql);
    }

    [Theory]
    [InlineData(Politica, new[] { "AUGE_POLITICACLAVE" }, new string[0], new string[0])]
    [InlineData(LogAcceso, new[] { "AUGE_LOGACCESO" }, new[] { "SAUGE_LOGACCESO" }, new[] { "TRG_LOGACCESO_SOLO_INSERCION" })]
    [InlineData(Auditoria, new[] { "AUGE_AUDITORIA" }, new[] { "SAUGE_AUDITORIA" }, new[] { "TRG_AUDITORIA_SOLO_INSERCION" })]
    public void Rollback_IsCommented_AndTargetsTarificador(string name, string[] tables, string[] sequences, string[] triggers)
    {
        var comments = Comments(name);

        foreach (var table in tables)
        {
            Assert.Contains($"-- DROP TABLE TARIFICADOR.{table} PURGE;", comments);
        }

        foreach (var trigger in triggers)
        {
            var dropTrigger = comments.IndexOf($"-- DROP TRIGGER TARIFICADOR.{trigger};", StringComparison.Ordinal);
            var dropTable = comments.IndexOf($"-- DROP TABLE TARIFICADOR.{tables[0]} PURGE;", StringComparison.Ordinal);
            Assert.True(dropTrigger >= 0 && dropTable > dropTrigger, $"{name}: rollback order for {trigger}");
        }

        foreach (var sequence in sequences)
        {
            Assert.Contains($"-- DROP SEQUENCE TARIFICADOR.{sequence};", comments);
        }

        Assert.DoesNotContain("REVOKE", comments);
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

    // The manual retention purge runs as the owner TARIFICADOR (the trigger only lets rows of 12 months or more go).
    [Fact]
    public void Purge_RunsConnectedAsTarificador_AndStaysManual()
    {
        var sql = Executable(Purga);

        Assert.Contains("DELETE FROM TARIFICADOR.AUGE_LOGACCESO WHERE LOAC_FECHA < v_corte AND ROWNUM <= c_lote;", sql);
        Assert.Contains("FROM TARIFICADOR.AUGE_LOGACCESO WHERE LOAC_FECHA < ADD_MONTHS(SYSTIMESTAMP, -12);", sql);
        Assert.Contains("NO se ejecuta solo", Comments(Purga));
        Assert.DoesNotMatch(@"(?m)^\s*BEGIN\s+DBMS_SCHEDULER", Raw(Purga));
    }

    [Fact]
    public void Readme_GivesRunOrderAsTarificador_BackupsAndErrorReport()
    {
        var readme = Readme();
        var order = Section(readme, "## Orden de ejecución");

        var steps = new[] { SuperAdmin, Politica, Menu, LogAcceso, Fechas, Auditoria, Seed }
            .Select(step => order.IndexOf(step, StringComparison.Ordinal))
            .ToArray();
        Assert.All(steps, position => Assert.True(position >= 0));
        Assert.Equal(steps.OrderBy(position => position), steps);

        var backup = Section(readme, "## Antes de empezar: respaldo");
        var dropBackup = Section(readme, "## Después de verificar el despliegue: borrar los respaldos");
        foreach (var table in new[] { "AUGE_SISUSUARIO", "AUGE_MENU", "AUGE_USUAMENU" })
        {
            Assert.Contains($"CREATE TABLE TARIFICADOR.BK_{table}_20261126 AS SELECT * FROM TARIFICADOR.{table};", backup);
            Assert.Contains($"DROP TABLE TARIFICADOR.BK_{table}_20261126 PURGE;", dropBackup);
        }

        Assert.Contains("conectado como **TARIFICADOR**", readme);
        Assert.Contains("hashes", readme);
        Assert.Contains("fuera del horario laboral", readme);
        Assert.Contains("DDL_LOCK_TIMEOUT", readme);
        Assert.Contains("USERS", readme);
        Assert.DoesNotMatch(@"\bDATA\b", readme);
        Assert.Contains("Run Script (F5)", readme);
        Assert.Contains("UTF-8", readme);
        Assert.Contains("Tools > Preferences > Environment > Encoding", readme);
        Assert.Contains(Purga, readme);
        Assert.Contains("CURRENT_SCHEMA", readme);

        var errors = Section(readme, "## Si aparece un error ORA-");
        foreach (var code in new[] { "ORA-00054", "ORA-00904", "ORA-00955", "ORA-01031", "ORA-01950", "ORA-20601", "ORA-20621" })
        {
            Assert.Matches($@"\| {code}[ ,|]", errors);
        }

        foreach (var obsolete in new[] { "ORA-20700", "ORA-20400", "ORA-20500", "ORA-20620", "ORA-20403", "ORA-20502", "ORA-20622", "ORA-00959" })
        {
            Assert.DoesNotContain(obsolete, readme);
        }
    }

    [Fact]
    public void Readme_OutsideTheRevokeNote_HasNoSecondSchemaSynonymsGrantsOrAnyPrivileges()
    {
        var rest = ReadmeWithoutRevokeNote();

        AssertNoSchemaSplit("README (outside the revoke note)", rest);
        Assert.DoesNotContain("TARIFICADOR_ADMIN", rest);
        Assert.DoesNotContain("REVOKE", rest);
    }

    // L26/L29: the second schema was never created, so neither the README (not even its revoke note) nor the
    // bitacora names it or carries a cleanup of it (no account drop, no dictionary check of its objects).
    [Theory]
    [InlineData("README.md")]
    [InlineData("BITACORA-BD.md")]
    public void Docs_HaveNoSecondSchemaOrItsCleanup_Anywhere(string doc)
    {
        var text = Raw(doc);

        Assert.DoesNotContain(SecondSchema, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DROP USER", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DBA_OBJECTS", text);
        Assert.DoesNotContain("## Limpieza", text);
    }

    // L29 (DBA_SYS_PRIVS): of the ANY privileges only SELECT ANY TABLE is granted, to TARIFICADOR_ADMIN; the scripts do
    // not need it, revoking it is optional and done by an admin user, never by the scripts. The other three were not
    // granted to TARIFICADOR or TARIFICADOR_ADMIN, so there is nothing to revoke for them.
    [Fact]
    public void Readme_RevokeNote_OptionallyRevokesOnlySelectAnyTableFromTheAdminUser()
    {
        var note = Section(Readme(), RevokeNoteHeading);

        Assert.Contains("no lo necesitan", note);
        Assert.Contains("TARIFICADOR_ADMIN", note);
        Assert.Matches(@"(?i)opcional", note);
        Assert.Contains("REVOKE SELECT ANY TABLE FROM TARIFICADOR_ADMIN;", note);
        Assert.Equal(1, Regex.Matches(note, @"\bREVOKE ").Count);
        foreach (var privilege in new[] { "SELECT ANY SEQUENCE", "CREATE ANY SYNONYM", "SELECT ANY DICTIONARY" })
        {
            Assert.Contains(privilege, note);
        }

        Assert.Contains("no se otorgaron a TARIFICADOR ni a TARIFICADOR_ADMIN", note);
        Assert.DoesNotContain("CASCADE", note);

        // L27/L30: the API connects with the user configured in ConnectionStrings:Oracle (locally on 2026-11-26
        // tarificador_admin, with role DBA) and switches CURRENT_SCHEMA, so it reaches TARIFICADOR objects through that
        // user's privileges: the warning must come before the REVOKE statement. The committed connection string names
        // another user, so the README must not present tarificador_admin as the configured User Id.
        var warning = note.IndexOf("**No lo retire mientras la API se conecte con ese usuario**", StringComparison.Ordinal);
        Assert.True(warning >= 0 && warning < note.IndexOf("REVOKE ", StringComparison.Ordinal), "revoke note: warning missing or after the REVOKE statements");
        Assert.Contains("con el usuario configurado en `ConnectionStrings:Oracle`", note);
        Assert.Contains("en el entorno local de pruebas del 2026-11-26, `tarificador_admin`, que tiene el rol DBA", note);
        Assert.DoesNotContain("User Id=", note);
        Assert.Contains("necesita SELECT, INSERT y UPDATE sobre las tablas nuevas de TARIFICADOR y SELECT sobre `SAUGE_LOGACCESO` y `SAUGE_AUDITORIA`", note);
        Assert.Contains("rol DBA, por ser el propietario o por permisos explícitos", note);
        Assert.Contains("Los scripts no otorgan ningún permiso.", note);
        Assert.Contains("`ALTER SESSION SET CURRENT_SCHEMA = TARIFICADOR`", note);
        Assert.Contains("backend/Veolia.Api/Shared/Data/OracleConnectionFactory.cs", note);
        Assert.Contains("se conecte como TARIFICADOR", note);
    }

    // L27: every statement actually run against the database for this feature is logged, append-only, in a
    // versioned bitacora next to the scripts, linked from the README.
    [Fact]
    public void Bitacora_LogsTheStatementsAlreadyRun_AndIsLinkedFromTheReadme()
    {
        Assert.Contains("[BITACORA-BD.md](BITACORA-BD.md)", ReadmeWithoutRevokeNote());

        var bitacora = Raw("BITACORA-BD.md");
        Assert.Contains("| Fecha | Base (host) | Usuario conectado | Qué se ejecutó | Resultado / verificación |", bitacora);
        Assert.Contains("solo se agregan", bitacora);
        Assert.Contains("la más reciente al final", bitacora);
        Assert.Contains("| 2026-11-26 | `192.168.13.35:1521` |", bitacora);
        Assert.DoesNotContain("a confirmar", bitacora);

        // L29: the grants row records only what DBA_SYS_PRIVS confirmed; the other three privileges appear only in its
        // result, as not granted.
        // A4: the grant is recorded as observed in the dictionary, not as a statement known to have been executed.
        var rows = bitacora.Split('\n');
        var grantsRow = Array.FindIndex(rows, line => line.Contains("Observado en DBA_SYS_PRIVS (2026-11-26): TARIFICADOR_ADMIN tiene SELECT ANY TABLE (sin ADMIN OPTION); reportado por el usuario como otorgado ese día", StringComparison.Ordinal));
        Assert.True(grantsRow >= 0, "bitacora: grants row not stated as observed");
        var grants = rows[grantsRow];
        Assert.DoesNotContain("Otorgamiento", bitacora);

        // L30: the role check is a query (no change), appended after the earlier rows.
        var roleRow = Array.FindIndex(rows, line => line.Contains("USER_ROLE_PRIVS", StringComparison.Ordinal));
        Assert.True(roleRow > grantsRow, "bitacora: USER_ROLE_PRIVS row missing or not appended after the grants row");
        Assert.StartsWith("| 2026-11-26 | `192.168.13.35:1521` | TARIFICADOR_ADMIN |", rows[roleRow]);
        Assert.Contains("`DBA NO YES`", rows[roleRow]);
        Assert.Contains("rol DBA, sin ADMIN OPTION, rol por defecto", rows[roleRow]);
        Assert.Contains("Consulta, sin cambios.", rows[roleRow]);
        const string confirmado = "confirmado con DBA_SYS_PRIVS 2026-11-26; SELECT ANY SEQUENCE, CREATE ANY SYNONYM y SELECT ANY DICTIONARY no figuran para TARIFICADOR ni TARIFICADOR_ADMIN";
        var resultado = grants.IndexOf(confirmado, StringComparison.Ordinal);
        Assert.True(resultado >= 0, "bitacora: grants row without the DBA_SYS_PRIVS confirmation");
        foreach (var privilege in new[] { "SELECT ANY SEQUENCE", "CREATE ANY SYNONYM", "SELECT ANY DICTIONARY" })
        {
            Assert.True(grants.IndexOf(privilege, StringComparison.Ordinal) > resultado, $"bitacora: {privilege} recorded as granted");
        }

        foreach (var table in new[] { "AUGE_SISUSUARIO", "AUGE_MENU", "AUGE_USUAMENU" })
        {
            Assert.Contains($"`CREATE TABLE TARIFICADOR.BK_{table}_20261126 AS SELECT * FROM TARIFICADOR.{table};`", bitacora);
        }

        Assert.Contains("COUNT(*) original = copia en las 3 tablas", bitacora);
        Assert.Contains("No se creó ningún esquema separado", bitacora);
        Assert.Contains("esquema aparte del plan anterior", bitacora);

        var pendiente = Section(bitacora, "## Pendiente");
        var steps = new[] { SuperAdmin, Politica, Menu, LogAcceso, Fechas, Auditoria, Seed }
            .Select(step => pendiente.IndexOf(step, StringComparison.Ordinal))
            .ToArray();
        Assert.All(steps, position => Assert.True(position >= 0));
        Assert.Equal(steps.OrderBy(position => position), steps);
        Assert.DoesNotContain(Purga, pendiente);
    }

    // DBeaver Community (how the user runs them): connection TARIFICADOR, strip the SQL*Plus-only lines without
    // saving, Alt+X, Stop on error.
    [Fact]
    public void Readme_ExplainsDBeaverCommunityExecution_ConnectedAsTarificador()
    {
        var section = Section(Readme(), "## DBeaver Community");

        Assert.Contains("**TARIFICADOR**", section);
        Assert.DoesNotContain("TARIFICADOR_ADMIN", section);
        Assert.Contains("`SET SERVEROUTPUT ON`", section);
        Assert.Contains("`WHENEVER SQLERROR", section);
        Assert.Contains("no guarde", section);
        Assert.Contains("Alt+X", section);
        Assert.Contains("Execute SQL Script", section);
        Assert.Contains("Stop", section);
        Assert.Contains("`/`", section);
    }
}
