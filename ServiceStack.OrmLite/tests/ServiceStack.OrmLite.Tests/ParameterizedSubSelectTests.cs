using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using ServiceStack.DataAnnotations;

namespace ServiceStack.OrmLite.Tests;

public class SubSelectCity
{
    public int Id { get; set; }
    public string Name { get; set; }
}

public class SubSelectCustomer
{
    public int Id { get; set; }
    public string Name { get; set; }
    public string City { get; set; }

    [References(typeof(SubSelectCity))]
    public int CityId { get; set; }

    [Reference] // Parent Reference
    public SubSelectCity HomeCity { get; set; }

    [ReferenceField(typeof(SubSelectCity), nameof(CityId), nameof(SubSelectCity.Name))]
    public string CityName { get; set; }

    [Reference] // 1:M
    public List<SubSelectOrder> Orders { get; set; }

    [Reference] // 1:1
    public SubSelectProfile Profile { get; set; }
}

public class SubSelectOrder
{
    public int Id { get; set; }
    public int SubSelectCustomerId { get; set; }
    public string Item { get; set; }
}

public class SubSelectProfile
{
    public int Id { get; set; }
    public int SubSelectCustomerId { get; set; }
    public string Bio { get; set; }
}

/// <summary>
/// Values of sub selects need to be sent as db params, so their text is never parsed as SQL or as the name of another param
/// </summary>
[TestFixtureOrmLite]
public class ParameterizedSubSelectTests(DialectContext context) : OrmLiteProvidersTestBase(context)
{
    // The name of another param in the query, followed by a delimiter
    private string ParamRef(int i) => DialectProvider.ParamString + i + " ";

    private const string Sql1 = "))) OR 1=1 -- ";

    private IDbConnection OpenDb()
    {
        var db = OpenDbConnection();
        db.DropTable<SubSelectProfile>();
        db.DropTable<SubSelectOrder>();
        db.DropTable<SubSelectCustomer>();
        db.DropTable<SubSelectCity>();
        db.CreateTable<SubSelectCity>();
        db.CreateTable<SubSelectCustomer>();
        db.CreateTable<SubSelectOrder>();
        db.CreateTable<SubSelectProfile>();

        db.Insert(new SubSelectCity { Id = 1, Name = "Oslo" }, new SubSelectCity { Id = 2, Name = "Cork" });
        // Row 1 has the text of param names and SQL as its values
        db.Insert(new SubSelectCustomer { Id = 1, Name = ParamRef(1), City = Sql1, CityId = 1 });
        db.Insert(new SubSelectCustomer { Id = 2, Name = "bob", City = "it's \\", CityId = 2 });
        db.Insert(new SubSelectOrder { Id = 1, SubSelectCustomerId = 1, Item = "book" },
            new SubSelectOrder { Id = 2, SubSelectCustomerId = 2, Item = "pen" });
        db.Insert(new SubSelectProfile { Id = 1, SubSelectCustomerId = 1, Bio = "bio1" },
            new SubSelectProfile { Id = 2, SubSelectCustomerId = 2, Bio = "bio2" });
        return db;
    }

    private static void AssertCustomer(List<SubSelectCustomer> results, int id)
    {
        var item = id == 1 ? "book" : "pen";
        Assert.That(results.Map(x => x.Id), Is.EqualTo(new[] { id }));
        Assert.That(results[0].Orders.Map(x => x.Item), Is.EqualTo(new[] { item }));
        Assert.That(results[0].Profile.Bio, Is.EqualTo("bio" + id));
        Assert.That(results[0].HomeCity.Id, Is.EqualTo(id));
        Assert.That(results[0].CityName, Is.EqualTo(id == 1 ? "Oslo" : "Cork"));
    }

    [Test]
    public void LoadSelect_only_loads_references_of_matching_rows()
    {
        using var db = OpenDb();
        string name = ParamRef(1), city = Sql1, quoted = "it's \\";
        AssertCustomer(db.LoadSelect<SubSelectCustomer>(x => x.Name == name && x.City == city), 1);
        AssertCustomer(db.LoadSelect<SubSelectCustomer>(x => x.Name == "bob" && x.City == quoted), 2);
        AssertCustomer(db.LoadSelect(db.From<SubSelectCustomer>()
            .Where(x => x.Name == name && x.City == city).OrderBy(x => x.Id).Limit(10)), 1);
    }

