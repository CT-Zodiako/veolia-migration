using System.Text.RegularExpressions;

namespace Veolia.Api.Tests;

/// <summary>
/// T7 (odd/tasks/seguridad.md S1-S4, L35, back to the T5 schema split of L20 and superseding the T6 TARIFICADOR-only
/// layout of L24): the versioned security scripts (never executed by the tests) are run connected as the admin user
/// TARIFICADOR_ADMIN (role DBA, L30), so every object they touch is schema-explicit. The new tables, sequences,
/// indexes and insert-only triggers live in the schema-only account VEOLIA_SEG (NO AUTHENTICATION, tablespace USERS,
/// L23); TARIFICADOR sees them through private synonyms with the same names (the app keeps unqualified names under
/// CURRENT_SCHEMA = TARIFICADOR) and gets only the grants it needs: policy SELECT/INSERT/UPDATE, logs and audit
/// SELECT/INSERT, sequences SELECT. Columns of TARIFICADOR.AUGE_SISUSUARIO and menu 205 stay in TARIFICADOR.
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
    private const string Roles = "F1-T2-ROLES.sql";
    private const string MenuRoles = "F1-T2b-MENU_ROLES.sql";
    private const string Menu205Desactivar = "F2-T9-MENU_205_DESACTIVAR.sql"; // T9 (S2, S6): optional, deactivates menu 205.
    private const string SegundoFactor = "F3-T2-SEGUNDO_FACTOR.sql"; // odd/tasks/doble-factor.md T2: 2FA tables in VEOLIA_SEG.
    private const string ApiKeys = "F7-T2-APIKEYS.sql"; // odd/tasks/apikeys.md T2: API keys shared with APItarifasOCI.
    private const string DobleFactorUsuario = "F8-T1-SISU_DOBLEFACTOR.sql"; // odd/tasks/doble-factor-por-usuario.md T1: per-user 2FA flag.
    private const string PoliticaCantidades = "F9-T1-POLITICACLAVE_CANTIDADES.sql"; // odd/tasks/politica-clave-parametrizable.md T1: counts + attempts.
    private const string SisuBloqueo = "F9-T2-SISU_BLOQUEO.sql"; // odd/tasks/politica-clave-parametrizable.md T2: per-user lockout columns.
    private const string RevokeNoteHeading = "## Opcional: retirar privilegios del usuario administrador";
    private const string AdminUser = "TARIFICADOR_ADMIN";

    private static readonly string[] AllScripts = [F0, SuperAdmin, Seed, Politica, Menu, LogAcceso, Purga, Fechas, Auditoria, Roles, MenuRoles, Menu205Desactivar, SegundoFactor, ApiKeys, DobleFactorUsuario, PoliticaCantidades, SisuBloqueo];

    public static TheoryData<string> Scripts() => new(AllScripts);

    public static TheoryData<string> TarificadorScripts() => new([SuperAdmin, Seed, Menu, Fechas, MenuRoles, Menu205Desactivar, SisuBloqueo]);

    public static TheoryData<string> VeoliaSegTableScripts() => new([Politica, LogAcceso, Auditoria, SegundoFactor, ApiKeys]);

    private static string Folder => Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Veolia.Api", "Database", "SeguridadAccesos");

    private static string Raw(string name) => File.ReadAllText(Path.Combine(Folder, name));

    private static string Readme() => Raw("README.md");

    private static string Collapse(string text) => Regex.Replace(text, @"\s+", " ");

    // What SQL Developer / DBeaver run: line comments removed, whitespace collapsed.
    private static string Executable(string name) => Collapse(Regex.Replace(Raw(name), @"--[^\n]*", " "));

    // Only the comment lines (header, verification notes and the commented rollback).
    private static string Comments(string name) => string.Join("\n",
        Raw(name).Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith("--", StringComparison.Ordinal)));

    private static string CommentProse(string name) => Collapse(Comments(name).Replace("--", " "));

    private static string Section(string readme, string heading)
    {
        var start = readme.IndexOf(heading, StringComparison.Ordinal);
        Assert.True(start >= 0, $"README: missing '{heading}' section");
        var next = readme.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        return readme[start..(next < 0 ? readme.Length : next)];
    }

    // Object grants only: the privilege list is plain words and commas (a quoted system privilege name such as
    // 'GRANT ANY OBJECT PRIVILEGE' in a verification query is not a grant).
    private static HashSet<string> Grants(string name) => Regex.Matches(Executable(name), @"\bGRANT\s+([A-Z][A-Z, ]*?)\s+ON\s+([\w.]+)\s+TO\s+(\w+)\s*;")
        .Select(m => $"{m.Groups[1].Value} ON {m.Groups[2].Value} TO {m.Groups[3].Value}")
        .ToHashSet();

    private static HashSet<string> Synonyms(string name) => Regex.Matches(Executable(name), @"CREATE OR REPLACE SYNONYM (\S+) FOR ([^;\s]+)\s*;")
        .Select(m => $"{m.Groups[1].Value} FOR {m.Groups[2].Value}")
        .ToHashSet();

    [Fact]
    public void F0SchemaScript_IsBack_AndOnlyTheSeventeenScriptsExist()
    {
        Assert.True(File.Exists(Path.Combine(Folder, F0)), $"{F0} missing");
        Assert.Equal(
            AllScripts.Order(StringComparer.Ordinal),
            Directory.GetFiles(Folder, "*.sql").Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    // Real database (L23): TARIFICADOR's default tablespace is USERS and there is no DATA tablespace.
    [Fact]
    public void F0_CreatesVeoliaSegAsSchemaOnlyAccount_Idempotently_WithQuotaOnUsers()
    {
        var sql = Executable(F0);
        var comments = Comments(F0);

        Assert.Contains("FROM ALL_USERS WHERE USERNAME = 'TARIFICADOR'", sql);
        Assert.Contains("FROM ALL_USERS WHERE USERNAME = 'VEOLIA_SEG'", sql);
        Assert.Contains("'CREATE USER VEOLIA_SEG NO AUTHENTICATION DEFAULT TABLESPACE USERS QUOTA UNLIMITED ON USERS'", sql);
        Assert.Contains("'ALTER USER VEOLIA_SEG QUOTA UNLIMITED ON USERS'", sql);
        Assert.DoesNotContain("IDENTIFIED", sql);
        Assert.Matches(@"-- .*IDENTIFIED BY .*ACCOUNT LOCK", comments);
        Assert.DoesNotMatch(@"\bGRANT\s+[A-Z, ]+\s+TO\s+VEOLIA_SEG\b", sql);
        Assert.DoesNotContain("Autonomous", comments);

        Assert.Contains("FROM DBA_USERS WHERE USERNAME = 'VEOLIA_SEG'", sql);
        Assert.Contains("SELECT USERNAME, AUTHENTICATION_TYPE,", sql);
        Assert.Contains("DEFAULT_TABLESPACE = USERS", comments);
        Assert.Contains("FROM DBA_TS_QUOTAS WHERE USERNAME = 'VEOLIA_SEG'", sql);
        Assert.Contains("Verificacion 2: cuota en USERS", comments);
        Assert.Contains("-- DROP USER VEOLIA_SEG CASCADE;", comments);
    }

    // L36/L38: VEOLIA_SEG already exists in the test database. F0 never recreates it and, before touching it, fails with
    // an application error (not a warning) unless the account is NO AUTHENTICATION (NONE) on tablespace USERS; only then
    // does it run ALTER USER ... QUOTA.
    [Fact]
    public void F0_ExistingAccount_IsNotRecreated_AndFailsUnlessNoAuthenticationOnUsers()
    {
        var sql = Executable(F0);

        Assert.Single(Regex.Matches(sql, "EXECUTE IMMEDIATE 'CREATE USER "));
        var exists = sql.IndexOf("ELSE", sql.IndexOf("'CREATE USER VEOLIA_SEG", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(exists > 0, "F0: no branch for an existing VEOLIA_SEG");
        var existingBranch = sql[exists..sql.IndexOf("END IF; END;", exists, StringComparison.Ordinal)];

        Assert.Contains("SELECT AUTHENTICATION_TYPE, DEFAULT_TABLESPACE INTO v_autenticacion, v_tablespace FROM DBA_USERS WHERE USERNAME = 'VEOLIA_SEG';", existingBranch);
        var authCheck = existingBranch.IndexOf("IF v_autenticacion <> 'NONE' THEN RAISE_APPLICATION_ERROR(-20701,", StringComparison.Ordinal);
        var tablespaceCheck = existingBranch.IndexOf("IF v_tablespace <> 'USERS' THEN RAISE_APPLICATION_ERROR(-20702,", StringComparison.Ordinal);
        var quota = existingBranch.IndexOf("'ALTER USER VEOLIA_SEG QUOTA UNLIMITED ON USERS'", StringComparison.Ordinal);
        Assert.True(authCheck >= 0, "F0: no ORA-20701 for an existing account that is not NONE");
        Assert.True(tablespaceCheck >= 0, "F0: no ORA-20702 for an existing account whose DEFAULT_TABLESPACE is not USERS");
        Assert.True(quota > authCheck && quota > tablespaceCheck, "F0: ALTER USER must run only after both checks");
        Assert.DoesNotContain("AVISO", sql);
        Assert.DoesNotContain("'CREATE USER ", existingBranch);
    }

    // L38: ALTER USER ... QUOTA changes the account (grants the quota again); it is not described as a read-only check.
    [Fact]
    public void F0_AndReadme_DescribeTheQuotaAlterUserAsAChange()
    {
        var prose = CommentProse(F0);
        var order = Section(Readme(), "## Orden de ejecución");

        Assert.DoesNotContain("ni se cambia", prose);
        Assert.DoesNotContain("confirma", prose);
        Assert.DoesNotContain("confirmada", Executable(F0));
        Assert.Contains("ALTER USER VEOLIA_SEG QUOTA UNLIMITED ON USERS", prose);
        Assert.Contains("vuelve a otorgar la cuota", prose);

        Assert.DoesNotContain("confirma la cuota", order);
        Assert.Contains("`ALTER USER VEOLIA_SEG QUOTA UNLIMITED ON USERS`", order);
        Assert.Contains("vuelve a otorgar la cuota", order);
        Assert.Contains("ORA-20701", order);
        Assert.Contains("ORA-20702", order);
    }

    // L29/L30/L35: TARIFICADOR_ADMIN holds the ANY privileges through role DBA and only SELECT ANY TABLE directly.
    // The check must read the effective privileges of the session (SESSION_PRIVS, roles included), never the
    // direct grants of DBA_SYS_PRIVS / USER_SYS_PRIVS, or it reports privileges as missing that the role provides.
    [Fact]
    public void F0_PrivilegeCheck_ReadsEffectiveSessionPrivileges_RolesIncluded()
    {
        var sql = Executable(F0);
        var raw = Raw(F0);

        Assert.Contains("WHERE p.PRIVILEGE NOT IN (SELECT PRIVILEGE FROM SESSION_PRIVS);", sql);
        foreach (var directOnly in new[] { "DBA_SYS_PRIVS", "USER_SYS_PRIVS", "DBA_ROLE_PRIVS", "USER_ROLE_PRIVS" })
        {
            Assert.DoesNotContain(directOnly, raw);
        }

        foreach (var privilege in new[] { "CREATE USER", "ALTER USER", "CREATE ANY TABLE", "ALTER ANY TABLE", "COMMENT ANY TABLE", "CREATE ANY INDEX",
                     "CREATE ANY SEQUENCE", "SELECT ANY SEQUENCE", "CREATE ANY TRIGGER", "CREATE ANY SYNONYM", "GRANT ANY OBJECT PRIVILEGE",
                     "SELECT ANY TABLE", "INSERT ANY TABLE", "UPDATE ANY TABLE", "DELETE ANY TABLE", "SELECT ANY DICTIONARY" })
        {
            Assert.Contains($"'{privilege}'", sql);
        }

        var prose = CommentProse(F0);
        Assert.Contains("SESSION_PRIVS", prose);
        Assert.Contains("rol DBA", prose);
    }

    // Verification 4 lists objects of whoever runs the script (TARIFICADOR_ADMIN), not a literal user name.
    [Fact]
    public void F0_Verification4_ListsObjectsOfTheConnectedUser()
    {
        var sql = Executable(F0);

        Assert.Contains("WHERE OWNER IN ('TARIFICADOR', 'VEOLIA_SEG', SYS_CONTEXT('USERENV', 'SESSION_USER'))", sql);
        Assert.DoesNotContain("'ADMIN'", sql);
        Assert.DoesNotContain($"'{AdminUser}'", sql);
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

    // Tables, sequences, indexes and triggers are created only in VEOLIA_SEG; only the synonyms go to TARIFICADOR.
    [Theory]
    [MemberData(nameof(VeoliaSegTableScripts))]
    public void SecurityObjects_AreCreatedInVeoliaSeg_AndOnlySynonymsInTarificador(string name)
    {
        var sql = Executable(name);

        var outsideVeoliaSeg = Regex.Matches(sql, @"CREATE (?:OR REPLACE )?(?:UNIQUE )?(?:TABLE|INDEX|SEQUENCE|TRIGGER|VIEW) (\S+)")
            .Select(m => m.Groups[1].Value)
            .Where(objectName => !objectName.StartsWith("VEOLIA_SEG.", StringComparison.Ordinal))
            .ToList();
        Assert.True(outsideVeoliaSeg.Count == 0, $"{name}: created outside VEOLIA_SEG {string.Join(", ", outsideVeoliaSeg)}");

        foreach (Match on in Regex.Matches(sql, @"\bON (\S+) \("))
        {
            Assert.StartsWith("VEOLIA_SEG.", on.Groups[1].Value, StringComparison.Ordinal);
        }

        var synonyms = Regex.Matches(sql, @"CREATE OR REPLACE SYNONYM (\S+)").Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(synonyms);
        Assert.All(synonyms, synonym => Assert.StartsWith("TARIFICADOR.", synonym, StringComparison.Ordinal));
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
    public void EveryScript_SaysItRunsConnectedAsTarificadorAdmin_AndNeverDropsOrRevokesOutsideTheCommentedRollback(string name)
    {
        Assert.Contains($"Ejecutar conectado como {AdminUser}", CommentProse(name));
        // No generic "ADMIN" user and no "connected as TARIFICADOR" instruction left from T5/T6.
        Assert.DoesNotMatch(@"\bADMIN\b", Raw(name));
        Assert.DoesNotContain("Ejecutar conectado como TARIFICADOR ", CommentProse(name));
        // 'DROP ANY TABLE' and similar quoted system privilege names in verification queries are not statements.
        Assert.DoesNotMatch(@"\b(DROP|REVOKE|TRUNCATE)\s+(?!ANY\b)", Executable(name));
        Assert.DoesNotContain("PUBLIC", Executable(name));
        Assert.DoesNotContain("WITH GRANT OPTION", Executable(name));
    }

    // Real database (L23): there is no DATA tablespace; VEOLIA_SEG uses USERS, TARIFICADOR's default tablespace.
    [Theory]
    [MemberData(nameof(Scripts))]
    public void Scripts_NeverNameTheDataTablespace(string name)
    {
        var raw = Raw(name);

        Assert.DoesNotMatch(@"\bDATA\b", raw);
        foreach (Match tablespace in Regex.Matches(raw, @"\bTABLESPACE\s+(\w+)"))
        {
            Assert.Equal("USERS", tablespace.Groups[1].Value);
        }
    }

    [Theory]
    [InlineData(Politica, "AUGE_POLITICACLAVE")]
    [InlineData(LogAcceso, "AUGE_LOGACCESO")]
    [InlineData(Auditoria, "AUGE_AUDITORIA")]
    [InlineData(SegundoFactor, "AUGE_SEGUNDOFACTOR")]
    [InlineData(SegundoFactor, "AUGE_CODIGORECUPERACION")]
    [InlineData(ApiKeys, "AUGE_APIKEY")]
    public void NewTables_AreCreatedInVeoliaSeg_Idempotently_AfterCheckingTheSchemaAndNameClashes(string name, string table)
    {
        var sql = Executable(name);

        Assert.Contains("FROM ALL_USERS WHERE USERNAME = 'VEOLIA_SEG'", sql);
        Assert.Contains("FROM ALL_OBJECTS WHERE OWNER = 'TARIFICADOR'", sql);
        Assert.Contains("OBJECT_TYPE <> 'SYNONYM'", sql);
        Assert.Contains($"FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = '{table}'", sql);
        Assert.Contains($"CREATE TABLE VEOLIA_SEG.{table} (", sql);
        Assert.Contains($"COMMENT ON TABLE VEOLIA_SEG.{table} IS", sql);
        Assert.DoesNotContain("CREATE TABLE TARIFICADOR.", sql);
        Assert.Contains("ya existia; no se modifico.", sql);
    }

    [Theory]
    [InlineData(LogAcceso, "SAUGE_LOGACCESO")]
    [InlineData(Auditoria, "SAUGE_AUDITORIA")]
    [InlineData(SegundoFactor, "SAUGE_CODIGORECUPERACION")]
    [InlineData(ApiKeys, "SAUGE_APIKEY")]
    public void Sequences_AreCreatedInVeoliaSeg_Idempotently_AndVerified(string name, string sequence)
    {
        var sql = Executable(name);

        Assert.Contains($"FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'VEOLIA_SEG' AND SEQUENCE_NAME = '{sequence}'", sql);
        Assert.Contains($"'CREATE SEQUENCE VEOLIA_SEG.{sequence} START WITH 1 INCREMENT BY 1 CACHE 20 NOCYCLE'", sql);
        Assert.Contains($"SELECT SEQUENCE_OWNER, SEQUENCE_NAME, CACHE_SIZE FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'VEOLIA_SEG' AND SEQUENCE_NAME = '{sequence}';", sql);
    }

    [Theory]
    [InlineData(LogAcceso, "TRG_LOGACCESO_SOLO_INSERCION", "AUGE_LOGACCESO", new[] { "IX_LOAC_FECHA", "IX_LOAC_SISU_FECHA", "IX_LOAC_CORREO_FECHA" })]
    [InlineData(Auditoria, "TRG_AUDITORIA_SOLO_INSERCION", "AUGE_AUDITORIA", new[] { "IX_AUDI_FECHA", "IX_AUDI_ACTOR_FECHA", "IX_AUDI_TIPO_FECHA", "IX_AUDI_OBJETIVO_FECHA" })]
    public void InsertOnlyTriggersAndIndexes_LiveInVeoliaSeg_AndAreVerified(string name, string trigger, string table, string[] indexes)
    {
        var sql = Executable(name);

        Assert.Contains($"CREATE OR REPLACE TRIGGER VEOLIA_SEG.{trigger} BEFORE UPDATE OR DELETE ON VEOLIA_SEG.{table} FOR EACH ROW", sql);
        foreach (var index in indexes)
        {
            Assert.Contains($"FROM ALL_INDEXES WHERE OWNER = 'VEOLIA_SEG' AND INDEX_NAME = '{index}'", sql);
            Assert.Contains($"CREATE INDEX VEOLIA_SEG.{index} ON VEOLIA_SEG.{table} (", sql);
        }

        Assert.Contains($"FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = '{table}';", sql);
        Assert.Contains($"FROM ALL_INDEXES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = '{table}' ORDER BY INDEX_NAME;", sql);
        Assert.Contains($"SELECT OWNER, TRIGGER_NAME, STATUS FROM ALL_TRIGGERS WHERE OWNER = 'VEOLIA_SEG' AND TRIGGER_NAME = '{trigger}';", sql);
    }

    // Least privilege (L12, L20, L35): the policy is editable, logs and audit only take INSERT and SELECT, so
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
        // F3 (doble-factor T2): enrolment and recovery codes are not audit tables; reset, deactivation and code
        // regeneration delete rows, so the app gets DELETE on them (justified in the script header).
        Assert.Equal(
            ["SELECT ON VEOLIA_SEG.SAUGE_CODIGORECUPERACION TO TARIFICADOR", "SELECT, INSERT, UPDATE, DELETE ON VEOLIA_SEG.AUGE_CODIGORECUPERACION TO TARIFICADOR",
                "SELECT, INSERT, UPDATE, DELETE ON VEOLIA_SEG.AUGE_SEGUNDOFACTOR TO TARIFICADOR"],
            Grants(SegundoFactor).OrderBy(grant => grant, StringComparer.Ordinal));
        // odd/tasks/apikeys.md T2 (S9): keys are revoked (UPDATE), never deleted. The APItarifasOCI grants go to a
        // user still unnamed and are not plain GRANT ... TO <user>; statements (SeguridadAccesosApiKeysScriptTests).
        Assert.Equal(
            ["SELECT ON VEOLIA_SEG.SAUGE_APIKEY TO TARIFICADOR", "SELECT, INSERT ON VEOLIA_SEG.AUGE_APIKEY TO TARIFICADOR"],
            Grants(ApiKeys).OrderBy(grant => grant, StringComparer.Ordinal));

        foreach (var name in new[] { F0, SuperAdmin, Seed, Menu, Purga, Fechas, MenuRoles, Menu205Desactivar, DobleFactorUsuario, SisuBloqueo })
        {
            Assert.Empty(Grants(name));
        }
    }

    // Every GRANT statement (whatever its shape) on the log and audit tables: never UPDATE, DELETE or ALL.
    [Theory]
    [InlineData(LogAcceso, "AUGE_LOGACCESO")]
    [InlineData(Auditoria, "AUGE_AUDITORIA")]
    public void LogAndAudit_NeverGrantUpdateOrDelete(string name, string table)
    {
        var grants = Regex.Matches(Executable(name), @"\bGRANT\b[^;]*;").Select(m => m.Value).ToList();

        Assert.Equal(2, grants.Count);
        foreach (var grant in grants.Where(grant => grant.Contains($"VEOLIA_SEG.{table} ", StringComparison.Ordinal)))
        {
            Assert.DoesNotMatch(@"\b(UPDATE|DELETE|ALL|ALTER|INDEX|REFERENCES)\b", grant);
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
        Assert.Equal(
            ["TARIFICADOR.AUGE_CODIGORECUPERACION FOR VEOLIA_SEG.AUGE_CODIGORECUPERACION", "TARIFICADOR.AUGE_SEGUNDOFACTOR FOR VEOLIA_SEG.AUGE_SEGUNDOFACTOR",
                "TARIFICADOR.SAUGE_CODIGORECUPERACION FOR VEOLIA_SEG.SAUGE_CODIGORECUPERACION"],
            Synonyms(SegundoFactor).OrderBy(synonym => synonym, StringComparer.Ordinal));
        Assert.Equal(
            ["TARIFICADOR.AUGE_APIKEY FOR VEOLIA_SEG.AUGE_APIKEY", "TARIFICADOR.SAUGE_APIKEY FOR VEOLIA_SEG.SAUGE_APIKEY"],
            Synonyms(ApiKeys).OrderBy(synonym => synonym, StringComparer.Ordinal));

        foreach (var name in new[] { F0, SuperAdmin, Seed, Menu, Purga, Fechas, MenuRoles, Menu205Desactivar, DobleFactorUsuario, SisuBloqueo })
        {
            Assert.Empty(Synonyms(name));
        }
    }

    [Theory]
    [InlineData(Politica, "AUGE_POLITICACLAVE", "'INSERT', 'SELECT', 'UPDATE'")]
    [InlineData(LogAcceso, "AUGE_LOGACCESO", "'INSERT', 'SELECT'")]
    [InlineData(Auditoria, "AUGE_AUDITORIA", "'INSERT', 'SELECT'")]
    [InlineData(SegundoFactor, "AUGE_SEGUNDOFACTOR", "'DELETE', 'INSERT', 'SELECT', 'UPDATE'")]
    [InlineData(ApiKeys, "AUGE_APIKEY", "'INSERT', 'SELECT'")] // L13 A3: UPDATE only on the revocation columns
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

    [Fact]
    public void Politica_SeedsTheDefaultRowInVeoliaSeg_AndVerifiesIt()
    {
        var sql = Executable(Politica);

        Assert.Contains("MERGE INTO VEOLIA_SEG.AUGE_POLITICACLAVE t USING (SELECT 1 AS POCL_ID FROM DUAL) src ON (t.POCL_ID = src.POCL_ID) WHEN NOT MATCHED THEN", sql);
        Assert.DoesNotContain("WHEN MATCHED", sql);
        Assert.Contains("FROM VEOLIA_SEG.AUGE_POLITICACLAVE;", sql);
    }

    [Theory]
    [InlineData(Politica, new[] { "AUGE_POLITICACLAVE" }, new string[0], new string[0])]
    [InlineData(LogAcceso, new[] { "AUGE_LOGACCESO" }, new[] { "SAUGE_LOGACCESO" }, new[] { "TRG_LOGACCESO_SOLO_INSERCION" })]
    [InlineData(Auditoria, new[] { "AUGE_AUDITORIA" }, new[] { "SAUGE_AUDITORIA" }, new[] { "TRG_AUDITORIA_SOLO_INSERCION" })]
    [InlineData(SegundoFactor, new[] { "AUGE_SEGUNDOFACTOR", "AUGE_CODIGORECUPERACION" }, new[] { "SAUGE_CODIGORECUPERACION" }, new string[0])]
    [InlineData(ApiKeys, new[] { "AUGE_APIKEY" }, new[] { "SAUGE_APIKEY" }, new string[0])]
    public void Rollback_IsCommented_DropsSynonymsThenRevokesThenDropsObjects(string name, string[] tables, string[] sequences, string[] triggers)
    {
        var comments = Comments(name);

        foreach (var table in tables)
        {
            var dropSynonym = comments.IndexOf($"-- DROP SYNONYM TARIFICADOR.{table};", StringComparison.Ordinal);
            var revoke = comments.IndexOf("FROM TARIFICADOR;", StringComparison.Ordinal);
            var dropTable = comments.IndexOf($"-- DROP TABLE VEOLIA_SEG.{table} PURGE;", StringComparison.Ordinal);
            Assert.True(dropSynonym >= 0 && revoke > dropSynonym && dropTable > revoke, $"{name}: rollback order for {table}");
            Assert.Matches($@"-- REVOKE [A-Z, ]+ ON VEOLIA_SEG\.{table} FROM TARIFICADOR;", comments);
        }

        foreach (var trigger in triggers)
        {
            var dropTrigger = comments.IndexOf($"-- DROP TRIGGER VEOLIA_SEG.{trigger};", StringComparison.Ordinal);
            var dropTable = comments.IndexOf($"-- DROP TABLE VEOLIA_SEG.{tables[0]} PURGE;", StringComparison.Ordinal);
            Assert.True(dropTrigger >= 0 && dropTable > dropTrigger, $"{name}: rollback order for {trigger}");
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

    // TARIFICADOR has no DELETE on the log: the manual retention purge runs as TARIFICADOR_ADMIN against VEOLIA_SEG.
    [Fact]
    public void Purge_RunsAsTarificadorAdminAgainstVeoliaSeg_AndStaysManual()
    {
        var sql = Executable(Purga);

        Assert.Contains("DELETE FROM VEOLIA_SEG.AUGE_LOGACCESO WHERE LOAC_FECHA < v_corte AND ROWNUM <= c_lote;", sql);
        Assert.Contains("FROM VEOLIA_SEG.AUGE_LOGACCESO WHERE LOAC_FECHA < ADD_MONTHS(SYSTIMESTAMP, -12);", sql);
        Assert.Contains("TARIFICADOR no puede borrar", CommentProse(Purga));
        Assert.Contains("NO se ejecuta solo", Comments(Purga));
        Assert.DoesNotMatch(@"(?m)^\s*BEGIN\s+DBMS_SCHEDULER", Raw(Purga));
    }

    [Fact]
    public void Readme_GivesRunOrderAsTarificadorAdmin_BackupsAndErrorReport()
    {
        var readme = Readme();
        var order = Section(readme, "## Orden de ejecución");

        var steps = new[] { F0, SuperAdmin, Politica, Menu, LogAcceso, Fechas, Auditoria, SegundoFactor, Seed }
            .Select(step => order.IndexOf(step, StringComparison.Ordinal))
            .ToArray();
        Assert.All(steps, position => Assert.True(position >= 0));
        Assert.Equal(steps.OrderBy(position => position), steps);
        Assert.Contains("AUTHENTICATION_TYPE = NONE", order);
        Assert.Contains("DEFAULT_TABLESPACE = USERS", order);
        Assert.Contains("SESSION_PRIVS", order);
        Assert.Contains("rol DBA", order);
        Assert.Contains("solo en la primera ejecución", order);

        var backup = Section(readme, "## Antes de empezar: respaldo");
        var dropBackup = Section(readme, "## Después de verificar el despliegue: borrar los respaldos");
        foreach (var table in new[] { "AUGE_SISUSUARIO", "AUGE_MENU", "AUGE_USUAMENU" })
        {
            Assert.Contains($"CREATE TABLE TARIFICADOR.BK_{table}_20261126 AS SELECT * FROM TARIFICADOR.{table};", backup);
            Assert.Contains($"DROP TABLE TARIFICADOR.BK_{table}_20261126 PURGE;", dropBackup);
        }

        Assert.Contains("BITACORA-BD.md", backup);
        Assert.Contains($"conectado como **{AdminUser}**", readme);
        Assert.Contains("rol DBA", readme);
        Assert.Contains("VEOLIA_SEG", readme);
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
        Assert.Contains("[BITACORA-BD.md](BITACORA-BD.md)", readme);

        var errors = Section(readme, "## Si aparece un error ORA-");
        foreach (var code in new[] { "ORA-20700", "ORA-20701", "ORA-20702", "ORA-20400", "ORA-20500", "ORA-20620", "ORA-20403", "ORA-20502", "ORA-20622", "ORA-00904",
                     "ORA-00955", "ORA-01031", "ORA-00959", "ORA-01950", "ORA-00054", "ORA-20601", "ORA-20621", "ORA-20300", "ORA-20301" })
        {
            // The code is listed in the first cell of a table row (several codes may share a row).
            Assert.Matches($@"(?m)^\| (?:[^|\n]*, )?{code}[ ,|]", errors);
        }

        Assert.Matches(@"\| ORA-01031 \|[^\n]*DELETE ANY TABLE", errors);
        // L38/L39: the ORA-00955 row keeps a diagnostic query over both schemas.
        Assert.Matches(@"\| ORA-00955 \|[^\n]*SELECT OWNER, OBJECT_NAME, OBJECT_TYPE FROM ALL_OBJECTS WHERE OWNER IN \('TARIFICADOR', 'VEOLIA_SEG'\) AND OBJECT_NAME LIKE '%AUGE%'", errors);
    }

    // L30: the local API connects as tarificador_admin (role DBA), so least privilege only holds for a TARIFICADOR connection.
    [Fact]
    public void Readme_ExplainsTheProtectionWhenTheApiConnectsAsTheAdminUser()
    {
        var section = Section(Readme(), $"## Si la aplicación se conecta como {AdminUser}");

        Assert.Contains("TRUNCATE", section);
        Assert.Contains("triggers", section);
        Assert.Contains("ORA-01031", section);
        // L39: without SELECT on the table Oracle answers ORA-00942, not ORA-01031.
        Assert.Contains("ORA-00942", section);
        Assert.Contains("CURRENT_SCHEMA = TARIFICADOR", section);
    }

    // L29/L30 key facts only (the prose may be reworded): SELECT ANY TABLE is granted directly to TARIFICADOR_ADMIN,
    // which also holds role DBA (that already includes it), so revoking the direct grant is optional and changes nothing
    // while the role remains; the role itself must stay because these scripts need it. Exactly one REVOKE, after the warning.
    [Fact]
    public void Readme_RevokeNote_OptionallyRevokesOnlySelectAnyTable_AndKeepsTheDbaRole()
    {
        var note = Section(Readme(), RevokeNoteHeading);

        Assert.Contains(AdminUser, note);
        Assert.Matches(@"(?i)opcional", note);
        Assert.Matches(@"(?s)\bDBA\b.{0,200}?\bincluye\b.{0,80}?SELECT ANY TABLE", note);
        Assert.Contains("SESSION_PRIVS", note);

        Assert.Single(Regex.Matches(note, @"\bREVOKE\s"));
        var revoke = note.IndexOf($"REVOKE SELECT ANY TABLE FROM {AdminUser};", StringComparison.Ordinal);
        Assert.True(revoke >= 0, $"revoke note: missing 'REVOKE SELECT ANY TABLE FROM {AdminUser};'");
        var warning = note.IndexOf("**No ", StringComparison.Ordinal);
        Assert.True(warning >= 0 && warning < revoke, "revoke note: warning missing or after the REVOKE statement");
        Assert.DoesNotMatch(@"REVOKE\s+DBA\b", note);
        Assert.DoesNotContain("CASCADE", note);
        Assert.DoesNotContain("User Id=", note);
    }

    // L27: BITACORA-BD.md is a living, append-only log the operator edits as each script runs (rows added, the
    // Pendiente list trimmed), so only key facts are pinned: never the Pendiente list nor whole sentences.
    [Fact]
    public void Bitacora_LogsTheStatementsAlreadyRun_AndTheSwitchBackToVeoliaSeg()
    {
        Assert.True(File.Exists(Path.Combine(Folder, "BITACORA-BD.md")), "BITACORA-BD.md missing");

        var bitacora = Raw("BITACORA-BD.md");
        Assert.Contains("| Fecha | Base (host) | Usuario conectado | Qué se ejecutó | Resultado / verificación |", bitacora);

        foreach (var table in new[] { "AUGE_SISUSUARIO", "AUGE_MENU", "AUGE_USUAMENU" })
        {
            Assert.Contains($"CREATE TABLE TARIFICADOR.BK_{table}_20261126 AS SELECT * FROM TARIFICADOR.{table};", bitacora);
        }

        var rows = bitacora.Split('\n').Where(line => line.StartsWith('|')).ToList();
        // L29: a row records SELECT ANY TABLE on TARIFICADOR_ADMIN; L35: a row records the switch back to VEOLIA_SEG.
        Assert.Contains(rows, line => line.Contains("SELECT ANY TABLE", StringComparison.Ordinal) && line.Contains(AdminUser, StringComparison.Ordinal));
        Assert.Contains(rows, line => line.Contains("VEOLIA_SEG", StringComparison.Ordinal) && line.Contains("L35", StringComparison.Ordinal));
        // L23/L36: a row records the account creation, confirmed in DBA_USERS.
        Assert.Contains(rows, line => line.Contains("CREATE USER VEOLIA_SEG NO AUTHENTICATION DEFAULT TABLESPACE USERS QUOTA UNLIMITED ON USERS", StringComparison.Ordinal)
            && line.Contains("DBA_USERS", StringComparison.Ordinal));

        Assert.DoesNotContain("$2a$", bitacora);
        Assert.DoesNotContain("$2b$", bitacora);
        Assert.DoesNotContain("Password=", bitacora, StringComparison.OrdinalIgnoreCase);
    }

    // L36-L51 key facts: every deployment script has a row of its real run on the test database as TARIFICADOR_ADMIN,
    // the failed ORA-00922 attempt is recorded, and the test superadmin row never carries a password or hash.
    [Fact]
    public void Bitacora_RecordsTheDeploymentRunsOnTheTestDatabase()
    {
        var bitacora = Raw("BITACORA-BD.md");
        var rows = bitacora.Split('\n').Where(line => line.StartsWith("| 2026-", StringComparison.Ordinal)).ToList();

        foreach (var script in new[] { F0, SuperAdmin, Politica, Menu, LogAcceso, Fechas, Auditoria })
        {
            Assert.Contains(rows, line => line.Contains(script, StringComparison.Ordinal)
                && line.Contains("`192.168.13.35:1521`", StringComparison.Ordinal)
                && line.Contains($"| {AdminUser} |", StringComparison.Ordinal));
        }

        Assert.Contains(rows, line => line.Contains(SuperAdmin, StringComparison.Ordinal) && line.Contains("ORA-00922", StringComparison.Ordinal));
        Assert.Contains(rows, line => line.Contains(LogAcceso, StringComparison.Ordinal) && line.Contains("COMMENT ON COLUMN", StringComparison.Ordinal)
            && line.Contains("pendiente", StringComparison.OrdinalIgnoreCase));
        var superadmin = Assert.Single(rows, line => line.Contains("superadmin.pruebas@veolia.test", StringComparison.Ordinal)
            && line.Contains("SISU_ID 70", StringComparison.Ordinal));
        Assert.Contains("104/104", superadmin);
        Assert.DoesNotMatch(@"\$2[aby]?\$", bitacora);
    }

    // DBeaver Community (how the user runs them): connection TARIFICADOR_ADMIN, strip the SQL*Plus-only lines without
    // saving, keep DDL_LOCK_TIMEOUT, Alt+X, Stop on error.
    [Fact]
    public void Readme_ExplainsDBeaverCommunityExecution_ConnectedAsTarificadorAdmin()
    {
        var section = Section(Readme(), "## DBeaver Community");

        Assert.Contains($"**{AdminUser}**", section);
        Assert.Contains("`SET SERVEROUTPUT ON`", section);
        Assert.Contains("`WHENEVER SQLERROR", section);
        Assert.Contains("no guarde", section);
        Assert.Contains("DDL_LOCK_TIMEOUT", section);
        Assert.Contains("Alt+X", section);
        Assert.Contains("Execute SQL Script", section);
        Assert.Contains("Stop", section);
        Assert.Contains("`/`", section);
    }
}
