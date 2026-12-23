using System.Net;
using System.Net.Http.Json;
using Npgsql;

namespace EasyPDM.Api.Tests;

[Collection("EasyPDM database")]
public class InsiderTests
{
    // Two administrators taking the role from each other, or deleting each other, at once.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_administrator_is_always_left(bool delete)
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        await using var conn = new NpgsqlConnection(EasyPDMWebApplicationFactory.ConnectionString);
        await conn.OpenAsync();
        async Task<object?> Sql(string sql) { await using var cmd = new NpgsqlCommand(sql, conn); return await cmd.ExecuteScalarAsync(); }
        try
        {
            var none = 0;
            for (var i = 0; i < 25; i++)
            {
                var ids = new List<Guid>();
                for (var k = 0; k < 2; k++)
                    ids.Add(await admin.CreateUserAsync($"a{k}{Guid.NewGuid():N}"[..14], "haslo1234"));
                await Sql($"UPDATE users SET role = CASE WHEN id IN ('{ids[0]}', '{ids[1]}') THEN 'admin' ELSE 'user' END;");
                using var one = factory.CreateClient();
                using var two = factory.CreateClient();
                var names = new[] { (string)(await Sql($"SELECT username FROM users WHERE id = '{ids[0]}'"))!, (string)(await Sql($"SELECT username FROM users WHERE id = '{ids[1]}'"))! };
                await one.LoginAsync(names[0], "haslo1234");
                await two.LoginAsync(names[1], "haslo1234");
                Task<HttpResponseMessage> Act(HttpClient c, Guid id) =>
                    delete ? c.DeleteAsync($"/api/users/{id}") : c.PatchAsJsonAsync($"/api/users/{id}", new { role = "user" });
                await Task.WhenAll(Act(one, ids[1]), Act(two, ids[0]));
                if ((long)(await Sql("SELECT count(*) FROM users WHERE role = 'admin'"))! == 0)
                    none++;
                await Sql("UPDATE users SET role = 'admin' WHERE username = 'admin';");
            }
            Assert.Equal(0, none);
        }
        finally { await Sql("UPDATE users SET role = 'admin' WHERE username = 'admin';"); }
    }
}
