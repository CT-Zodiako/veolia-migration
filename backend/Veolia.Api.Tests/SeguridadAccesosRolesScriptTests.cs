using System.Text.RegularExpressions;

namespace Veolia.Api.Tests;

/// <summary>
/// F1 roles, T2 (odd/tasks/roles.md S1-S3; docs/requerimientos-seguridad-accesos.md §3 and §9 RT-1/RT-2). The versioned
/// script (never executed by the tests) creates, in TARIFICADOR next to AUGE_MENU/AUGE_USUAMENU (S3), the roles table
/// with a case-insensitive unique name (RF-F1-1) and an active flag (RF-F1-4), the role-menu link (RF-F1-3, D2 menu only)
/// and the user-role link (several roles per user, D1), with the indexes of the effective-menu lookup. It never changes
/// existing data (RT-2: every user keeps exactly the same access) and never cascades a delete onto roles (RNF retención).
/// </summary>
public sealed class SeguridadAccesosRolesScriptTests
{
    private const string Roles = "F1-T2-ROLES.sql";
    private const string DbeaverRoles = "F1-T2-ROLES.dbeaver.sql";

    private static string Folder => Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Veolia.Api", "Database", "SeguridadAccesos");

    private static string Raw(string name) => File.ReadAllText(Path.Combine(Folder, name));

    private static string RawDbeaver() => File.ReadAllText(Path.Combine(Folder, "dbeaver", DbeaverRoles));

    private static string Collapse(string text) => Regex.Replace(text, @"\s+", " ");

    // What SQL Developer / DBeaver run: line comments removed, whitespace collapsed.
    private static string Executable(string text) => Collapse(Regex.Replace(text, @"--[^\n]*", " "));

    private static string Sql() => Executable(Raw(Roles));

    private static string Dbeaver() => Executable(RawDbeaver());