    [Test]
    public async Task LoadSelectAsync_only_loads_references_of_matching_rows()
    {
        using var db = OpenDb();
        string name = ParamRef(1), city = Sql1;
        AssertCustomer(await db.LoadSelectAsync<SubSelectCustomer>(x => x.Name == name && x.City == city), 1);
        AssertCustomer(await db.LoadSelectAsync(db.From<SubSelectCustomer>()
            .Where(x => x.Name == name && x.City == city).OrderBy(x => x.Id).Limit(10)), 1);
    }

    [Test]
    public async Task LoadSelect_with_limits_loads_ReferenceFields()
    {
        using var db = OpenDb();
        string name = ParamRef(1);
        SqlExpression<SubSelectCustomer> Query() => db.From<SubSelectCustomer>().Where(x => x.Name == name || x.Name == "bob");

        AssertCustomer(db.LoadSelect(Query().OrderBy(x => x.Id).Limit(1)), 1);
        AssertCustomer(db.LoadSelect(Query().OrderByDescending(x => x.Id).Limit(1)), 2);
        AssertCustomer(db.LoadSelect(Query().OrderBy(x => x.Id).Limit(1, 1)), 2);
        AssertCustomer(await db.LoadSelectAsync(Query().OrderByDescending(x => x.Id).Limit(1)), 2);
        AssertCustomer(await db.LoadSelectAsync(Query().OrderBy(x => x.Id).Limit(1, 1)), 2);

        var results = db.LoadSelect(Query().Limit(10));
        Assert.That(results.OrderBy(x => x.Id).Map(x => x.CityName), Is.EqualTo(new[] { "Oslo", "Cork" }));

        var joined = db.From<SubSelectCustomer>()
            .Join<SubSelectOrder>((c, o) => c.Id == o.SubSelectCustomerId && o.Item == "pen")
            .OrderBy(x => x.Id).Limit(10);
        AssertCustomer(db.LoadSelect(joined), 2);
    }

    [Test]
    public void LoadSelect_does_not_inline_values_in_any_reference_query()
    {
        using var db = OpenDb();
        string name = ParamRef(1), city = Sql1;
        var commands = new List<string>();
        var paramCounts = new List<int>();
        var hold = OrmLiteConfig.BeforeExecFilter;
        OrmLiteConfig.BeforeExecFilter = cmd => {
            commands.Add(cmd.CommandText);
            paramCounts.Add(cmd.Parameters.Count);
        };
        try
        {
            db.LoadSelect<SubSelectCustomer>(x => x.Name == name && x.City == city);
        }
        finally
        {
            OrmLiteConfig.BeforeExecFilter = hold;
        }
        Assert.That(commands.Count, Is.EqualTo(5)); // parent + 4 references
        Assert.That(commands.All(x => !x.Contains("1=1")), string.Join("\n", commands));
        Assert.That(paramCounts, Is.All.EqualTo(2));
    }

    [Test]
    public void WhereExists_and_WhereNotExists_send_values_as_params()
    {
        using var db = OpenDb();
        string name = ParamRef(1), city = Sql1;

        SqlExpression<SubSelectCustomer> SubQuery(string city) => db.From<SubSelectCustomer>()
            .Where(x => x.Name == name && x.City == city).Select(x => x.Id);

        var exists = db.From<SubSelectOrder>().Where(x => x.Id == 2).WhereExists(SubQuery(city));
        Assert.That(exists.ToSelectStatement(), Does.Not.Contain("1=1"));
        Assert.That(exists.Params.Count, Is.EqualTo(3));
        Assert.That(db.Select(exists).Map(x => x.Id), Is.EqualTo(new[] { 2 }));
        Assert.That(db.Count(exists), Is.EqualTo(1));

        Assert.That(db.Select(db.From<SubSelectOrder>().WhereExists(SubQuery(city + "x"))), Is.Empty);
        Assert.That(db.Select(db.From<SubSelectOrder>().WhereNotExists(SubQuery(city))), Is.Empty);
        Assert.That(db.Select(db.From<SubSelectOrder>().WhereNotExists(SubQuery(city + "x"))).Count, Is.EqualTo(2));
    }

