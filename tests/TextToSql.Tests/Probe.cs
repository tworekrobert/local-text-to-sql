using Microsoft.Data.Sqlite;

namespace TextToSql.Tests;

public sealed class Probe
{
    [Fact]
    public void Compile_options()
    {
        using var c = new SqliteConnection("Data Source=:memory:");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA compile_options";
        using var r = cmd.ExecuteReader();
        var all = new List<string>();
        while (r.Read()) all.Add(r.GetString(0));
        Assert.Fail("OPTIONS " + string.Join(",", all));
    }
}