    private static string Comments(string text) => string.Join("\n",
        text.Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith("--", StringComparison.Ordinal)));

    private static string Section(string readme, string heading)
    {
        var start = readme.IndexOf(heading, StringComparison.Ordinal);
        Assert.True(start >= 0, $"README: missing '{heading}' section");
        var next = readme.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        return readme[start..(next < 0 ? readme.Length : next)];
    }

    // The column list of one CREATE TABLE statement (the dynamic SQL of the main script or the plain DBeaver statement).
    private static string TableBody(string sql, string table)
    {
        var match = Regex.Match(sql, $@"CREATE TABLE TARIFICADOR\.{table} \((.*?)\)'?;?\s*(?:EXECUTE|COMMENT|$|CREATE|SELECT|DBMS_OUTPUT)");
        Assert.True(match.Success, $"missing CREATE TABLE TARIFICADOR.{table}");
        return match.Groups[1].Value;
    }

    private static List<string> CreatedInOrder(string sql) =>
        Regex.Matches(sql, @"CREATE (?:UNIQUE )?(TABLE|INDEX|SEQUENCE) (\S+?)(?=[\s(;']|$)").Select(m => $"{m.Groups[1].Value} {m.Groups[2].Value}").ToList();

    [Fact]
    public void Scripts_Exist_InTheSeguridadAccesosFolder_AndItsDbeaverFolder()
    {
        Assert.True(File.Exists(Path.Combine(Folder, Roles)), $"{Roles} missing");
        Assert.True(File.Exists(Path.Combine(Folder, "dbeaver", DbeaverRoles)), $"dbeaver/{DbeaverRoles} missing");
    }

    // S3: the tables live in TARIFICADOR next to AUGE_MENU/AUGE_USUAMENU (owned by the application schema, so no
    // grants nor synonyms), in its default tablespace USERS (no TABLESPACE clause).
    [Fact]
    public void Objects_AreCreatedInTarificador_WithoutTablespaceGrantsOrSynonyms()
    {
        var sql = Sql();

        Assert.Equal(
            [
                "SEQUENCE TARIFICADOR.SAUGE_ROL", "TABLE TARIFICADOR.AUGE_ROL", "INDEX TARIFICADOR.UX_ROL_NOMBRE", "TABLE TARIFICADOR.AUGE_ROLMENU",
                "INDEX TARIFICADOR.IX_ROME_MENU", "TABLE TARIFICADOR.AUGE_USUAROL", "INDEX TARIFICADOR.IX_USRO_ROL",
            ],
            CreatedInOrder(sql));
        Assert.DoesNotContain("VEOLIA_SEG", sql);
        Assert.DoesNotContain("TABLESPACE", sql);
        Assert.DoesNotMatch(@"\b(GRANT|SYNONYM|TRIGGER)\b", sql);
        Assert.Contains("Ejecutar conectado como TARIFICADOR_ADMIN", Collapse(Comments(Raw(Roles)).Replace("--", " ")));
    }

    [Fact]
    public void Sequence_FeedsRolId_AndIsCreatedIdempotently()
    {
        var sql = Sql();

        Assert.Contains("FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'TARIFICADOR' AND SEQUENCE_NAME = 'SAUGE_ROL';", sql);
        Assert.Contains("EXECUTE IMMEDIATE 'CREATE SEQUENCE TARIFICADOR.SAUGE_ROL START WITH 1 INCREMENT BY 1 CACHE 20 NOCYCLE';", sql);
        Assert.Contains("SELECT SEQUENCE_OWNER, SEQUENCE_NAME, CACHE_SIZE FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'TARIFICADOR' AND SEQUENCE_NAME = 'SAUGE_ROL';", sql);
    }

    // RF-F1-1 (name required, optional description), RF-F1-4 (active 1 / inactive 0), F5-style dates and actors.
    [Fact]
    public void RolTable_HasNameDescriptionStateAndAuditColumns()
    {
        var body = TableBody(Sql(), "AUGE_ROL");

        foreach (var column in new[]
                 {
                     "ROL_ID NUMBER NOT NULL,", "ROL_NOMBRE VARCHAR2(100) NOT NULL,", "ROL_DESCRIPCION VARCHAR2(250),",
                     "ROL_ESTADO NUMBER(1,0) DEFAULT 1 NOT NULL,", "ROL_FECHA_CREACION DATE DEFAULT SYSDATE NOT NULL,",
                     "ROL_FECHA_MODIFICACION DATE,", "ROL_FECHA_DESACTIVACION DATE,", "ROL_SISU_CREACION NUMBER,", "ROL_SISU_MODIFICACION NUMBER,",
                     "CONSTRAINT PK_AUGE_ROL PRIMARY KEY (ROL_ID),", "CONSTRAINT CK_ROL_ESTADO CHECK (ROL_ESTADO IN (0, 1))",
                 })
        {
            Assert.Contains(column, body);
        }
    }

    // RF-F1-1: unique without distinguishing upper/lower case, so a plain UNIQUE (ROL_NOMBRE) is not enough.
    [Fact]
    public void RolName_IsUniqueIgnoringCase_ThroughAFunctionBasedIndex()
    {
        var sql = Sql();

        Assert.Contains("FROM ALL_INDEXES WHERE OWNER = 'TARIFICADOR' AND INDEX_NAME = 'UX_ROL_NOMBRE';", sql);
        Assert.Contains("EXECUTE IMMEDIATE 'CREATE UNIQUE INDEX TARIFICADOR.UX_ROL_NOMBRE ON TARIFICADOR.AUGE_ROL (UPPER(ROL_NOMBRE))';", sql);
        Assert.DoesNotMatch(@"UNIQUE \(ROL_NOMBRE\)", sql);
        Assert.Contains("FROM ALL_IND_EXPRESSIONS WHERE INDEX_OWNER = 'TARIFICADOR' AND INDEX_NAME = 'UX_ROL_NOMBRE';", sql);
    }

    // RF-F1-3 / D2: a role groups AUGE_MENU items (key MENU_ID); each item counts once per role.
    [Fact]
    public void RolMenuTable_LinksRolesToAugeMenuItems()
    {
        var body = TableBody(Sql(), "AUGE_ROLMENU");

        Assert.Contains("ROL_ID NUMBER NOT NULL,", body);
        Assert.Contains("MENU_ID NUMBER NOT NULL,", body);
        Assert.Contains("ROME_FECHA_CREACION DATE DEFAULT SYSDATE NOT NULL,", body);
        Assert.Contains("ROME_SISU_CREACION NUMBER,", body);
        Assert.Contains("CONSTRAINT PK_AUGE_ROLMENU PRIMARY KEY (ROL_ID, MENU_ID),", body);
        Assert.Contains("CONSTRAINT FK_ROME_ROL FOREIGN KEY (ROL_ID) REFERENCES TARIFICADOR.AUGE_ROL (ROL_ID),", body);
        Assert.Contains("CONSTRAINT FK_ROME_MENU FOREIGN KEY (MENU_ID) REFERENCES TARIFICADOR.AUGE_MENU (MENU_ID)", body);
    }

    // D1: several roles per user, each role at most once per user.
    [Fact]
    public void UsuaRolTable_LinksUsersToSeveralRoles()
    {
        var body = TableBody(Sql(), "AUGE_USUAROL");

        Assert.Contains("SISU_ID NUMBER NOT NULL,", body);
        Assert.Contains("ROL_ID NUMBER NOT NULL,", body);
        Assert.Contains("USRO_FECHA_CREACION DATE DEFAULT SYSDATE NOT NULL,", body);
        Assert.Contains("USRO_SISU_CREACION NUMBER,", body);
        Assert.Contains("CONSTRAINT PK_AUGE_USUAROL PRIMARY KEY (SISU_ID, ROL_ID),", body);
        Assert.Contains("CONSTRAINT FK_USRO_SISU FOREIGN KEY (SISU_ID) REFERENCES TARIFICADOR.AUGE_SISUSUARIO (SISU_ID),", body);
        Assert.Contains("CONSTRAINT FK_USRO_ROL FOREIGN KEY (ROL_ID) REFERENCES TARIFICADOR.AUGE_ROL (ROL_ID)", body);
        Assert.DoesNotMatch(@"UNIQUE \(SISU_ID\)", Sql());
    }

    // RNF retención / RF-F1-5: no delete ever cascades from users or menu items onto roles or their links, and a role
    // still assigned to a user cannot be physically deleted (ORA-02292 from FK_USRO_ROL).
    [Fact]
    public void ForeignKeys_NeverCascadeDeletes()
    {
        Assert.DoesNotContain("ON DELETE", Sql());
        Assert.DoesNotContain("ON DELETE", Dbeaver());
        Assert.Contains("DELETE_RULE", Sql());
    }

    // RNF rendimiento: effective menu = AUGE_USUAROL by SISU_ID (PK prefix) -> active AUGE_ROL -> AUGE_ROLMENU by ROL_ID
    // (PK prefix); IX_USRO_ROL serves the assigned-user count per role (RF-F1-9) and FK_USRO_ROL, IX_ROME_MENU serves FK_ROME_MENU.
    [Fact]
    public void Indexes_CoverTheEffectiveMenuLookup_AndTheForeignKeys()
    {
        var sql = Sql();

        Assert.Contains("FROM ALL_INDEXES WHERE OWNER = 'TARIFICADOR' AND INDEX_NAME = 'IX_USRO_ROL';", sql);
        Assert.Contains("EXECUTE IMMEDIATE 'CREATE INDEX TARIFICADOR.IX_USRO_ROL ON TARIFICADOR.AUGE_USUAROL (ROL_ID, SISU_ID)';", sql);
        Assert.Contains("FROM ALL_INDEXES WHERE OWNER = 'TARIFICADOR' AND INDEX_NAME = 'IX_ROME_MENU';", sql);
        Assert.Contains("EXECUTE IMMEDIATE 'CREATE INDEX TARIFICADOR.IX_ROME_MENU ON TARIFICADOR.AUGE_ROLMENU (MENU_ID, ROL_ID)';", sql);
        Assert.Contains("SELECT TABLE_NAME, INDEX_NAME, UNIQUENESS FROM ALL_INDEXES WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME IN ('AUGE_ROL', 'AUGE_ROLMENU', 'AUGE_USUAROL') ORDER BY TABLE_NAME, INDEX_NAME;", sql);
    }

    // Idempotent: every object is created only when missing; the checks that can fail run before the first CREATE, so a
    // failing run changes nothing (name taken by another object, an unrelated table with the same name, parents without key).
    [Fact]
    public void Script_IsIdempotent_AndChecksClashesBeforeCreatingAnything()
    {
        var sql = Sql();
        var firstCreate = sql.IndexOf("EXECUTE IMMEDIATE 'CREATE", StringComparison.Ordinal);
        Assert.True(firstCreate > 0, "no CREATE in the script");

        foreach (var code in new[] { "-20801", "-20802", "-20803" })
        {
            var check = sql.IndexOf($"RAISE_APPLICATION_ERROR({code},", StringComparison.Ordinal);
            Assert.True(check >= 0 && check < firstCreate, $"{code} missing or after the first CREATE");
        }

        Assert.Contains("OBJECT_TYPE <> 'TABLE'", sql);
        Assert.Contains("OBJECT_TYPE <> 'SEQUENCE'", sql);
        Assert.Contains("FROM ALL_CONS_COLUMNS", sql);
        foreach (var table in new[] { "AUGE_ROL", "AUGE_ROLMENU", "AUGE_USUAROL" })
        {
            Assert.Contains($"FROM ALL_TABLES WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = '{table}';", sql);
        }

        Assert.Equal(7, Regex.Count(sql, @"IF v_existe = 0 THEN EXECUTE IMMEDIATE"));
        Assert.Contains("ya existia; no se modifico.", sql);
    }

    // The FKs briefly lock AUGE_SISUSUARIO (login) and AUGE_MENU: wait up to 30 s instead of failing at once (ORA-00054).
    [Fact]
    public void Script_WaitsForDdlLock_RightAfterTheErrorHandler()
    {
        Assert.Contains("WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;", Sql());
    }

    // RT-2 / regla de negocio: the migration never touches direct permissions nor any existing row or table: no DML, no
    // ALTER TABLE, no seed role, and AUGE_USUAMENU is not even named outside the comments.
    [Fact]
    public void Script_NeverChangesExistingTablesOrData()
    {
        foreach (var sql in new[] { Sql(), Dbeaver() })
        {
            Assert.DoesNotMatch(@"\b(INSERT|UPDATE|DELETE|MERGE|TRUNCATE)\s+(INTO\s+|FROM\s+)?TARIFICADOR\.", sql);
            Assert.DoesNotMatch(@"\b(TRUNCATE|DROP|REVOKE)\s", sql);
            Assert.DoesNotContain("ALTER TABLE", sql);
            Assert.DoesNotContain("AUGE_USUAMENU", sql);
            Assert.DoesNotContain("COMMIT", sql);
        }
    }

    [Fact]
    public void Verification_ListsTablesConstraintsAndEmptyNewTables()
    {
        var sql = Sql();

        Assert.Contains("SELECT OWNER, TABLE_NAME FROM ALL_TABLES WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME IN ('AUGE_ROL', 'AUGE_ROLMENU', 'AUGE_USUAROL') ORDER BY TABLE_NAME;", sql);
        Assert.Contains("FROM ALL_CONSTRAINTS WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME IN ('AUGE_ROL', 'AUGE_ROLMENU', 'AUGE_USUAROL')", sql);
        Assert.Contains("(SELECT COUNT(*) FROM TARIFICADOR.AUGE_ROL) AS ROLES", sql);
        Assert.Contains("(SELECT COUNT(*) FROM TARIFICADOR.AUGE_USUAROL) AS ASIGNACIONES", sql);
    }

    // RT-1: commented rollback, links first, then roles, then the sequence; it never touches AUGE_USUAMENU.
    [Fact]
    public void Rollback_IsCommented_DropsLinksBeforeRoles()
    {
        var comments = Comments(Raw(Roles));
        var steps = new[]
            {
                "-- DROP TABLE TARIFICADOR.AUGE_USUAROL PURGE;", "-- DROP TABLE TARIFICADOR.AUGE_ROLMENU PURGE;",
                "-- DROP TABLE TARIFICADOR.AUGE_ROL PURGE;", "-- DROP SEQUENCE TARIFICADOR.SAUGE_ROL;",
            }
            .Select(step => comments.IndexOf(step, StringComparison.Ordinal))
            .ToArray();

        Assert.All(steps, position => Assert.True(position >= 0));
        Assert.Equal(steps.OrderBy(position => position), steps);
        Assert.DoesNotMatch(@"--\s*(DELETE|UPDATE|TRUNCATE)[^\n]*AUGE_USUAMENU", comments);
    }

    // The DBeaver version runs the same CREATE statements in the same order (roles before the links that reference
    // them), after DDL_LOCK_TIMEOUT and the prior checks.
    [Fact]
    public void Dbeaver_CreatesTheSameObjectsInTheSameOrder_AfterTheChecks()
    {
        var sql = Dbeaver();

        Assert.Equal(CreatedInOrder(Sql()), CreatedInOrder(sql));
        var timeout = sql.IndexOf("ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;", StringComparison.Ordinal);
        var check = sql.IndexOf("FROM ALL_OBJECTS WHERE OWNER = 'TARIFICADOR'", StringComparison.Ordinal);
        var parents = sql.IndexOf("FROM ALL_CONS_COLUMNS", StringComparison.Ordinal);
        var firstCreate = sql.IndexOf("CREATE SEQUENCE", StringComparison.Ordinal);
        Assert.True(timeout >= 0 && check > timeout && parents > timeout && firstCreate > check && firstCreate > parents, "DBeaver: timeout and checks must precede the first CREATE");
        Assert.Contains("Version DBeaver de ../F1-T2-ROLES.sql", Collapse(RawDbeaver()));
    }

    [Fact]
    public void Readme_ListsTheRolesScriptAfterTheF5Scripts_AndItsErrors()
    {
        var readme = File.ReadAllText(Path.Combine(Folder, "README.md"));
        var order = Section(readme, "## Orden de ejecución");

        var auditoria = order.IndexOf("`F5-T4-AUDITORIA.sql`", StringComparison.Ordinal);
        var roles = order.IndexOf($"`{Roles}`", StringComparison.Ordinal);
        var seed = order.IndexOf("`F6-T1-SEED_SUPERADMIN.sql`", StringComparison.Ordinal);
        Assert.True(auditoria >= 0 && roles > auditoria && seed > roles, "README: roles script must follow F5-T4-AUDITORIA.sql and precede the seed");
        Assert.Matches($@"(?m)^8\. `{Regex.Escape(Roles)}`: .*AUGE_ROL.*AUGE_ROLMENU.*AUGE_USUAROL", order);
        Assert.Contains("AUGE_USUAMENU", order[roles..seed]);

        var errors = Section(readme, "## Si aparece un error ORA-");
        foreach (var code in new[] { "ORA-20801", "ORA-20802", "ORA-20803" })
        {
            Assert.Matches($@"(?m)^\| (?:[^|\n]*, )?{code}[ ,|]", errors);
        }
    }

    // T2 review advisories (L3), text only: AUGE_ROL has no deactivation-actor column (who deactivated is in the audit);
    // the DBeaver version has no trigger, so no :OLD dialog; an ORA-00054 on the FK step may leave the objects created
    // before it, and a re-run completes the rest (README and both script comments).
    [Fact]
    public void Docs_StateTheRealColumns_TheDialog_AndThePartialOra00054()
    {
        var header = Collapse(Comments(Raw(Roles)).Replace("--", " "));
        Assert.DoesNotContain("usuario de creacion/modificacion/desactivacion", header);
        Assert.Contains("no hay columna de usuario de desactivacion", header);
        Assert.Contains("ROL_DESACTIVADO", header);
        Assert.Contains("volver a ejecutar el script completa", header);

        var dbeaverHeader = Collapse(Comments(RawDbeaver()).Replace("--", " "));
        Assert.Contains("no tiene triggers", dbeaverHeader);
        Assert.DoesNotContain("(si no, ORA-00054 sin cambios)", dbeaverHeader);

        var readme = File.ReadAllText(Path.Combine(Folder, "README.md"));
        var ora54 = Assert.Single(Section(readme, "## Si aparece un error ORA-").Split('\n'), line => line.StartsWith("| ORA-00054 |", StringComparison.Ordinal));
        Assert.Contains($"`{Roles}`", ora54);
        Assert.Contains("vuelva a ejecutar", ora54);
        Assert.Contains($"`{Roles}` no modifica esa tabla", readme);
        Assert.Contains("pueden quedar creados", readme);
    }

    // T3 (L5, L6): BITACORA-BD.md records the one real run of the roles script (test database, TARIFICADOR_ADMIN, DBeaver
    // statements, 13-row final check) and the Pendiente step 4 is marked done, pointing at that run.
    [Fact]
    public void Bitacora_RecordsTheRolesRun_AndMarksThePendingStepDone()
    {
        var bitacora = Raw("BITACORA-BD.md");
        var run = Assert.Single(bitacora.Split('\n'), line => line.StartsWith("| 2026-", StringComparison.Ordinal) && line.Contains(Roles, StringComparison.Ordinal));

        Assert.StartsWith("| 2026-11-27 | `192.168.13.35:1521` | TARIFICADOR_ADMIN |", run);
        Assert.Contains($"dbeaver/{DbeaverRoles}", run);
        Assert.Contains("13 filas", run);
        foreach (var name in new[] { "AUGE_ROL", "AUGE_ROLMENU", "AUGE_USUAROL", "IX_ROME_MENU", "IX_USRO_ROL", "PK_AUGE_ROL", "PK_AUGE_ROLMENU", "PK_AUGE_USUAROL",
                     "UX_ROL_NOMBRE", "FK_ROME_MENU", "FK_ROME_ROL", "FK_USRO_ROL", "FK_USRO_SISU", "ENABLED" })
        {
            Assert.Contains(name, run);
        }

        // Chronological, append-only: the roles run comes before the menu 206 run (F1-T2b). The log keeps growing, so no
        // test pins which row is last.
        var rows = bitacora.Split('\n').Where(line => line.StartsWith("| 2026-", StringComparison.Ordinal)).ToList();
        var menuRolesRun = rows.FindIndex(line => line.Contains("F1-T2b-MENU_ROLES.sql", StringComparison.Ordinal));
        Assert.True(menuRolesRun >= 0, "F1-T2b-MENU_ROLES run row missing");
        Assert.True(rows.IndexOf(run) < menuRolesRun, "F1-T2-ROLES run row must come before the F1-T2b-MENU_ROLES row");

        var step = Assert.Single(Section(bitacora, "## Pendiente").Split('\n'), line => line.StartsWith("4. ", StringComparison.Ordinal));
        Assert.Contains(Roles, step);
        Assert.Contains("Hecho el 2026-11-27", step);
    }
}
