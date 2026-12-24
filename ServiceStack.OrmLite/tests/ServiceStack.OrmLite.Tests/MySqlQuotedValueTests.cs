using System.Linq;
using NUnit.Framework;
using ServiceStack.DataAnnotations;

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