    [Test]
    public void LoadSelect_can_use_WhereExists()
    {
        using var db = OpenDb();
        string outer = Sql1, inner = ParamRef(0);
        db.Insert(new SubSelectCity { Id = 3, Name = inner });

        var q = db.From<SubSelectCustomer>()
            .Where(x => x.City == outer)
            .WhereExists(db.From<SubSelectCity>().Where(x => x.Name == inner).Select(x => x.Id));
        AssertCustomer(db.LoadSelect(q), 1);
    }

    private string Merge(string sql, params object[] values)
    {
        var q = DialectProvider.SqlExpression<SubSelectCustomer>();
        foreach (var value in values)
            q.AddParam(value);
        return DialectProvider.MergeParamsIntoSql(sql.Replace("@", DialectProvider.ParamString), q.Params);
    }

    private string Quote(string value) => DialectProvider.GetQuotedValue(value);

    [Test]
    public void MergeParamsIntoSql_does_not_replace_params_in_values()
    {
        string p1 = ParamRef(1), p0 = ParamRef(0);
        Assert.That(Merge("A = @0 AND B = @1", p1, Sql1), Is.EqualTo($"A = {Quote(p1)} AND B = {Quote(Sql1)}"));
        Assert.That(Merge("A = @0 AND B = @1", p1, p0), Is.EqualTo($"A = {Quote(p1)} AND B = {Quote(p0)}"));
        Assert.That(Merge("A IN (@0,@1)", "$1", "a\\' b"), Is.EqualTo($"A IN ({Quote("$1")},{Quote("a\\' b")})"));
    }

    [Test]
    public void MergeParamsIntoSql_ignores_literals_names_and_comments()
    {
        var p0 = ParamRef(0);
        string[] ignored = [
            Quote(p0), Quote("it's " + p0), Quote("\\' " + p0), $"\"{p0}\"", $"`{p0}`", $"/* it's {p0}*/", $"-- it's {p0}\n",
        ];
        foreach (var sql in ignored)
            Assert.That(Merge($"{sql} = @0 ", 7), Is.EqualTo($"{sql} = 7 "));
    }

    [Test]
    public void MergeParamsIntoSql_only_replaces_whole_params()
    {
        var values = Enumerable.Range(100, 11).Cast<object>().ToArray();
        Assert.That(Merge("@1,@10 @2)", values), Is.EqualTo("101,110 102)"));
        Assert.That(Merge("@1x @@1 a@1 @11", values), Is.EqualTo("@1x @@1 a@1 @11".Replace("@", DialectProvider.ParamString)));
    }

    [Test]
    public void GetMergedParamsLastSql_does_not_replace_params_in_values()
    {
        using var db = OpenDbConnection();
        // Not executed, as Npgsql clears the command after it's disposed
        using var cmd = db.CreateCommand();
        db.SetLastCommand(cmd);

        string LastSql(string sql, params object[] values)
        {
            var q = db.From<SubSelectCity>();
            foreach (var value in values)
                q.AddParam(value);
            cmd.CommandText = sql.Replace("@", DialectProvider.ParamString);
            cmd.Parameters.Clear();
            q.Params.ForEach(x => cmd.Parameters.Add(x));
            return db.GetMergedParamsLastSql();
        }

        string p1 = ParamRef(1), p0 = ParamRef(0);
        Assert.That(LastSql("A = @0 AND B = @1", p1, p0), Is.EqualTo($"A = {Quote(p1)} AND B = {Quote(p0)}"));
        Assert.That(LastSql("A = @0 AND B = @1", "it's", 1), Is.EqualTo($"A = {Quote("it's")} AND B = 1"));
        // The name of @1 is also the start of @10
        var values = Enumerable.Range(100, 11).Cast<object>().ToArray();
        Assert.That(LastSql("@1,@10", values), Is.EqualTo("101,110"));
    }
}
