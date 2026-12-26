using System.Collections.Generic;
using System.Data;
using System.Linq;
using NUnit.Framework;
using ServiceStack.DataAnnotations;
using ServiceStack.OrmLite.MySql;

namespace ServiceStack.OrmLite.Tests;

public class MySqlQuotedValueTests
{
    private static readonly IOrmLiteDialectProvider[] Dialects = [MySqlDialect.Provider, MySqlConnectorDialect.Provider];

    // Returns the index after the string literal at the start of sql
    private static int LiteralEnd(string sql, bool backslashEscapes)
    {
        for (var i = 1; i < sql.Length; i++)
        {
            if (backslashEscapes && sql[i] == '\\')
                i++;
            else if (sql[i] == '\'' && i + 1 < sql.Length && sql[i + 1] == '\'')
                i++;
            else if (sql[i] == '\'')
                return i + 1;
        }
        return -1;
    }

    [Test]
    public void Quoted_values_are_a_single_literal_in_every_sql_mode(
        [ValueSource(nameof(Dialects))] IOrmLiteDialectProvider dialect,
        [Values("", "'", "''", "\\", "\\'", "\\\\'", "'\\", "O'Brien", "x'),(1,(SELECT 1)) # ", "x\\'),(1,(SELECT 1)) # ")] string value)
    {
        var sql = dialect.GetQuotedValue(value);
        Assert.That(LiteralEnd(sql, backslashEscapes: true), Is.EqualTo(sql.Length));
        Assert.That(LiteralEnd(sql, backslashEscapes: false), Is.EqualTo(sql.Length));
    }

    [Test]
    public void Does_escape_quotes_and_backslashes([ValueSource(nameof(Dialects))] IOrmLiteDialectProvider dialect)
    {
        Assert.That(dialect.GetQuotedValue("O'Brien"), Is.EqualTo("'O''Brien'"));
        Assert.That(dialect.GetQuotedValue("C:\\temp"), Is.EqualTo("'C:\\\\temp'"));
        Assert.That(dialect.GetQuotedValue("\\'"), Is.EqualTo("'\\\\'''"));
    }

    [Test]
    public void MySqlData_sends_non_ascii_values_as_hex()
    {
        IOrmLiteDialectProvider[] dialects = [MySqlDialect.Provider, MySqlDialectProvider.Instance];
        foreach (var dialect in dialects)
        {
            Assert.That(dialect.GetQuotedValue("\uFF07"), Is.EqualTo("_utf8mb4 0xEFBC87"));
            Assert.That(dialect.GetQuotedValue("é'"), Is.EqualTo("_utf8mb4 0xC3A927"));
            Assert.That(dialect.GetQuotedValue("\uFF07", typeof(string)), Is.EqualTo("_utf8mb4 0xEFBC87"));
            Assert.That(dialect.GetQuotedValue('\uFF07', typeof(char)), Is.EqualTo("_utf8mb4 0xEFBC87"));
        }
        // MySqlConnector always sends SQL as utf8mb4
        Assert.That(MySqlConnectorDialect.Provider.GetQuotedValue("é"), Is.EqualTo("'é'"));
    }
}

[TestFixtureOrmLiteDialects(Dialect.AnyMySql)]
public class MySqlNoBackslashEscapesTests(DialectContext context) : OrmLiteProvidersTestBase(context)
{
    public class QuotedValueItem
    {
        [AutoIncrement] public int Id { get; set; }
        public int CustomerId { get; set; }
        public string Item { get; set; }
    }

