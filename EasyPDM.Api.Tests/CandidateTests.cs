using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace EasyPDM.Api.Tests;

// Candidates (migration 107): somebody's own version of a CAD file waits beside the valid one until
// the project's lead picks it.
[Collection("EasyPDM database")]
public class CandidateTests
{
    private sealed record Team(EasyPDMWebApplicationFactory Factory, HttpClient Admin, HttpClient Lead, HttpClient Ewa, HttpClient Jan, Guid Project, string EwaName) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            foreach (var client in new[] { Admin, Lead, Ewa, Jan })
                client.Dispose();
            await Factory.DisposeAsync();
        }
    }

    private static async Task<Team> TeamAsync()
    {
        var factory = new EasyPDMWebApplicationFactory();
        var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var mark = Guid.NewGuid().ToString("N")[..8];
        var project = await admin.CreateProjectAsync("Candidates " + mark);
        async Task<(HttpClient Client, Guid Id)> UserAsync(string name)
        {
            var id = await admin.CreateUserAsync(name + mark, "haslo1234");
            await admin.GrantProjectAccessAsync(project, id);
            var client = factory.CreateClient();
            await client.LoginAsync(name + mark, "haslo1234");
            return (client, id);
        }
        var lead = await UserAsync("lead");
        var ewa = await UserAsync("ewa");
        var jan = await UserAsync("jan");
        await Ok(admin.PutAsJsonAsync($"/api/projects/{project}/lead-user", new { userId = lead.Id }));
        return new Team(factory, admin, lead.Client, ewa.Client, jan.Client, project, "ewa" + mark);
    }

    private static async Task<JsonElement> Ok(Task<HttpResponseMessage> task)
    {
        var response = await task;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage!.RequestUri}: {(int)response.StatusCode} {text}");
        return text == "" ? default : JsonSerializer.Deserialize<JsonElement>(text);
    }

    private static MultipartFormDataContent File(string content, string name, string role, string? stamp = null)
    {
        var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(content)), "file", name }, { new StringContent(role), "role" } };
        if (stamp is not null)
            form.Add(new StringContent(stamp), "contentVersion");
        return form;
    }

    private static async Task<Guid> SendAsync(HttpClient client, Guid item, string content, string name, object? details = null, string stamp = "c1")
    {
        var id = (await Ok(client.PostAsync($"/api/items/{item}/candidates", null))).GetProperty("id").GetGuid();
        await Ok(client.PostAsync($"/api/candidates/{id}/files", File(content, name, "cad", stamp)));
        await Ok(client.PostAsJsonAsync($"/api/candidates/{id}/submit", details ?? new { }));
        return id;
    }

    private static async Task<List<JsonElement>> ListAsync(HttpClient client, Guid item) =>
        [.. (await client.GetFromJsonAsync<JsonElement>($"/api/items/{item}/candidates")).GetProperty("candidates").EnumerateArray()];

    private static async Task<string> CadAsync(HttpClient client, Guid item)
    {
        var files = (await client.GetFromJsonAsync<JsonElement>($"/api/items/{item}/attachments")).EnumerateArray()
            .Where(a => a.GetProperty("role").GetString() == "cad").ToList();
        var texts = new List<string>();
        foreach (var a in files)
            texts.Add($"{a.GetProperty("fileName").GetString()}={await client.GetStringAsync($"/api/attachments/{a.GetProperty("id").GetGuid()}/file")}");
        return string.Join("|", texts.Order(StringComparer.Ordinal));
    }

    private static async Task<List<string>> NotificationsAsync(HttpClient client)
    {
        var json = JsonSerializer.Serialize(await client.GetFromJsonAsync<JsonElement>("/api/notifications"));
        return [.. new[] { "candidate_sent", "candidate_decided" }.Where(json.Contains)];
    }

    [Fact]
    public async Task A_candidate_changes_nothing_until_the_lead_picks_it()
    {
        await using var team = await TeamAsync();
        var part = await team.Admin.CreateNodeAsync(team.Project, "Shaft", "part");
        await Ok(team.Admin.PostAsync($"/api/items/{part}/release", null));
        await Ok(team.Jan.PostAsync($"/api/items/{part}/lock", null));
        await Ok(team.Jan.PostAsync($"/api/items/{part}/attachments", File("valid", "S.A.sldprt", "cad", "v1")));

        // Jan holds the item, and Ewa does not have to wait for it.
        Assert.Equal(HttpStatusCode.Forbidden, (await team.Ewa.PostAsync($"/api/items/{part}/attachments", File("x", "S.A.sldprt", "cad"))).StatusCode);
        var candidate = await SendAsync(team.Ewa, part, "ewa", "S.A.sldprt", new { mass = "1.5", material = "Candidate steel", comment = "Longer", baseVersion = "v1" });
        Assert.Equal("S.A.sldprt=valid", await CadAsync(team.Ewa, part));
        var item = await team.Ewa.GetFromJsonAsync<JsonElement>($"/api/items/{part}");
        Assert.DoesNotContain("Candidate steel", item.GetRawText());
        Assert.Equal(["candidate_sent"], await NotificationsAsync(team.Lead));
        Assert.Contains(part.ToString(), await team.Lead.GetStringAsync("/api/my-work/candidates"));
        Assert.DoesNotContain(part.ToString(), await team.Admin.GetStringAsync("/api/my-work/candidates"));

        var row = Assert.Single(await ListAsync(team.Lead, part));
        Assert.EndsWith(team.EwaName, row.GetProperty("createdBy").GetString());
        Assert.Equal("current", row.GetProperty("basedOn").GetString());
        Assert.Equal("ewa", await team.Jan.GetStringAsync($"/api/candidate-files/{row.GetProperty("files")[0].GetProperty("id").GetGuid()}/file"));

        // Nobody but the lead, not even an administrator while there is a lead; and the lead settles it with Jan first.
        foreach (var client in new[] { team.Ewa, team.Jan, team.Admin })
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"/api/candidates/{candidate}/accept", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await team.Lead.PostAsJsonAsync($"/api/candidates/{candidate}/accept", new { })).StatusCode);
        await Ok(team.Jan.PostAsync($"/api/items/{part}/release", null));
        await Ok(team.Lead.PostAsJsonAsync($"/api/candidates/{candidate}/accept", new { }));

        Assert.Equal("S.A.sldprt=ewa", await CadAsync(team.Ewa, part));
        var after = (await team.Ewa.GetFromJsonAsync<JsonElement>($"/api/items/{part}")).GetRawText();
        Assert.Contains("Candidate steel", after);
        Assert.Contains("1.5", after);
        Assert.Empty(await ListAsync(team.Lead, part));
        // The file it took the place of is an earlier version, though keeping them is off.
        var version = Assert.Single((await team.Ewa.GetFromJsonAsync<JsonElement>($"/api/items/{part}/file-versions")).EnumerateArray());
        Assert.Equal("valid", await team.Ewa.GetStringAsync($"/api/file-versions/{version.GetProperty("id").GetGuid()}/file"));
        Assert.Contains("candidate_accepted", await team.Ewa.GetStringAsync($"/api/items/{part}/history"));
        Assert.Equal(["candidate_decided"], await NotificationsAsync(team.Ewa));
        // Ewa's copy is the item's file now, Jan's is not.
        var copies = await Ok(team.Jan.PostAsJsonAsync("/api/items/cad-versions", new { components = new[] { new { itemId = part, contentVersion = "c1" }, new { itemId = part, contentVersion = "v1" } } }));
        Assert.Equal(["current", "older"], copies.EnumerateArray().Select(c => c.GetProperty("local").GetString()!));
    }

    [Fact]
    public async Task Picking_one_for_a_released_item_starts_a_revision_and_leaves_the_other_behind()
    {
        await using var team = await TeamAsync();
        var part = await team.Admin.CreateNodeAsync(team.Project, "Shaft", "part");
        await Ok(team.Admin.PostAsync($"/api/items/{part}/release", null));
        await Ok(team.Jan.PostAsync($"/api/items/{part}/attachments", File("valid", "S.A.sldprt", "cad", "v1")));
        foreach (var status in new[] { "sprawdzany", "wydany" })
        {
            await Ok(team.Lead.PatchAsJsonAsync($"/api/items/{part}/status", new { status }));
            if (status == "sprawdzany")
            {
                var early = await SendAsync(team.Ewa, part, "early", "S.A.sldprt", new { baseVersion = "v1" }, "e0");
                Assert.Equal(HttpStatusCode.BadRequest, (await team.Lead.PostAsJsonAsync($"/api/candidates/{early}/accept", new { })).StatusCode);
            }
        }
        // Ewa sends again from the copy her first candidate was made of: one candidate, based on the same file.
        var ewa = await SendAsync(team.Ewa, part, "ewa", "S.A.sldprt", new { baseVersion = "e0", comment = "Stronger" }, "e1");
        var jan = await SendAsync(team.Jan, part, "jan", "S.A.sldprt", new { baseVersion = "nobody-knows" }, "j1");
        Assert.Equal(["unknown", "current"], (await ListAsync(team.Lead, part)).Select(c => c.GetProperty("basedOn").GetString()!));

        Assert.Equal("B", (await Ok(team.Lead.PostAsJsonAsync($"/api/candidates/{ewa}/accept", new { }))).GetProperty("revisionLabel").GetString());
        Assert.Equal("S.A.sldprt=valid|S.B.sldprt=ewa", await CadAsync(team.Ewa, part));
        var item = await team.Ewa.GetFromJsonAsync<JsonElement>($"/api/items/{part}");
        Assert.Equal("w_pracy", item.GetProperty("status").GetString());
        Assert.Contains("Stronger", await team.Ewa.GetStringAsync($"/api/items/{part}/revisions"));

        // A third one, from the released file: the item's file has changed since.
        await SendAsync(team.Ewa, part, "late", "S.B.sldprt", new { baseVersion = "v1" }, "e2");
        Assert.Equal("older", (await ListAsync(team.Lead, part))[0].GetProperty("basedOn").GetString());
        // Jan may take his back, Ewa may not do it for him.
        Assert.Equal(HttpStatusCode.Forbidden, (await team.Ewa.DeleteAsync($"/api/candidates/{jan}")).StatusCode);
        await Ok(team.Jan.DeleteAsync($"/api/candidates/{jan}"));
        Assert.Single(await ListAsync(team.Lead, part));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_bom_comes_with_the_picked_candidate(bool removeMissing)
    {
        await using var team = await TeamAsync();
        var frame = await team.Admin.CreateNodeAsync(team.Project, "Frame", "assembly");
        await Ok(team.Admin.PostAsync($"/api/items/{frame}/release", null));
        var parts = new List<Guid>();
        foreach (var name in new[] { "Plate", "Glue", "Bolt" })
            parts.Add(await team.Admin.CreateNodeAsync(team.Project, name, "part"));
        foreach (var child in parts.Take(2))
            await Ok(team.Lead.PostAsJsonAsync($"/api/items/{frame}/children", new { childId = child, quantity = 1 }));

        object Line(Guid item, decimal quantity) => new { itemId = item, quantity };
        var id = (await Ok(team.Ewa.PostAsync($"/api/items/{frame}/candidates", null))).GetProperty("id").GetGuid();
        // Nothing is offered before the CAD file is there and the sending is finished.
        Assert.Equal(HttpStatusCode.BadRequest, (await team.Ewa.PostAsJsonAsync($"/api/candidates/{id}/submit", new { })).StatusCode);
        await Ok(team.Ewa.PostAsync($"/api/candidates/{id}/files", File("frame", "F.A.sldasm", "cad")));
        Assert.Equal(HttpStatusCode.Forbidden, (await team.Jan.PostAsync($"/api/candidates/{id}/files", File("x", "x.step", "step"))).StatusCode);
        Assert.Empty(await ListAsync(team.Lead, frame));
        foreach (var bad in new[] { new[] { Line(frame, 1) }, [Line(Guid.NewGuid(), 1)], [Line(parts[0], 0)], [Line(parts[0], 1), Line(parts[0], 2)] })
            Assert.Equal(HttpStatusCode.BadRequest, (await team.Ewa.PostAsJsonAsync($"/api/candidates/{id}/submit", new { bom = bad })).StatusCode);
        await Ok(team.Ewa.PostAsJsonAsync($"/api/candidates/{id}/submit", new { bom = new[] { Line(parts[0], 2), Line(parts[2], 8) } }));

        var bom = Assert.Single(await ListAsync(team.Lead, frame)).GetProperty("bom");
        Assert.Equal((1, 1, 1), (bom.GetProperty("added").GetArrayLength(), bom.GetProperty("changed").GetArrayLength(), bom.GetProperty("missing").GetArrayLength()));
        Assert.Equal(0, bom.GetProperty("unchanged").GetInt32());
        await Ok(team.Lead.PostAsJsonAsync($"/api/candidates/{id}/accept", new { removeMissing }));
        var rows = (await team.Lead.GetFromJsonAsync<JsonElement>($"/api/items/{frame}/children")).EnumerateArray()
            .ToDictionary(r => r.GetProperty("item").GetProperty("id").GetGuid(), r => r.GetProperty("quantity").GetDecimal());
        var expected = new Dictionary<Guid, decimal> { [parts[0]] = 2, [parts[2]] = 8 };
        if (!removeMissing)
            expected[parts[1]] = 1;
        Assert.Equal(expected.OrderBy(r => r.Key), rows.OrderBy(r => r.Key));
    }

    [Fact]
    public async Task Without_a_lead_an_administrator_decides_and_no_file_is_left_behind()
    {
        await using var team = await TeamAsync();
        await Ok(team.Admin.PutAsJsonAsync($"/api/projects/{team.Project}/lead-user", new { userId = (Guid?)null }));
        var part = await team.Admin.CreateNodeAsync(team.Project, "Shaft", "part");
        await Ok(team.Admin.PostAsync($"/api/items/{part}/release", null));
        await using var conn = new NpgsqlConnection(EasyPDMWebApplicationFactory.ConnectionString);
        await conn.OpenAsync();
        async Task<List<string>> PathsAsync()
        {
            await using var cmd = new NpgsqlCommand($"SELECT f.file_path FROM item_candidate_files f JOIN item_candidates c ON c.id = f.candidate_id WHERE c.item_id = '{part}';", conn);
            await using var reader = await cmd.ExecuteReaderAsync();
            var paths = new List<string>();
            while (await reader.ReadAsync())
                paths.Add(reader.GetString(0));
            return paths;
        }

        await SendAsync(team.Ewa, part, "first", "S.A.sldprt");
        var first = Assert.Single(await PathsAsync());
        var second = await SendAsync(team.Ewa, part, "second", "S.A.sldprt");
        Assert.False(System.IO.File.Exists(first));
        var path = Assert.Single(await PathsAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await team.Lead.DeleteAsync($"/api/candidates/{second}")).StatusCode);
        await Ok(team.Admin.DeleteAsync($"/api/candidates/{second}"));
        Assert.False(System.IO.File.Exists(path));
        Assert.Equal(["candidate_decided"], await NotificationsAsync(team.Ewa));

        await SendAsync(team.Ewa, part, "third", "S.A.sldprt");
        path = Assert.Single(await PathsAsync());
        await team.Admin.DeleteForGoodAsync(part);
        Assert.False(System.IO.File.Exists(path));
    }

    [Theory]
    [InlineData("S.A.sldprt", 1, 2, "S.B.sldprt")]
    [InlineData("S.sldprt", 1, 2, "S.sldprt")]
    [InlineData("S.A.sldprt", 1, 1, "S.A.sldprt")]
    public void The_file_is_named_after_the_revision_it_becomes(string name, int sentAt, int now, string expected) =>
        Assert.Equal(expected, CandidateEndpoints.NameFor(name, sentAt, now));
}
