using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace ServiceStack.OrmLite.Tests;

/// <summary>
/// Verifies fragments are rejected when they use quotes that the RDBMS reads differently to hide sql
/// </summary>
[TestFixtureOrmLite]
public class SqlFragmentInjectionTests(DialectContext context) : OrmLiteProvidersTestBase(context)
{
    public class FragmentProduct
    {
        public int Id { get; set; }
        public string Name { get; set; }
    }

    public class FragmentSecret
    {
        public int Id { get; set; }
        public string Value { get; set; }
    }

    // Select expressions that contain quotes within other quotes, {0} is replaced to keep aliases unique
    private IEnumerable<string> GetQuotedExpressions()
    {
        if (Dialect.AnyMySql.HasFlag(Dialect))
            return ["1 AS `{0}'`", "1 AS `{0}\"`", "\"{0}'\"", "'{0}\\''", "\"{0}\\\"\"", "1 #{0}'\n"];
        if (Dialect.AnyPostgreSql.HasFlag(Dialect))
            return ["1 AS \"{0}'\"", "$${0}'$$", "$tag${0}'$tag$", "E'{0}\\''"];
        if (Dialect.AnySqlServer.HasFlag(Dialect))
            return ["1 AS \"{0}'\"", "1 AS [{0}']", "1 AS [{0}\"]", "1 AS [{0}]]']"];
        if (Dialect == Dialect.Sqlite)
            return ["1 AS \"{0}'\"", "1 AS `{0}'`", "1 AS `{0}\"`", "1 AS [{0}']", "1 AS [{0}\"]"];
        return ["1 AS \"{0}'\""];
    }

    [Test]
    public void Does_reject_sub_selects_hidden_between_quotes()
    {
        using var db = OpenDbConnection();
        db.DropAndCreateTable<FragmentProduct>();
        db.DropAndCreateTable<FragmentSecret>();
        db.Insert(new FragmentProduct { Id = 1, Name = "Apple" });
        db.Insert(new FragmentSecret { Id = 1, Value = "TOP-SECRET" });

        var subSelect = $"(SELECT {DialectProvider.GetQuotedColumnName("Value")} FROM {DialectProvider.GetQuotedTableName(nameof(FragmentSecret))})"
            + $" AS {DialectProvider.GetQuotedColumnName("Name")}";

        foreach (var quoted in GetQuotedExpressions())
        {
            var sql = $"{quoted.Replace("{0}", "a")}, {subSelect}, {quoted.Replace("{0}", "b")}";

            // Verify the RDBMS does execute the sub select, otherwise rejecting it doesn't test anything
            var rows = db.Select(db.From<FragmentProduct>().UnsafeSelect(sql));
            Assert.That(rows[0].Name, Is.EqualTo("TOP-SECRET"), sql);

            Assert.Throws<ArgumentException>(() => db.From<FragmentProduct>().Select(sql), sql);
            Assert.Throws<ArgumentException>(() => db.From<FragmentProduct>().SelectDistinct(sql), sql);
        }

        db.DropTable<FragmentProduct>();
        db.DropTable<FragmentSecret>();
    }

    [Test]
    public void Does_allow_keywords_and_quotes_in_string_values()
    {
        using var db = OpenDbConnection();
        db.DropAndCreateTable<FragmentProduct>();
        db.Insert(new FragmentProduct { Id = 1, Name = "say \"select\"" });
        db.Insert(new FragmentProduct { Id = 2, Name = "it's [a] `table`" });

        var name = DialectProvider.GetQuotedColumnName("Name");
        Assert.That(db.Select(db.From<FragmentProduct>().Where($"{name} = 'say \"select\"'")).Map(x => x.Id),
            Is.EqualTo(new[] { 1 }));
        Assert.That(db.Select(db.From<FragmentProduct>().Where($"{name} = 'it''s [a] `table`'")).Map(x => x.Id),
            Is.EqualTo(new[] { 2 }));

        db.DropTable<FragmentProduct>();
    }
}
