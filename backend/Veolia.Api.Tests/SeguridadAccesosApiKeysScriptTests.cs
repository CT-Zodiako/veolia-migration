using System.Text.RegularExpressions;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/apikeys.md T2 (S2, S4, S8, S9). The versioned script (never executed by the tests) creates in VEOLIA_SEG,
/// like the other security tables, the key table shared with APItarifasOCI: only the SHA-256 of each key (uppercase
/// hex, unique), its 12-character prefix, client, optional expiry, revocation data and last use, with sequence
/// SAUGE_APIKEY. TARIFICADOR (the Veolia API) sees it through private synonyms with SELECT, INSERT and UPDATE (keys are
/// revoked, never deleted); the APItarifasOCI user, still unnamed (placeholder &lt;USUARIO_APITARIFAS&gt;), gets SELECT
/// and UPDATE on APIK_ULTIMOUSO only. L16: in the current installation APItarifasOCI connects as TARIFICADOR, so that
/// case grants only UPDATE (APIK_ULTIMOUSO) (SELECT is already granted) and the verifications accept it. It never
/// changes existing data and keeps a single-statement DBeaver version.
/// </summary>
public sealed class SeguridadAccesosApiKeysScriptTests
{
    private const string Script = "F7-T2-APIKEYS.sql";
    private const string DbeaverScript = "F7-T2-APIKEYS.dbeaver.sql";
    private const string Tabla = "AUGE_APIKEY";
    private const string Secuencia = "SAUGE_APIKEY";
    private const string Marcador = "<USUARIO_APITARIFAS>";
    private const string UltimoUsoTarificador = "GRANT UPDATE (APIK_ULTIMOUSO) ON VEOLIA_SEG.AUGE_APIKEY TO TARIFICADOR";
    private const string ColumnasRevocacion = "'APIK_REVOCADA', 'APIK_FECHAREVOCACION', 'APIK_REVOCADAPOR', 'APIK_MOTIVOREVOCACION'";

    // S9, column by column.
    private static readonly string[] Columnas =
    [
        "APIK_ID NUMBER NOT NULL",
        "APIK_CLIENTE VARCHAR2(100) NOT NULL",
        "APIK_DESCRIPCION VARCHAR2(400)",
        "APIK_PREFIJO VARCHAR2(16) NOT NULL",
        "APIK_HASH CHAR(64) NOT NULL",
        "APIK_FECHACREACION TIMESTAMP DEFAULT SYSTIMESTAMP NOT NULL",
        "APIK_CREADOPOR NUMBER",
        "APIK_VENCE TIMESTAMP",
        "APIK_REVOCADA NUMBER(1,0) DEFAULT 0 NOT NULL",
        "APIK_FECHAREVOCACION TIMESTAMP",
        "APIK_REVOCADAPOR NUMBER",
        "APIK_MOTIVOREVOCACION VARCHAR2(400)",
        "APIK_ULTIMOUSO TIMESTAMP",
        "CONSTRAINT PK_AUGE_APIKEY PRIMARY KEY (APIK_ID)",
        "CONSTRAINT UK_APIK_HASH UNIQUE (APIK_HASH)",
        "CONSTRAINT CK_APIK_REVOCADA CHECK (APIK_REVOCADA IN (0, 1))",
        "CONSTRAINT CK_APIK_REVOCACION CHECK (APIK_REVOCADA = 0 OR APIK_FECHAREVOCACION IS NOT NULL)",
    ];

    private static string Folder => Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Veolia.Api", "Database", "SeguridadAccesos");

    private static string Raw(string name) => File.ReadAllText(Path.Combine(Folder, name));

    private static string RawDbeaver() => File.ReadAllText(Path.Combine(Folder, "dbeaver", DbeaverScript));

    private static string Collapse(string text) => Regex.Replace(text, @"\s+", " ");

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