    [Test]
    public void BulkInsert_Sql_does_not_parse_values_as_SQL([Values] bool noBackslashEscapes)
    {
        const string injectRow = "'),(1,(SELECT 'injected')) # ";
        string[] items = ["O'Brien", "x" + injectRow, "C:\\temp", "x\\" + injectRow];

        using var db = OpenDbConnection();
        db.DropAndCreateTable<QuotedValueItem>();

        // Connections are pooled, so its sql_mode needs to be restored
        var sqlMode = db.Scalar<string>("SELECT @@SESSION.sql_mode");
        try
        {
            if (noBackslashEscapes)
                db.ExecuteSql("SET SESSION sql_mode = 'NO_BACKSLASH_ESCAPES'");

            db.BulkInsert(items.Select(x => new QuotedValueItem { CustomerId = 2, Item = x }),
                new BulkInsertConfig { Mode = BulkInsertMode.Sql });
        }
        finally
        {
            db.ExecuteSql("SET SESSION sql_mode = @sqlMode", new { sqlMode });
        }

        var rows = db.Select(db.From<QuotedValueItem>().OrderBy(x => x.Id));
        Assert.That(rows.All(x => x.CustomerId == 2));

        // Backslashes are always escaped, which NO_BACKSLASH_ESCAPES stores as 2 characters
        var expected = noBackslashEscapes
            ? items.Select(x => x.Replace("\\", "\\\\"))
            : items;
        Assert.That(rows.Select(x => x.Item), Is.EqualTo(expected));
    }
}

[TestFixtureOrmLiteDialects(Dialect.AnyMySql)]
public class MySqlCharSetTests(DialectContext context) : OrmLiteProvidersTestBase(context)
{
    [ServiceStack.DataAnnotations.Description("It\u2019s a table")]
    public class CharSetItem
    {
        public int Id { get; set; }
        [ServiceStack.DataAnnotations.Description("It\u2019s a column")]
        public string Item { get; set; }
        public Dictionary<string, string> Meta { get; set; }
    }

    // Characters which some character sets convert to a ' or \
    private const string Symbols = "\u02B9\u02BC\u02C8\u2018\u2019\u2032\uFF07\u2216\uFF3C\u00A5\u20A9";

    private IDbConnection OpenCharSetConnection(string charSet) => new OrmLiteConnectionFactory(
        DbFactory.ConnectionString.TrimEnd(';') + $";CharSet={charSet};Pooling=false", DialectProvider).OpenDbConnection();

    [Test]
    public void Bulk_APIs_do_not_parse_values_as_SQL(
        [Values("latin1", "sjis", "cp932", "euckr", "utf8mb4")] string charSet, [Values] bool noBackslashEscapes)
    {
        const string injectRow = "),(99,(SELECT 'injected'),NULL) # ";
        var items = Symbols.SelectMany(c => new[] { $"x{c}{injectRow}", $"x{c}'{injectRow}" })
            .Concat(["café", "日本語", "한국어", "😀", "O'Brien"]).ToList();
        var rows = items.Select((x, i) => new CharSetItem { Id = i + 1, Item = x, Meta = new() { ["key"] = x } }).ToList();

        using var db = OpenDbConnection();
        db.DropAndCreateTable<CharSetItem>();
        db.ExecuteSql($"ALTER TABLE {db.GetQuotedTableName<CharSetItem>()} CONVERT TO CHARACTER SET utf8mb4");

        using var charSetDb = OpenCharSetConnection(charSet);
        if (noBackslashEscapes)
            charSetDb.ExecuteSql("SET SESSION sql_mode = 'NO_BACKSLASH_ESCAPES'");

        void AssertRows()
        {
            var actual = db.Select(db.From<CharSetItem>().OrderBy(x => x.Id));
            Assert.That(actual.Select(x => x.Item), Is.EqualTo(items));
        }

        charSetDb.BulkInsert(rows, new BulkInsertConfig { Mode = BulkInsertMode.Sql });
        AssertRows();

        charSetDb.BulkUpsert(rows);
        AssertRows();

        db.DeleteAll<CharSetItem>();
        charSetDb.BulkUpsert(rows);
        AssertRows();
    }

    [Test]
    public void SqlFmt_does_not_parse_values_as_SQL([Values("latin1", "sjis", "euckr", "utf8mb4")] string charSet)
    {
        using var db = OpenCharSetConnection(charSet);
        foreach (var c in Symbols)
        {
            foreach (var value in new[] { $"{c} OR 1=1 # ", $"{c}' OR 1=1 # " })
            {
                Assert.That(db.Scalar<int>("SELECT {0} = 'x'".SqlFmt(DialectProvider, value)), Is.EqualTo(0));
            }
        }
    }
}
