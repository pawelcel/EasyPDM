using System.Net.Http.Json;
using Npgsql;

namespace EasyPDM.Api.Tests;

public partial class EveryEndpointAccessTests
{
    // Somebody who works in one project, naming things of another in their requests: a milestone of
    // B under the address of A, an item of B in the body. B stays as it was.
    [Fact]
    public async Task A_member_of_one_project_changes_nothing_in_another()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var mark = Guid.NewGuid().ToString("N")[..8];
        await using var conn = new NpgsqlConnection(EasyPDMWebApplicationFactory.ConnectionString);
        await conn.OpenAsync();
        async Task<string> One(string sql)
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            return (await cmd.ExecuteScalarAsync())?.ToString() ?? "";
        }
        async Task Ok(Task<HttpResponseMessage> task)
        {
            var r = await task;
            Assert.True(r.IsSuccessStatusCode, $"{r.RequestMessage!.RequestUri}: {(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}");
        }
        static MultipartFormDataContent File(string field, params (string, string)[] more)
        {
            var form = new MultipartFormDataContent { { new ByteArrayContent([1, 2, 3]), field, "x.txt" } };
            foreach (var (name, text) in more) form.Add(new StringContent(text), name);
            return form;
        }
        var member = await admin.CreateUserAsync("ma" + mark, "haslo1234");
        var other = await admin.CreateUserAsync("mb" + mark, "haslo1234");
        await Ok(admin.PatchAsJsonAsync("/api/settings/milestones", new { enabled = true }));

        async Task<(Guid Project, Guid Assembly, Guid Part, Dictionary<string, string> Ids)> MakeAsync(string name, Guid user)
        {
            var project = await admin.CreateProjectAsync($"{name} {mark}");
            var assembly = await admin.CreateNodeAsync(project, $"{name} assembly {mark}", "assembly");
            var part = await admin.CreateNodeAsync(project, $"{name} part {mark}", "part", assembly);
            await admin.GrantProjectAccessAsync(project, user);
            await Ok(admin.PostAsync($"/api/items/{part}/attachments", File("file")));
            await Ok(admin.PostAsync($"/api/projects/{project}/attachments", File("file")));
            await Ok(admin.PostAsJsonAsync($"/api/items/{part}/tags", new { name = "tag" }));
            await Ok(admin.PostAsJsonAsync($"/api/projects/{project}/milestones", new { name = "Stage" }));
            await Ok(admin.PostAsJsonAsync($"/api/projects/{project}/team", new { userId = user, role = "x" }));
            await Ok(admin.PutAsJsonAsync($"/api/projects/{project}/lead-user", new { userId = user }));
            await One($"INSERT INTO item_assignees (item_id, user_id) VALUES ('{assembly}', '{user}');");
            await One($"INSERT INTO item_progress (item_id, user_id, note, percent) VALUES ('{assembly}', '{user}', 'x', 10);");
            await Ok(admin.PostAsync($"/api/items/{part}/problems", File("files", ("description", "B problem"))));
            await One($"UPDATE items SET status = 'wydany' WHERE id = '{part}';");
            await Ok(admin.PostAsync($"/api/projects/{project}/items/{part}/client-verifications", File("files", ("result", "zweryfikowany"))));
            await One($"UPDATE items SET status = 'w_pracy' WHERE id = '{part}'; UPDATE items_all SET owner_id = NULL, owner_locked = false WHERE id IN ('{part}', '{assembly}');");
            return (project, assembly, part, new()
            {
                ["items"] = part.ToString(), ["projects"] = project.ToString(), ["users"] = user.ToString(), ["children"] = part.ToString(), ["assignees"] = user.ToString(),
                ["attachments"] = await One($"SELECT id FROM item_attachments WHERE item_id = '{part}'"),
                ["project-attachments"] = await One($"SELECT id FROM project_attachments WHERE project_id = '{project}'"),
                ["problems"] = await One($"SELECT id FROM item_problems WHERE item_id = '{part}'"),
                ["client-verifications"] = await One($"SELECT id FROM item_client_verifications WHERE project_id = '{project}' LIMIT 1"),
                ["milestones"] = await One($"SELECT id FROM milestones WHERE project_id = '{project}'"),
                ["team"] = await One($"SELECT id FROM project_team WHERE project_id = '{project}'"),
                ["progress"] = await One($"SELECT id FROM item_progress WHERE item_id = '{assembly}' LIMIT 1"),
                ["tags"] = "tag", ["properties"] = "material",
            });
        }
        var a = await MakeAsync("A", member);
        var b = await MakeAsync("B", other);

        async Task<string> StateAsync()
        {
            var parts = new List<string>();
            foreach (var (table, of) in new[]
            {
                ("projects", "t.id = @p"), ("project_users", "t.project_id = @p"), ("project_team", "t.project_id = @p"), ("project_milestones", "t.project_id = @p"),
                ("milestones", "t.project_id = @p"), ("project_attachments", "t.project_id = @p"), ("project_contacts", "t.project_id = @p"),
                ("items_all", "t.id IN (@a, @i) OR t.project_id = @p"), ("item_attachments", "t.item_id IN (@a, @i)"), ("item_tags", "t.item_id IN (@a, @i)"), ("item_assignees", "t.item_id IN (@a, @i)"),
                ("item_progress", "t.item_id IN (@a, @i)"), ("item_milestone_skips", "t.item_id IN (@a, @i)"), ("item_client_verifications", "t.item_id IN (@a, @i)"),
                ("item_relations", "t.parent_id IN (@a, @i)"), ("item_problems", "t.item_id IN (@a, @i) AND t.description = 'B problem'"),
            })
            {
                await using var cmd = new NpgsqlCommand($"SELECT COALESCE(string_agg(t::text, '|' ORDER BY t::text), '') FROM {table} t WHERE {of};", conn);
                cmd.Parameters.AddWithValue("p", b.Project);
                cmd.Parameters.AddWithValue("a", b.Assembly);
                cmd.Parameters.AddWithValue("i", b.Part);
                parts.Add(table + ": " + await cmd.ExecuteScalarAsync());
            }
            return string.Join("\n", parts);
        }

        using var inside = factory.CreateClient();
        await inside.LoginAsync("ma" + mark, "haslo1234");
        var wrong = new List<string>();
        var before = await StateAsync();
        var effective = 0;
        foreach (var round in new[] { "body", "address" })
            foreach (var address in Addresses(factory).Where(x => x.Method != "GET" && !x.Pattern.StartsWith("/api/auth/") && !x.Pattern.StartsWith("/api/clients")))
            {
                // A's own things as they were, so that each request has something to work on.
                await One($"UPDATE items_all SET status = 'w_pracy', deleted_at = NULL, project_id = '{a.Project}', owner_id = NULL, owner_locked = false WHERE id IN ('{a.Part}', '{a.Assembly}');");
                var first = true;
                string Value(string segment, string name)
                {
                    var from = round == "address" && !first ? b : a;
                    first = false;
                    if (from.Ids.TryGetValue(segment, out var id))
                        return segment == "items" && (name == "parentId" || address.Pattern.Contains("assignees") || address.Pattern.EndsWith("/progress") || address.Pattern.EndsWith("/skip")) ? from.Assembly.ToString() : id;
                    return name.Contains("icket") || segment is "nodes" or "saved-filters" or "macro-tokens" or "recycle-bin" or "notifications" ? Guid.NewGuid().ToString() : "1";
                }
                string result;
                try
                {
                    using var answer = await SendAsync(inside, address, Value, b.Project, b.Part, other);
                    result = $"{(int)answer.StatusCode} {await answer.Content.ReadAsStringAsync()}";
                    if (answer.IsSuccessStatusCode) effective++;
                    if ((int)answer.StatusCode >= 500) wrong.Add($"{round}: {address} -> {result}");
                }
                catch (Exception e) { wrong.Add($"{round}: {address} -> {e.GetBaseException().Message.Split('\n')[0]}"); continue; }
                var after = await StateAsync();
                if (after != before)
                {
                    var changed = before.Split('\n').Zip(after.Split('\n')).Where(x => x.First != x.Second).Select(x => x.Second[..Math.Min(400, x.Second.Length)]);
                    wrong.Add($"{round}: {address} changed B ({result[..Math.Min(80, result.Length)]}): {string.Join(" // ", changed)}");
                    before = after;
                }
            }
        Assert.True(effective > 20, $"only {effective} requests took effect");
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }
}
