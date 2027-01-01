using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace EasyPDM.Api.Tests;

// Goes through every address the server has, as listed by the server itself, so one added later is
// covered without anybody remembering to.
[Collection("EasyPDM database")]
public partial class EveryEndpointAccessTests
{
    private sealed record Address(string Method, string Pattern)
    {
        public override string ToString() => $"{Method} {Pattern}";
    }

    private static List<Address> Addresses(EasyPDMWebApplicationFactory factory) =>
        factory.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .SelectMany(e => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods
                .Select(m => new Address(m, Constraint().Replace("/" + e.RoutePattern.RawText!.TrimStart('/'), "}"))) ?? [])
            .Where(a => a.Pattern.StartsWith("/api/")).Distinct()
            // What only reads goes first, deletions last: each must still find the data there.
            .OrderBy(a => a.Method switch { "GET" => 0, "DELETE" => 2, _ => 1 }).ThenBy(a => a.Pattern, StringComparer.Ordinal).ToList();

    [GeneratedRegex(":[a-z]+}")]
    private static partial Regex Constraint();

    [GeneratedRegex("([^/]+)/{([^}]+)}")]
    private static partial Regex Parameter();

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, Address address, Func<string, string, string> value, Guid project, Guid item, Guid user)
    {
        var path = address.Pattern;
        while (Parameter().Match(path) is { Success: true } m)
            path = path[..m.Index] + m.Groups[1].Value + "/" + value(m.Groups[1].Value, m.Groups[2].Value) + path[(m.Index + m.Length)..];
        var request = new HttpRequestMessage(new HttpMethod(address.Method), path);
        if (address.Method is "POST" or "PUT" or "PATCH")
        {
            if (TakesForm().IsMatch(address.Pattern))
            {
                var form = new MultipartFormDataContent();
                foreach (var (name, text) in new[] { ("description", "x"), ("result", "zweryfikowany"), ("comment", "x"), ("name", "Podrzutek"), ("itemType", "part"), ("status", "accepted") })
                    form.Add(new StringContent(text), name);
                form.Add(new ByteArrayContent([1, 2, 3]), address.Pattern.EndsWith("/problems") || address.Pattern.EndsWith("verifications") ? "files" : "file", "podrzutek.txt");
                request.Content = form;
            }
            else
                // Every field any of them takes: a refusal must be about access, not about a missing field.
                request.Content = JsonContent.Create(new Dictionary<string, object?>
                {
                    ["name"] = "Podrzutek", ["itemType"] = "part", ["status"] = address.Pattern.Contains("problems") ? "to_fix" : address.Pattern.Contains("review") ? "accepted" : "sprawdzany",
                    ["comment"] = "x", ["note"] = "x", ["percent"] = 50, ["userId"] = user, ["isLead"] = true, ["role"] = address.Pattern.EndsWith("/register") ? "cad" : "x", ["enabled"] = false,
                    ["childId"] = item, ["quantity"] = 2, ["position"] = 1, ["itemIds"] = new[] { item }, ["childIds"] = new[] { item }, ["itemId"] = item,
                    ["projectId"] = address.Pattern.EndsWith("/project") ? null : project, ["showInTree"] = false, ["skipped"] = true, ["closed"] = true,
                    ["changes"] = new[] { new { languageId = 2, name = "x", from = (string?)null } }, ["material"] = "x",
                    ["mainLanguageId"] = 1, ["languageIds"] = new[] { 1 }, ["contactId"] = 1, ["ids"] = new[] { 1 }, ["dueDate"] = "2027-01-01", ["filePath"] = "/etc/hostname",
                });
        }
        return await client.SendAsync(request);
    }

    [GeneratedRegex("attachments$|candidates/{id}/files$|/problems$|client-verifications$|nodes/file$|/items$|company/logo$|settings/restore$")]
    private static partial Regex TakesForm();

    // The ways in. Everything else asks who is there.
    private static readonly HashSet<string> WithoutLogin =
    [
        "GET /api/auth/browser-login", "POST /api/auth/device/start", "POST /api/auth/device/token",
        "POST /api/auth/login", "POST /api/auth/macro-login",
    ];

    // What any user may do, whatever projects they were given: read the whole database (items
    // outside their projects included), keep the catalogs and clients (unless Settings leaves those to
    // administrators), report a problem, and mind what is their own. An address added to the
    // server and not refused to an outsider fails the test below until it is entered here.
    private static readonly HashSet<string> ForEveryUser =
    [
        "GET /api/attachments/{id}/file",
        "POST /api/auth/browser-bridge-ticket", "GET /api/auth/device/{userCode}", "POST /api/auth/device/{userCode}/approve",
        "POST /api/auth/device/{userCode}/deny", "GET /api/auth/me", "PATCH /api/auth/password",
        "DELETE /api/cad-requests", "GET /api/cad-requests", "PUT /api/cad-requests", "POST /api/cad-requests/take", "GET /api/cad-requests/taken",
        "GET /api/clients/{id}/history", "GET /api/manufacturers/history", "GET /api/manufacturers/{id}/history",
        "GET /api/materials/history", "GET /api/materials/{id}/history", "GET /api/processes/history", "GET /api/processes/{id}/history",
        "GET /api/clients", "POST /api/clients", "DELETE /api/clients/{id}", "GET /api/clients/{id}", "PATCH /api/clients/{id}",
        "POST /api/clients/{id}/contacts", "DELETE /api/clients/{id}/contacts/{contactId}", "PATCH /api/clients/{id}/contacts/{contactId}",
        "POST /api/clients/{id}/name2", "DELETE /api/clients/{id}/name2/{name2Id}", "GET /api/clients/{id}/name2/{name2Id}",
        "PATCH /api/clients/{id}/name2/{name2Id}", "POST /api/clients/{id}/name2/{name2Id}/contacts",
        "DELETE /api/clients/{id}/name2/{name2Id}/contacts/{contactId}", "PATCH /api/clients/{id}/name2/{name2Id}/contacts/{contactId}",
        "GET /api/clients/{id}/name2/{name2Id}/nodes", "POST /api/clients/{id}/name2/{name2Id}/nodes/file",
        "POST /api/clients/{id}/name2/{name2Id}/nodes/folder", "GET /api/clients/{id}/name2/{name2Id}/nodes/search",
        "DELETE /api/clients/{id}/name2/{name2Id}/nodes/{nodeId}", "PATCH /api/clients/{id}/name2/{name2Id}/nodes/{nodeId}",
        "GET /api/clients/{id}/name2/{name2Id}/nodes/{nodeId}/file", "GET /api/clients/{id}/nodes", "POST /api/clients/{id}/nodes/file",
        "POST /api/clients/{id}/nodes/folder", "GET /api/clients/{id}/nodes/search", "DELETE /api/clients/{id}/nodes/{nodeId}",
        "PATCH /api/clients/{id}/nodes/{nodeId}", "GET /api/clients/{id}/nodes/{nodeId}/file",
        "GET /api/config",
        "GET /api/create-tickets/{ticket}",
        "GET /api/candidate-files/{id}/file", "GET /api/items/{itemId}/candidates", "GET /api/items/{id}/drawing-links", "GET /api/my-work/candidates",
        "GET /api/file-versions/{id}/file", "GET /api/items/{id}/file-versions",
        "GET /api/document-labels/{languageId}",
        "GET /api/drawing-tickets/{ticket}",
        "GET /api/item-names",
        "GET /api/items", "GET /api/items/by-number/{itemNumber}", "GET /api/items/by-label/{label}", "POST /api/items/cad-versions", "GET /api/items/{id}", "GET /api/items/{id}/bom",
        "GET /api/items/{id}/bom/aggregated-csv", "GET /api/items/{id}/bom/cost", "GET /api/items/{id}/bom/csv", "GET /api/items/same-order-number", "GET /api/items/{id}/children", "GET /api/items/{id}/documentation",
        "GET /api/items/{id}/documentation/extensions", "GET /api/items/{id}/documentation/unreleased", "GET /api/items/{id}/file", "GET /api/items/{id}/history", "GET /api/items/{id}/revisions",
        "GET /api/items/{id}/status-precheck", "GET /api/items/{id}/title-block", "GET /api/items/{id}/used-in", "GET /api/items/{itemId}/attachments",
        "GET /api/items/{itemId}/problems", "POST /api/items/{itemId}/problems",
        "GET /api/macro-tokens", "DELETE /api/macro-tokens/{id}",
        "GET /api/manufacturers", "POST /api/manufacturers", "DELETE /api/manufacturers/{id}", "GET /api/manufacturers/{id}",
        "PATCH /api/manufacturers/{id}", "POST /api/manufacturers/{id}/contacts", "DELETE /api/manufacturers/{id}/contacts/{contactId}",
        "PATCH /api/manufacturers/{id}/contacts/{contactId}", "POST /api/manufacturers/{id}/product-types",
        "DELETE /api/manufacturers/{id}/product-types/{typeId}", "PATCH /api/manufacturers/{id}/product-types/{typeId}",
        "POST /api/manufacturers/{id}/product-types/{typeId}/subtypes", "DELETE /api/manufacturers/{id}/product-types/{typeId}/subtypes/{subtypeId}",
        "PATCH /api/manufacturers/{id}/product-types/{typeId}/subtypes/{subtypeId}",
        "GET /api/materials", "POST /api/materials", "DELETE /api/materials/{id}", "PATCH /api/materials/{id}",
        "GET /api/my-work", "GET /api/my-work/problems",
        "POST /api/nodes",
        "GET /api/notification-preferences", "PATCH /api/notification-preferences",
        "DELETE /api/notifications", "GET /api/notifications", "POST /api/notifications/read-all", "DELETE /api/notifications/{id}",
        "POST /api/notifications/{id}/read",
        "GET /api/problem-attachments/{id}/download",
        "GET /api/problems/open-counts",
        "GET /api/processes", "POST /api/processes", "DELETE /api/processes/{id}", "PATCH /api/processes/{id}", "PUT /api/processes/{id}/texts",
        "DELETE /api/progress", "GET /api/progress", "PATCH /api/progress", "PUT /api/progress", "POST /api/progress/cancel",
        "GET /api/progress/cancelled", "POST /api/progress/finish", "DELETE /api/progress/{id}",
        "GET /api/project-languages",
        "GET /api/projects", "GET /api/projects/{projectId}/relations",
        "GET /api/saved-filters", "POST /api/saved-filters", "DELETE /api/saved-filters/{id}",
        "GET /api/settings/bom", "GET /api/settings/catalog-policy", "GET /api/settings/company", "GET /api/settings/company/logo",
        "GET /api/settings/milestones", "GET /api/settings/progress-policy", "GET /api/settings/release-policy",
        "GET /api/tags",
    ];

    // A project with something of every kind in it, seen by somebody who was not given it.
    [Fact]
    public async Task Nothing_answers_without_a_login_and_nobody_changes_a_project_they_were_not_given()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var mark = Guid.NewGuid().ToString("N")[..8];
        async Task Ok(Task<HttpResponseMessage> task)
        {
            var r = await task;
            Assert.True(r.IsSuccessStatusCode, $"{r.RequestMessage!.RequestUri}: {(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}");
        }
        static MultipartFormDataContent File(string field, params (string, string)[] more)
        {
            var form = new MultipartFormDataContent { { new ByteArrayContent([1, 2, 3]), field, "tajne.txt" } };
            foreach (var (name, text) in more) form.Add(new StringContent(text), name);
            return form;
        }

        var project = await admin.CreateProjectAsync("Tajny " + mark);
        var assembly = await admin.CreateNodeAsync(project, "Tajne złożenie " + mark, "assembly");
        var part = await admin.CreateNodeAsync(project, "Tajna część " + mark, "part", assembly);
        var member = await admin.CreateUserAsync("czlonek" + mark, "haslo1234");
        await admin.GrantProjectAccessAsync(project, member);
        await admin.CreateUserAsync("obcy" + mark, "haslo1234");
        await Ok(admin.PostAsync($"/api/items/{part}/attachments", File("file")));
        await Ok(admin.PostAsync($"/api/projects/{project}/attachments", File("file")));
        await Ok(admin.PostAsJsonAsync($"/api/items/{part}/tags", new { name = "tag" }));
        await Ok(admin.PatchAsJsonAsync("/api/settings/milestones", new { enabled = true }));
        await Ok(admin.PostAsJsonAsync($"/api/projects/{project}/milestones", new { name = "Etap" }));
        await Ok(admin.PostAsJsonAsync($"/api/projects/{project}/team", new { userId = member, role = "x" }));
        await Ok(admin.PutAsJsonAsync($"/api/projects/{project}/lead-user", new { userId = member }));
        using (var lead = factory.CreateClient())
        {
            await lead.LoginAsync("czlonek" + mark, "haslo1234");
            await Ok(lead.PostAsJsonAsync($"/api/items/{assembly}/assignees", new { userId = member }));
        }
        await Ok(admin.PostAsync($"/api/items/{assembly}/release", null));
        await Ok(admin.PostAsync($"/api/items/{part}/release", null));

        await using var conn = new NpgsqlConnection(EasyPDMWebApplicationFactory.ConnectionString);
        await conn.OpenAsync();
        async Task<string> One(string sql)
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            return (await cmd.ExecuteScalarAsync())?.ToString() ?? "";
        }
        // Entries that need a status or a person of their own to be made through the API.
        await One($"INSERT INTO item_progress (item_id, user_id, note, percent) VALUES ('{assembly}', '{member}', 'x', 10);");
        await Ok(admin.PostAsync($"/api/items/{part}/problems", File("files", ("description", "Tajny problem"))));
        await One($"UPDATE items SET status = 'wydany' WHERE id = '{part}';");
        await Ok(admin.PostAsync($"/api/projects/{project}/items/{part}/client-verifications", File("files", ("result", "zweryfikowany"))));
        await One($"UPDATE items SET status = 'w_pracy' WHERE id = '{part}';");

        await One($"INSERT INTO item_file_versions (item_id, preview_role, file_name, file_path, revision_number) VALUES ('{part}', 'cad', 'x.sldprt', '/nowhere/{part}', 1);");

        var candidate = (await (await admin.PostAsync($"/api/items/{part}/candidates", null)).Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("id").GetGuid();
        await Ok(admin.PostAsync($"/api/candidates/{candidate}/files", File("file", ("role", "cad"))));
        await Ok(admin.PostAsJsonAsync($"/api/candidates/{candidate}/submit", new { }));

        var ids = new Dictionary<string, string>
        {
            ["items"] = part.ToString(), ["projects"] = project.ToString(), ["users"] = member.ToString(), ["children"] = part.ToString(), ["shown-items"] = part.ToString(), ["assignees"] = member.ToString(),
            ["attachments"] = await One($"SELECT id FROM item_attachments WHERE item_id = '{part}'"),
            ["candidates"] = candidate.ToString(), ["candidate-files"] = await One($"SELECT id FROM item_candidate_files WHERE candidate_id = '{candidate}'"),
            ["file-versions"] = await One($"SELECT id FROM item_file_versions WHERE item_id = '{part}'"),
            ["project-attachments"] = await One($"SELECT id FROM project_attachments WHERE project_id = '{project}'"),
            ["problems"] = await One($"SELECT id FROM item_problems WHERE item_id = '{part}'"),
            ["problem-attachments"] = await One("SELECT id FROM item_problem_attachments LIMIT 1"),
            ["client-verifications"] = await One($"SELECT id FROM item_client_verifications WHERE project_id = '{project}' LIMIT 1"),
            ["client-verification-attachments"] = await One("SELECT id FROM item_client_verification_attachments LIMIT 1"),
            ["milestones"] = await One($"SELECT id FROM milestones WHERE project_id = '{project}'"),
            ["team"] = await One($"SELECT id FROM project_team WHERE project_id = '{project}'"),
            ["progress"] = await One($"SELECT id FROM item_progress WHERE item_id = '{assembly}' LIMIT 1"),
            ["tags"] = "tag", ["properties"] = "material",
        };
        using var outsider = factory.CreateClient();
        await outsider.LoginAsync("obcy" + mark, "haslo1234");
        using var nobody = factory.CreateClient();

        // Everything the database holds about the project, in one line of text.
        async Task<string> ProjectAsync()
        {
            var parts = new List<string>();
            foreach (var (table, of) in new[]
            {
                ("projects", "t.id = @p"), ("project_users", "t.project_id = @p"), ("project_team", "t.project_id = @p"), ("project_milestones", "t.project_id = @p"),
                ("milestones", "t.project_id = @p"), ("project_attachments", "t.project_id = @p"), ("project_contacts", "t.project_id = @p"),
                ("items_all", "t.project_id = @p"), ("item_attachments", "t.item_id IN (@a, @i)"), ("item_file_versions", "t.item_id IN (@a, @i)"), ("item_tags", "t.item_id IN (@a, @i)"), ("item_assignees", "t.item_id IN (@a, @i)"),
                ("item_progress", "t.item_id IN (@a, @i)"), ("item_milestone_skips", "t.item_id IN (@a, @i)"), ("item_client_verifications", "t.item_id IN (@a, @i)"),
                ("item_relations", "t.parent_id IN (@a, @i) OR t.child_id IN (@a, @i)"), ("item_problems", "t.item_id IN (@a, @i) AND t.description LIKE 'Tajny%'"),
            })
            {
                await using var cmd = new NpgsqlCommand($"SELECT COALESCE(string_agg(t::text, '|' ORDER BY t::text), '') FROM {table} t WHERE {of};", conn);
                cmd.Parameters.AddWithValue("p", project);
                cmd.Parameters.AddWithValue("a", assembly);
                cmd.Parameters.AddWithValue("i", part);
                parts.Add(table + ": " + await cmd.ExecuteScalarAsync());
            }
            return string.Join("\n", parts);
        }

        var before = await ProjectAsync();
        var wrong = new List<string>();
        var addresses = Addresses(factory);
        Assert.True(addresses.Count > 200, $"{addresses.Count} addresses");
        foreach (var address in addresses)
        {
            string Value(string segment, string name)
            {
                if (ids.TryGetValue(segment, out var id))
                    return segment == "items" && (name == "parentId" || address.Pattern.Contains("assignees") || address.Pattern.EndsWith("/progress") || address.Pattern.EndsWith("/skip")) ? assembly.ToString() : id;
                return segment == "logs" ? "2026-01-01" : name.Contains("icket") || segment is "nodes" or "saved-filters" or "macro-tokens" or "recycle-bin" or "notifications" ? Guid.NewGuid().ToString() : "1";
            }
            var anonymous = await SendAsync(nobody, address, Value, project, part, member);
            if (WithoutLogin.Contains(address.ToString()))
                continue;
            if (anonymous.StatusCode != HttpStatusCode.Unauthorized)
                wrong.Add($"{address} answers {(int)anonymous.StatusCode} without a login");
            // It would end the session the rest is asked with.
            if (address.Pattern == "/api/auth/logout")
                continue;
            var answer = await SendAsync(outsider, address, Value, project, part, member);
            Assert.NotEqual(HttpStatusCode.Unauthorized, answer.StatusCode);
            if ((int)answer.StatusCode >= 500 || answer.StatusCode != HttpStatusCode.Forbidden && !ForEveryUser.Contains(address.ToString()))
                wrong.Add($"{address} answers {(int)answer.StatusCode} to an outsider: {await answer.Content.ReadAsStringAsync()}");
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        // Made without a project, but put into an assembly of this one.
        var smuggled = await outsider.PostAsJsonAsync("/api/nodes", new { name = "Podrzutek", itemType = "part", parentId = assembly });
        Assert.Equal(HttpStatusCode.Forbidden, smuggled.StatusCode);
        Assert.Equal(before, await ProjectAsync());
    }
}