    private static List<string> TableBody(string sql)
    {
        var match = Regex.Match(sql, $@"CREATE TABLE VEOLIA_SEG\.{Tabla} \( (.*?) \)'?;");
        Assert.True(match.Success, $"missing CREATE TABLE VEOLIA_SEG.{Tabla}");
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

    [Fact]
    public void Table_HasExactlyTheContractColumnsAndConstraints_InBothVersions()
    {
        Assert.Equal(Columnas, TableBody(Sql()));
        Assert.Equal(Columnas, TableBody(Dbeaver()));
        foreach (var sql in new[] { Sql(), Dbeaver() })
        {
            Assert.Contains($"CREATE SEQUENCE VEOLIA_SEG.{Secuencia} START WITH 1 INCREMENT BY 1 CACHE 20 NOCYCLE", sql);
            Assert.Contains($"COMMENT ON TABLE VEOLIA_SEG.{Tabla} IS", sql);
            foreach (var columna in new[] { "APIK_PREFIJO", "APIK_HASH", "APIK_VENCE", "APIK_REVOCADA", "APIK_ULTIMOUSO" })
            {
                Assert.Contains($"COMMENT ON COLUMN VEOLIA_SEG.{Tabla}.{columna} IS", sql);
            }
        }
    }

    // S2/S5: never the key itself; the header states the validity rule APItarifasOCI applies (S9 amended, L9: the
    // database server clock without session time-zone conversion) and the key format.
    [Fact]
    public void Header_StatesHashOnly_TheValidityRule_AndTheKeyFormat()
    {
        var prose = Prose(Raw(Script));

        Assert.Contains("SHA-256", prose);
        Assert.Contains("nunca se guarda", prose);
        Assert.Contains("APIK_REVOCADA = 0 AND (APIK_VENCE IS NULL OR APIK_VENCE > CAST(SYSTIMESTAMP AS TIMESTAMP))", prose);
        Assert.Contains("TRUNC(:venceDia) + 1 - 1/86400", prose);
        foreach (var raw in new[] { Raw(Script), RawDbeaver() })
        {
            Assert.DoesNotMatch(@"APIK_VENCE\s*[<>]=?\s*SYSTIMESTAMP", raw);
        }

        Assert.Contains("ato_", prose);
        Assert.Contains("X-Api-Key", prose);
        Assert.DoesNotMatch(@"\bAPIK_(LLAVE|CLAVE|KEY|PLANO)\b", Sql());
    }

    [Fact]
    public void NoCrossSchemaForeignKey_AndTheHeaderExplainsWhy()
    {
        foreach (var sql in new[] { Sql(), Dbeaver() })
        {
            Assert.DoesNotContain("REFERENCES", sql);
            Assert.DoesNotMatch(@"\bAUGE_SISUSUARIO\b", sql);
        }

        Assert.Contains("Sin clave foranea hacia TARIFICADOR.AUGE_SISUSUARIO", Prose(Raw(Script)));
    }

    // Least privilege for the Veolia API: read and issue (SELECT, INSERT) and revoke — L13 A3: UPDATE only of the four
    // revocation columns, never the whole table (the hash, prefix, client or last use stay out of its reach); no DELETE
    // (keys are revoked, never deleted).
    [Fact]
    public void TarificadorGrants_AreSelectInsert_UpdateOfTheRevocationColumns_AndSequenceSelect_InBothVersions()
    {
        string[] expected =
        [
            $"SELECT ON VEOLIA_SEG.{Secuencia} TO TARIFICADOR",
            $"SELECT, INSERT ON VEOLIA_SEG.{Tabla} TO TARIFICADOR",
        ];
        const string columnas = "GRANT UPDATE (APIK_REVOCADA, APIK_FECHAREVOCACION, APIK_REVOCADAPOR, APIK_MOTIVOREVOCACION) ON VEOLIA_SEG.AUGE_APIKEY TO TARIFICADOR;";
        Assert.Equal(expected, Grants(Sql()).Order(StringComparer.Ordinal));
        Assert.Equal(expected, Grants(Dbeaver()).Order(StringComparer.Ordinal));
        foreach (var sql in new[] { Sql(), Dbeaver() })
        {
            Assert.DoesNotMatch(@"\bGRANT\b[^;]*\b(ALL|ALTER|INDEX|REFERENCES|DELETE)\b", sql);
            Assert.Contains(columnas, sql);
        }

        // Literal UPDATE grants to TARIFICADOR: the main script has only the revocation columns (the APItarifasOCI
        // grant goes through v_usuario); the DBeaver version adds the L16 manual step (APItarifasOCI as TARIFICADOR).
        const string updateATarificador = @"\bGRANT\b[^;']*\bUPDATE\b[^;']*TO TARIFICADOR;";
        Assert.Equal([columnas], Regex.Matches(Sql(), updateATarificador).Select(m => m.Value));
        Assert.Equal([columnas, UltimoUsoTarificador + ";"], Regex.Matches(Dbeaver(), updateATarificador).Select(m => m.Value));

        Assert.Contains("nunca se borran", Prose(Raw(Script)));
    }

    [Fact]
    public void Synonyms_KeepTheSameNamesInTarificador_InBothVersions()
    {
        string[] expected = [$"TARIFICADOR.{Tabla} FOR VEOLIA_SEG.{Tabla}", $"TARIFICADOR.{Secuencia} FOR VEOLIA_SEG.{Secuencia}"];
        Assert.Equal(expected, Synonyms(Sql()).Order(StringComparer.Ordinal));
        Assert.Equal(expected, Synonyms(Dbeaver()).Order(StringComparer.Ordinal));
    }

    // S4/S8: the APItarifasOCI user reads the table and writes only the last-use date. The user is not named yet: the
    // main script carries the placeholder in one constant and skips the grants (with a message) until it is replaced;
    // the DBeaver version has the two plain GRANTs to replace before running them.
    [Fact]
    public void ApiTarifasGrants_AreSelectAndUpdateOfLastUseOnly_WithTheMarkedPlaceholder()
    {
        var sql = Sql();
        var dbeaver = Dbeaver();

        Assert.Contains($"c_usuario_apitarifas CONSTANT VARCHAR2(128) := '{Marcador}';", sql);
        Assert.Contains("IF c_usuario_apitarifas LIKE '<%' THEN", sql);
        Assert.Contains("'GRANT SELECT ON VEOLIA_SEG.AUGE_APIKEY TO ' || v_usuario", sql);
        Assert.Contains("'GRANT UPDATE (APIK_ULTIMOUSO) ON VEOLIA_SEG.AUGE_APIKEY TO ' || v_usuario", sql);
        Assert.Contains("RAISE_APPLICATION_ERROR(-20902,", sql);

        Assert.Contains($"GRANT SELECT ON VEOLIA_SEG.{Tabla} TO {Marcador};", dbeaver);
        Assert.Contains($"GRANT UPDATE (APIK_ULTIMOUSO) ON VEOLIA_SEG.{Tabla} TO {Marcador};", dbeaver);

        foreach (var text in new[] { sql, dbeaver })
        {
            var aApiTarifas = Regex.Matches(text, @"GRANT ([^;']*?) ON (\S+) TO (?:<USUARIO_APITARIFAS>|' \|\| v_usuario)").Select(m => $"{m.Groups[1].Value} ON {m.Groups[2].Value}").ToList();
            Assert.Equal([$"SELECT ON VEOLIA_SEG.{Tabla}", $"UPDATE (APIK_ULTIMOUSO) ON VEOLIA_SEG.{Tabla}"], aApiTarifas);
        }

        foreach (var raw in new[] { Raw(Script), RawDbeaver() })
        {
            Assert.Contains("REEMPLAZAR", raw);
            Assert.Contains(Marcador, raw);
        }

        // Verified on the database: table and column privileges of every grantee other than TARIFICADOR.
        Assert.Contains($"FROM DBA_TAB_PRIVS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = '{Tabla}' AND GRANTEE <> 'TARIFICADOR'", sql);
        Assert.Contains($"FROM DBA_COL_PRIVS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = '{Tabla}'", sql);
    }

    // L16: APItarifasOCI connects as TARIFICADOR (current installation). The main block, with the placeholder replaced
    // by TARIFICADOR, grants only UPDATE (APIK_ULTIMOUSO) (SELECT is already granted to TARIFICADOR, never repeated);
    // for any other user it grants SELECT and UPDATE (APIK_ULTIMOUSO). The DBeaver version documents both cases.
    [Fact]
    public void ApiTarifasAsTarificador_GetsOnlyUpdateOfLastUse_WithoutRepeatingSelect()
    {
        var sql = Sql();
        Assert.Contains("v_usuario := DBMS_ASSERT.ENQUOTE_NAME(UPPER(c_usuario_apitarifas), FALSE); "
            + "IF UPPER(c_usuario_apitarifas) <> 'TARIFICADOR' THEN "
            + "EXECUTE IMMEDIATE 'GRANT SELECT ON VEOLIA_SEG.AUGE_APIKEY TO ' || v_usuario; END IF; "
            + "EXECUTE IMMEDIATE 'GRANT UPDATE (APIK_ULTIMOUSO) ON VEOLIA_SEG.AUGE_APIKEY TO ' || v_usuario;", sql);
        Assert.Contains("'APItarifasOCI usa TARIFICADOR: SELECT ya otorgado; otorgado UPDATE (APIK_ULTIMOUSO).'", sql);
        Assert.Contains("Si APItarifasOCI usa TARIFICADOR", Prose(Raw(Script)));

        var dbeaver = Dbeaver();
        var paso = dbeaver.IndexOf(UltimoUsoTarificador + ";", StringComparison.Ordinal);
        var sinonimos = dbeaver.IndexOf("CREATE OR REPLACE SYNONYM TARIFICADOR.SAUGE_APIKEY", StringComparison.Ordinal);
        var otroUsuario = dbeaver.IndexOf($"GRANT SELECT ON VEOLIA_SEG.{Tabla} TO {Marcador};", StringComparison.Ordinal);
        Assert.True(sinonimos >= 0 && paso > sinonimos && otroUsuario > paso, "DBeaver: TARIFICADOR case after the synonyms, before the other-user GRANTs");
        Assert.DoesNotContain($"GRANT SELECT ON VEOLIA_SEG.{Tabla} TO TARIFICADOR;", dbeaver);
        var prosa = Prose(RawDbeaver());
        Assert.Contains("Si APItarifasOCI usa TARIFICADOR", prosa);
        Assert.Contains("instalacion actual", prosa);
    }

    [Fact]
    public void Main_ChecksSchemaAndNameClashesFirst_AndCreatesEachObjectOnlyIfMissing()
    {
        var sql = Sql();

        var schema = sql.IndexOf("RAISE_APPLICATION_ERROR(-20900,", StringComparison.Ordinal);
        var clash = sql.IndexOf("RAISE_APPLICATION_ERROR(-20901,", StringComparison.Ordinal);
        var firstCreate = sql.IndexOf("EXECUTE IMMEDIATE", StringComparison.Ordinal);
        Assert.True(schema >= 0 && clash > schema && firstCreate > clash, "checks must precede the first EXECUTE IMMEDIATE");
        Assert.Contains($"AND OBJECT_NAME IN ('{Tabla}', '{Secuencia}') AND OBJECT_TYPE <> 'SYNONYM'", sql);
        Assert.Contains($"FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = '{Tabla}'", sql);
        Assert.Contains($"FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'VEOLIA_SEG' AND SEQUENCE_NAME = '{Secuencia}'", sql);
        Assert.Contains("ya existia; no se modifico.", sql);
        Assert.DoesNotContain("TABLESPACE", sql);
        Assert.DoesNotContain("DDL_LOCK_TIMEOUT", sql);
    }

    [Fact]
    public void Scripts_NeverModifyExistingData()
    {
        foreach (var sql in new[] { Sql(), Dbeaver() })
        {
            Assert.DoesNotMatch(@"\b(INSERT INTO|UPDATE \S+ SET|DELETE FROM|MERGE INTO|ALTER TABLE|TRUNCATE|DROP|REVOKE)\b", sql);
        }
    }

    [Fact]
    public void Verification_ChecksObjectsConstraintsGrantsSynonymsAndEmptyTable()
    {
        var sql = Sql();

        Assert.Contains($"SELECT OWNER, TABLE_NAME FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = '{Tabla}';", sql);
        Assert.Contains($"FROM ALL_INDEXES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = '{Tabla}' ORDER BY INDEX_NAME;", sql);
        Assert.Contains($"SELECT SEQUENCE_OWNER, SEQUENCE_NAME, CACHE_SIZE FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'VEOLIA_SEG' AND SEQUENCE_NAME = '{Secuencia}';", sql);
        Assert.Contains($"FROM ALL_CONSTRAINTS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = '{Tabla}' AND GENERATED = 'USER NAME'", sql);
        Assert.Contains($"FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME = '{Tabla}'", sql);
        Assert.Contains("AND PRIVILEGE NOT IN ('INSERT', 'SELECT')", sql);
        // Column privileges of TARIFICADOR (A3): UPDATE of exactly the four revocation columns.
        Assert.Contains($"FROM DBA_COL_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME = '{Tabla}'", sql);
        // L16: the "0 rows" query accepts APIK_ULTIMOUSO (APItarifasOCI as TARIFICADOR); the first query then lists 5.
        foreach (var (texto, prosa) in new[] { (sql, Prose(Raw(Script))), (Dbeaver(), Prose(RawDbeaver())) })
        {
            Assert.Contains($"AND (PRIVILEGE <> 'UPDATE' OR COLUMN_NAME NOT IN ({ColumnasRevocacion}, 'APIK_ULTIMOUSO'))", texto);
            Assert.Contains("5 filas si APItarifasOCI usa TARIFICADOR", prosa);
            Assert.Contains("0 filas si APItarifasOCI usa TARIFICADOR", prosa);
        }

        // The APItarifasOCI check excludes TARIFICADOR's column grants.
        Assert.Contains($"FROM DBA_COL_PRIVS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = '{Tabla}' AND GRANTEE <> 'TARIFICADOR'", sql);
        Assert.Contains($"FROM ALL_SYNONYMS WHERE OWNER = 'TARIFICADOR' AND SYNONYM_NAME IN ('{Tabla}', '{Secuencia}')", sql);
        Assert.Contains($"SELECT COUNT(*) AS LLAVES FROM VEOLIA_SEG.{Tabla};", sql);
    }

    [Fact]
    public void Rollback_IsCommented_InDependencyOrder()
    {
        var comments = Comments(Raw(Script));
        string[] steps =
        [
            $"-- DROP SYNONYM TARIFICADOR.{Tabla};",
            $"-- DROP SYNONYM TARIFICADOR.{Secuencia};",
            $"-- REVOKE SELECT ON VEOLIA_SEG.{Tabla} FROM {Marcador};",
            $"-- REVOKE UPDATE ON VEOLIA_SEG.{Tabla} FROM {Marcador};",
            $"-- REVOKE SELECT, INSERT ON VEOLIA_SEG.{Tabla} FROM TARIFICADOR;",
            $"-- REVOKE UPDATE ON VEOLIA_SEG.{Tabla} FROM TARIFICADOR;",
            $"-- REVOKE SELECT ON VEOLIA_SEG.{Secuencia} FROM TARIFICADOR;",
            $"-- DROP TABLE VEOLIA_SEG.{Tabla} PURGE;",
            $"-- DROP SEQUENCE VEOLIA_SEG.{Secuencia};",
        ];
        var positions = steps.Select(step => comments.IndexOf(step, StringComparison.Ordinal)).ToArray();

        Assert.All(positions, position => Assert.True(position >= 0));
        Assert.Equal(positions.Order(), positions);

        // L16: removing only the last-use grant of TARIFICADOR. Oracle revokes UPDATE for the whole table (ORA-01750
        // for a column list), which also removes the revocation columns: they are granted again right after.
        var parcial = $"-- REVOKE UPDATE ON VEOLIA_SEG.{Tabla} FROM TARIFICADOR;\n"
            + $"-- GRANT UPDATE ({ColumnasRevocacion.Replace("'", "", StringComparison.Ordinal)}) ON VEOLIA_SEG.{Tabla} TO TARIFICADOR;";
        Assert.True(comments.IndexOf(parcial, StringComparison.Ordinal) > positions[^1], "partial rollback after the full rollback");
        var prosa = Prose(Raw(Script));
        Assert.Contains("ORA-01750", prosa);
        Assert.Contains($"Si APItarifasOCI usa TARIFICADOR, omitir las dos REVOKE de {Marcador}", prosa);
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
        var clash = sql.IndexOf($"AND OBJECT_NAME IN ('{Tabla}', '{Secuencia}') AND OBJECT_TYPE <> 'SYNONYM';", StringComparison.Ordinal);
        var firstCreate = sql.IndexOf("CREATE ", StringComparison.Ordinal);
        Assert.True(schema >= 0 && clash > schema && firstCreate > clash, "DBeaver: checks must precede the first CREATE");
    }

    [Fact]
    public void Readme_ListsTheScriptAfterTheSecondFactorStep_AndItsErrors()
    {
        var readme = Raw("README.md");
        var order = Section(readme, "## Orden de ejecución");

        var previous = order.IndexOf("`F3-T2-SEGUNDO_FACTOR.sql`", StringComparison.Ordinal);
        var step = order.IndexOf($"`{Script}`", StringComparison.Ordinal);
        Assert.True(previous >= 0 && step > previous, "README: the F7 step must follow the F3 step");
        Assert.Matches($@"(?m)^12\. `{Regex.Escape(Script)}`: .*{Tabla}.*APItarifasOCI", order);
        Assert.Contains($"dbeaver/{DbeaverScript}", order);
        Assert.Contains(Marcador, order);
        Assert.Contains("APIK_ULTIMOUSO", order);
        // L16: the current installation (APItarifasOCI as TARIFICADOR) runs only the last-use grant.
        var paso = order[step..];
        Assert.Contains($"`{UltimoUsoTarificador}`", paso);
        Assert.Contains("Si APItarifasOCI usa TARIFICADOR", paso);
        Assert.Contains("5 filas si APItarifasOCI usa TARIFICADOR", paso);
        Assert.Contains("0 filas si APItarifasOCI usa TARIFICADOR", paso);

        var errors = Section(readme, "## Si aparece un error ORA-");
        foreach (var code in new[] { "ORA-20900", "ORA-20901", "ORA-20902" })
        {
            Assert.Matches($@"(?m)^\| (?:[^|\n]*, )?{code}[ ,|]", errors);
        }
    }
}
