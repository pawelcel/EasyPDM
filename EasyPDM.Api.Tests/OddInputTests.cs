using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace EasyPDM.Api.Tests;

// Every address of the server, with every field of its request in turn given a value nobody
// should send. Whatever the answer, it must be one: a refusal, not an error 500.
[Collection("EasyPDM database")]
public partial class OddInputTests
{
    [GeneratedRegex("([^/]+)/{([^}:]+)(:[a-z]+)?}")]
    private static partial Regex Parameter();

    // Too much for a test that others share a database with, or it takes the login away.
    private static readonly string[] LeftOut =
        ["/api/settings/restore", "/api/settings/storage/move", "/api/settings/storage/clear-database", "/api/auth/logout", "/api/settings/backup"];

    private static readonly string Long = new('x', 20_000);

    private static object?[] OddValues(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string)) return [null, "", "  ", "a\0b", Long, "\ud83d", "'; --", "2026-99-99"];
        if (type == typeof(int) || type == typeof(long)) return [null, -1, 0, int.MaxValue];
        if (type == typeof(decimal) || type == typeof(double)) return [null, -1, 0, 1e27, 0.0000000001];
        if (type == typeof(Guid)) return [null, Guid.Empty, Guid.NewGuid()];
        if (type == typeof(bool)) return [null];
        if (type == typeof(DateOnly)) return [null, "0001-01-01", "9999-12-31"];
        if (type == typeof(JsonElement)) return [null, "a\0b", new Dictionary<string, object?> { ["a\0b"] = "a\0b" }, new[] { 1 }, new Dictionary<string, object?> { ["cena"] = "a\0b", ["rodzaj"] = 5 }, new Dictionary<string, object?> { [Long] = Long }];
        return [null, Array.Empty<int>(), new object?[] { null }, new Dictionary<string, object?>(), new Dictionary<string, object?> { ["a\0b"] = "a\0b" }, new Dictionary<string, object?> { ["99999"] = "x" }];
    }

    [Fact]
    public async Task No_odd_value_ends_in_an_error_500()
    {
        // Some of the values are accepted -- settings, file types, languages. Other tests start afresh.
        try { await AskEverythingAsync(); }
        finally { await EasyPDMWebApplicationFactory.ResetDatabaseAsync(); }
    }

    private static async Task AskEverythingAsync()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        var mark = Guid.NewGuid().ToString("N")[..8];
        await using var conn = new NpgsqlConnection(EasyPDMWebApplicationFactory.ConnectionString);
        await conn.OpenAsync();
        async Task<string> One(string sql)
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            return (await cmd.ExecuteScalarAsync())?.ToString() ?? "";
        }
        async Task<string> New(string url, object body)
        {
            var r = await client.PostAsJsonAsync(url, body);
            Assert.True(r.IsSuccessStatusCode, $"{url}: {await r.Content.ReadAsStringAsync()}");
            var text = await r.Content.ReadAsStringAsync();
            return text != "" && JsonDocument.Parse(text).RootElement.TryGetProperty("id", out var id) ? id.ToString() : "";
        }
        var project = await client.CreateProjectAsync("Odd " + mark);
        var assembly = await client.CreateNodeAsync(project, "Odd assembly " + mark, "assembly");
        var part = await client.CreateNodeAsync(project, "Odd part " + mark, "part", assembly);
        var user = await client.CreateUserAsync("odd" + mark, "haslo1234");
        await client.GrantProjectAccessAsync(project, user);
        (await client.PatchAsJsonAsync("/api/settings/milestones", new { enabled = true })).EnsureSuccessStatusCode();
        var clientId = await New("/api/clients", new { name = "Odd " + mark });
        var maker = await New("/api/manufacturers", new { name = "Odd " + mark });
        var type = await New($"/api/manufacturers/{maker}/product-types", new { name = "Odd" });
        var ids = new Dictionary<string, string>
        {
            ["items"] = part.ToString(), ["projects"] = project.ToString(), ["users"] = user.ToString(), ["children"] = part.ToString(), ["assignees"] = user.ToString(),
            ["clients"] = clientId, ["name2"] = await New($"/api/clients/{clientId}/name2", new { name2 = "Odd" }),
            ["contacts"] = await New($"/api/clients/{clientId}/contacts", new { lastName = "Odd" }),
            ["nodes"] = await New($"/api/clients/{clientId}/nodes/folder", new { name = "Odd" }),
            ["manufacturers"] = maker, ["product-types"] = type, ["subtypes"] = await New($"/api/manufacturers/{maker}/product-types/{type}/subtypes", new { name = "Odd" }),
            ["materials"] = await New("/api/materials", new { name = "Odd " + mark }),
            ["processes"] = await New("/api/processes", new { name = "Odd " + mark, forParts = true, forAssemblies = true }),
            ["milestones"] = await New($"/api/projects/{project}/milestones", new { name = "Odd" }),
            ["team"] = await New($"/api/projects/{project}/team", new { userId = user, role = "x" }),
            ["project-languages"] = await One("SELECT id FROM project_languages ORDER BY id LIMIT 1"), ["document-labels"] = await One("SELECT id FROM project_languages ORDER BY id LIMIT 1"),
            ["tags"] = "odd", ["properties"] = "material", ["logs"] = "2026-01-01", ["item-number-prefixes"] = "Wykonywana", ["by-number"] = "1",
        };

        ids["milestones"] = await One($"SELECT id FROM milestones WHERE project_id = '{project}'");
        ids["team"] = await One($"SELECT id FROM project_team WHERE project_id = '{project}'");

        var password = await One("SELECT password_hash FROM users WHERE username = 'admin'");
        var failures = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var asked = 0;
        async Task Ask(string method, string url, string what, HttpContent? content, string pattern)
        {
            asked++;
            // As it was before the last answer that did take effect.
            await One($"UPDATE items_all SET status = 'w_pracy', deleted_at = NULL, project_id = '{project}', owner_locked = false, owner_id = NULL WHERE id IN ('{part}', '{assembly}');"
                + $"INSERT INTO item_relations (parent_id, child_id, quantity) SELECT '{assembly}', '{part}', 1 WHERE NOT EXISTS (SELECT 1 FROM item_relations WHERE parent_id = '{assembly}' AND child_id = '{part}');"
                + $"UPDATE users SET role = 'admin', password_hash = '{password}' WHERE username = 'admin';");
            using var request = new HttpRequestMessage(new HttpMethod(method), url) { Content = content };
            string? error = null;
            try
            {
                using var answer = await client.SendAsync(request);
                if ((int)answer.StatusCode is >= 500 and not 503)
                    error = $"{(int)answer.StatusCode}";
                if (answer.StatusCode == HttpStatusCode.Unauthorized)
                    await client.LoginAsync("admin", "admin");
            }
            catch (BadHttpRequestException) { }   // answered with 400 outside the test server
            catch (Exception e) { error = e.GetBaseException() is var b ? $"{b.GetType().Name}: {b.Message.Split('\n')[0]}" : ""; }
            if (error is not null)
                failures.TryAdd($"{method} {pattern} [{what}]", error);
        }

        foreach (var endpoint in factory.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
                     .OrderBy(e => e.RoutePattern.RawText, StringComparer.Ordinal))
        {
            var pattern = "/" + endpoint.RoutePattern.RawText!.TrimStart('/');
            var method = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods[0];
            if (method is null || !pattern.StartsWith("/api/") || LeftOut.Contains(pattern))
                continue;
            string Url(string? oddId = null)
            {
                var path = pattern;
                while (Parameter().Match(path) is { Success: true } m)
                {
                    var (segment, name) = (m.Groups[1].Value, m.Groups[2].Value);
                    var id = oddId is not null && m.Groups[3].Length == 0 ? oddId
                        : segment == "items" && (name == "parentId" || pattern.Contains("assignees") || pattern.EndsWith("/progress")) ? assembly.ToString()
                        : ids.TryGetValue(segment, out var known) ? known : m.Groups[3].Value is ":int" or ":long" ? "1" : Guid.NewGuid().ToString();
                    path = path[..m.Index] + segment + "/" + id + path[(m.Index + m.Length)..];
                }
                return path;
            }
            // Not "%00": the web server itself refuses that, and the test one throws.
            foreach (var odd in new[] { "%20", Long, "%F0%9F%98%80", ".." })
                if (Regex.IsMatch(pattern, "{[A-Za-z0-9]+}"))
                    await Ask(method, Url(odd), "id " + odd[..Math.Min(5, odd.Length)], method is "GET" or "DELETE" ? null : JsonContent.Create(new { }), pattern);

            var body = endpoint.Metadata.GetMetadata<IAcceptsMetadata>()?.RequestType;
            if (method == "GET")
            {
                var parameters = endpoint.Metadata.OfType<System.Reflection.MethodInfo>().FirstOrDefault()?.GetParameters() ?? [];
                foreach (var p in parameters.Where(p => !pattern.Contains("{" + p.Name) && (p.ParameterType == typeof(string) || p.ParameterType == typeof(string[]) || p.ParameterType == typeof(int?) || p.ParameterType == typeof(Guid?) || p.ParameterType == typeof(int))))
                    foreach (var odd in new[] { "", "a%00b", "-1", "0", "2147483647", "99999999999999999999", "%25_%5C", "'", Long[..3000] })
                        await Ask(method, $"{Url()}?{p.Name}={odd}", $"{p.Name}={odd[..Math.Min(8, odd.Length)]}", null, pattern);
                continue;
            }
            if (body is null || body == typeof(IFormFile) || method == "DELETE")
                continue;
            object? Usual(string name, Type t)
            {
                t = Nullable.GetUnderlyingType(t) ?? t;
                if (t == typeof(string)) return name switch
                {
                    "ItemType" => "part", "Status" => "sprawdzany", "Role" => "user", "Password" or "NewPassword" => "haslo1234", "CurrentPassword" => "admin",
                    "Kind" => "upload", "Code" => "pl", "FilePath" => "/etc/hostname", _ => "Odd " + Guid.NewGuid().ToString("N")[..6],
                };
                if (t == typeof(Guid)) return name.Contains("User") ? user : name.Contains("Project") ? project : name.Contains("Parent") ? assembly : name.Contains("Ticket") ? Guid.NewGuid() : part;
                if (t == typeof(int) || t == typeof(long) || t == typeof(decimal)) return 1;
                if (t == typeof(bool)) return true;
                if (t == typeof(DateOnly)) return "2027-01-01";
                if (t == typeof(JsonElement)) return new Dictionary<string, object?> { ["rodzaj"] = "Wykonywana" };
                if (t == typeof(List<Guid>)) return new[] { part };
                if (t == typeof(int[])) return new[] { 1 };
                return null;
            }
            foreach (var raw in new[] { "", "null", "[]", "{", "{}", "\"x\"" })
                await Ask(method, Url(), "body " + raw, new StringContent(raw, Encoding.UTF8, "application/json"), pattern);
            var fields = body.GetProperties().Where(p => p.GetIndexParameters().Length == 0 && p.CanWrite).ToList();
            foreach (var field in fields)
            {
                var odds = OddValues(field.PropertyType).ToList();
                // Lists of records: one entry, each of its fields odd in turn.
                var of = field.PropertyType.IsArray ? field.PropertyType.GetElementType() : field.PropertyType.IsGenericType ? field.PropertyType.GetGenericArguments()[0] : null;
                if (of is { IsClass: true } && of != typeof(string))
                    foreach (var inner in of.GetProperties().Where(p => p.CanWrite))
                        foreach (var odd in OddValues(inner.PropertyType))
                            odds.Add(new[] { of.GetProperties().Where(p => p.CanWrite).ToDictionary(p => p.Name, p => p == inner ? odd : Usual(p.Name, p.PropertyType)) });
                foreach (var odd in odds)
                {
                    var values = fields.ToDictionary(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name), p => p == field ? odd : Usual(p.Name, p.PropertyType));
                    string json;
                    try { json = JsonSerializer.Serialize(values, JsonSerializerOptions.Web); } catch (Exception) { continue; }
                    if (odd is "\ud83d") json = json.Replace("\\uFFFD", "\\ud83d");
                    var shown = JsonSerializer.Serialize(odd);
                    await Ask(method, Url(), $"{field.Name} = {(shown.Length > 60 ? shown[..60] + "..." : shown)}", new StringContent(json, Encoding.UTF8, "application/json"), pattern);
                }
            }
        }
        Assert.True(asked > 1000, $"{asked} requests");
        Assert.True(failures.Count == 0, $"{failures.Count} of {asked}\n" + string.Join("\n", failures.Select(f => $"{f.Key} -> {f.Value}")));
    }
}
