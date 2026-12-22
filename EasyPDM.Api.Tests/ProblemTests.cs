using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace EasyPDM.Api.Tests;

// "Report a problem" on a Part or Assembly: who may report, decide and withdraw, who is told, and
// what an unresolved problem does (a mark and a warning) and does not do (block a release).
[Collection("EasyPDM database")]
public class ProblemTests
{
    private static async Task<HttpResponseMessage> ReportAsync(HttpClient client, Guid itemId, string description, string? file = null)
    {
        var form = new MultipartFormDataContent { { new StringContent(description), "description" } };
        if (file is not null)
            form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(file)), "files", "photo.txt");
        return await client.PostAsync($"/api/items/{itemId}/problems", form);
    }

    private static async Task<Guid> ReportedAsync(HttpClient client, Guid itemId, string description, string? file = null)
    {
        var response = await ReportAsync(client, itemId, description, file);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> DecideAsync(HttpClient client, Guid id, string status, string? comment = null) =>
        client.PatchAsJsonAsync($"/api/problems/{id}", new { status, comment });

    private static async Task<List<JsonElement>> ListAsync(HttpClient client, string url) =>
        (await client.GetFromJsonAsync<JsonElement>(url)).EnumerateArray().ToList();

    private static async Task<List<JsonElement>> NotificationsAsync(HttpClient client, string type) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/notifications")).GetProperty("items").EnumerateArray()
            .Where(n => n.GetProperty("type").GetString() == type).ToList();

    private static async Task<int> OpenCountAsync(HttpClient client, Guid itemId) =>
        (await ListAsync(client, "/api/problems/open-counts"))
            .Where(c => c.GetProperty("itemId").GetGuid() == itemId).Sum(c => c.GetProperty("count").GetInt32());

    private static async Task<HttpClient> UserAsync(EasyPDMWebApplicationFactory factory, HttpClient admin, string name)
    {
        var username = $"{name}-{Guid.NewGuid():N}"[..20];
        await admin.CreateUserAsync(username, "haslo1234");
        var client = factory.CreateClient();
        await client.LoginAsync(username, "haslo1234");
        return client;
    }

    private static async Task SetStatusAsync(HttpClient client, Guid itemId, params string[] statuses)
    {
        foreach (var status in statuses)
            (await client.PatchAsJsonAsync($"/api/items/{itemId}/status", new { status })).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task A_problem_goes_from_the_report_to_the_fix()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        using var reporter = await UserAsync(factory, admin, "reporter");
        var projectId = await admin.CreateProjectAsync($"Problems {Guid.NewGuid()}");
        var itemId = await admin.CreateNodeAsync(projectId, "Uchwyt", "part");
        await SetStatusAsync(admin, itemId, "sprawdzany", "wydany");

        // Someone outside the project reports it on a released part, with a photo.
        var id = await ReportedAsync(reporter, itemId, "The hole is 2 mm too low", "photo");
        Assert.Equal(1, await OpenCountAsync(reporter, itemId));
        Assert.Contains(await NotificationsAsync(admin, "problem_reported"), n => n.GetProperty("itemId").GetGuid() == itemId);
        Assert.Contains(await ListAsync(admin, "/api/my-work/problems"), p => p.GetProperty("id").GetGuid() == id);
        Assert.Empty(await ListAsync(reporter, "/api/my-work/problems"));

        var seen = Assert.Single(await ListAsync(reporter, $"/api/items/{itemId}/problems"));
        Assert.Equal("open", seen.GetProperty("status").GetString());
        Assert.Equal(1, seen.GetProperty("revisionNumber").GetInt32());
        Assert.False(seen.GetProperty("canDecide").GetBoolean());
        Assert.True(seen.GetProperty("canWithdraw").GetBoolean());
        var attachment = seen.GetProperty("attachments").EnumerateArray().Single().GetProperty("id").GetGuid();
        var download = await reporter.GetAsync($"/api/problem-attachments/{attachment}/download");
        Assert.Equal("photo", await download.Content.ReadAsStringAsync());
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);

        // Accepted, fixed in revision B: the item's own status is never touched by a decision.
        (await DecideAsync(admin, id, "to_fix")).EnsureSuccessStatusCode();
        Assert.Equal(1, await OpenCountAsync(reporter, itemId));
        Assert.Equal("wydany", (await admin.GetFromJsonAsync<JsonElement>($"/api/items/{itemId}")).GetProperty("status").GetString());
        await SetStatusAsync(admin, itemId, "w_pracy");
        (await DecideAsync(admin, id, "fixed")).EnsureSuccessStatusCode();

        Assert.Equal(0, await OpenCountAsync(reporter, itemId));
        var done = Assert.Single(await ListAsync(admin, $"/api/items/{itemId}/problems"));
        Assert.Equal("fixed", done.GetProperty("status").GetString());
        Assert.Equal(1, done.GetProperty("revisionNumber").GetInt32());
        Assert.Equal(2, done.GetProperty("fixedRevisionNumber").GetInt32());
        Assert.False(done.GetProperty("canDecide").GetBoolean());
        Assert.Equal(["fixed", "to_fix"], (await NotificationsAsync(reporter, "problem_decided"))
            .Select(n => n.GetProperty("data").GetProperty("status").GetString()!).Order());
        Assert.Equal(HttpStatusCode.Conflict, (await DecideAsync(admin, id, "rejected", "too late")).StatusCode);
    }

    [Fact]
    public async Task Only_the_holder_the_author_or_an_administrator_decides_and_only_the_reporter_withdraws()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        using var author = await UserAsync(factory, admin, "author");
        using var reporter = await UserAsync(factory, admin, "reporter");
        var authorId = (await author.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("id").GetGuid();
        var projectId = await admin.CreateProjectAsync($"Problems {Guid.NewGuid()}");
        await admin.GrantProjectAccessAsync(projectId, authorId);
        var itemId = await author.CreateNodeAsync(projectId, "Plyta", "part");

        var first = await ReportedAsync(reporter, itemId, "Wrong thickness");
        Assert.Equal(HttpStatusCode.Forbidden, (await DecideAsync(reporter, first, "to_fix")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await DecideAsync(author, first, "withdrawn")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await DecideAsync(admin, first, "withdrawn")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await DecideAsync(author, first, "rejected", " ")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await DecideAsync(author, first, "open")).StatusCode);
        (await DecideAsync(author, first, "rejected", "The client asked for it")).EnsureSuccessStatusCode();

        var second = await ReportedAsync(reporter, itemId, "Sharp edge");
        (await DecideAsync(reporter, second, "withdrawn")).EnsureSuccessStatusCode();
        var third = await ReportedAsync(reporter, itemId, "Missing chamfer");
        (await DecideAsync(admin, third, "fixed")).EnsureSuccessStatusCode();

        var problems = await ListAsync(reporter, $"/api/items/{itemId}/problems");
        Assert.Equal(["fixed", "withdrawn", "rejected"], problems.Select(p => p.GetProperty("status").GetString()!));
        Assert.Equal("The client asked for it", problems[2].GetProperty("decisionComment").GetString());
        // Withdrawing is the reporter's own doing: nobody is told of a decision.
        Assert.Equal(2, (await NotificationsAsync(reporter, "problem_decided")).Count);
    }

    [Fact]
    public async Task A_decision_comment_is_never_shown_under_someone_elses_name()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        using var reporter = await UserAsync(factory, admin, "reporter");
        var projectId = await admin.CreateProjectAsync($"Problems {Guid.NewGuid()}");
        var itemId = await admin.CreateNodeAsync(projectId, "Wspornik", "part");
        async Task<JsonElement> ProblemAsync(Guid id) =>
            (await ListAsync(admin, $"/api/items/{itemId}/problems")).Single(p => p.GetProperty("id").GetGuid() == id);

        // Accepted with a comment, then withdrawn by the reporter without one: the comment was the
        // administrator's, and it is not left standing as the reporter's.
        var first = await ReportedAsync(reporter, itemId, "Wrong diameter");
        (await DecideAsync(admin, first, "to_fix", "Change the diameter")).EnsureSuccessStatusCode();
        (await DecideAsync(reporter, first, "withdrawn")).EnsureSuccessStatusCode();
        var withdrawn = await ProblemAsync(first);
        Assert.Equal(JsonValueKind.Null, withdrawn.GetProperty("decisionComment").ValueKind);

        // The same person deciding again without a comment keeps their own.
        var second = await ReportedAsync(reporter, itemId, "Missing chamfer");
        (await DecideAsync(admin, second, "to_fix", "Add 1x45")).EnsureSuccessStatusCode();
        (await DecideAsync(admin, second, "fixed")).EnsureSuccessStatusCode();
        Assert.Equal("Add 1x45", (await ProblemAsync(second)).GetProperty("decisionComment").GetString());
    }

    [Fact]
    public async Task A_report_needs_a_description_and_a_part_or_assembly()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var projectId = await admin.CreateProjectAsync($"Problems {Guid.NewGuid()}");
        var partId = await admin.CreateNodeAsync(projectId, "Czesc", "part");
        var folderId = await admin.CreateNodeAsync(projectId, "Folder", "folder");

        Assert.Equal(HttpStatusCode.BadRequest, (await ReportAsync(admin, partId, "  ")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ReportAsync(admin, partId, new string('x', 4001))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ReportAsync(admin, folderId, "Wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ReportAsync(admin, Guid.NewGuid(), "Wrong")).StatusCode);
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await ReportAsync(anonymous, partId, "Wrong")).StatusCode);
    }

    [Fact]
    public async Task An_unresolved_problem_does_not_block_a_release()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var projectId = await admin.CreateProjectAsync($"Problems {Guid.NewGuid()}");
        var itemId = await admin.CreateNodeAsync(projectId, "Czesc", "part");
        await ReportedAsync(admin, itemId, "A scratch");
        await SetStatusAsync(admin, itemId, "sprawdzany", "wydany");
        Assert.Equal(1, await OpenCountAsync(admin, itemId));
    }

    [Fact]
    public async Task The_files_of_a_problem_go_with_the_item_and_a_binned_item_hides_its_problems()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var storage = factory.StorageRoot;
        var projectId = await admin.CreateProjectAsync($"Problems {Guid.NewGuid()}");
        var itemId = await admin.CreateNodeAsync(projectId, "Czesc", "part");
        var id = await ReportedAsync(admin, itemId, "See the photo", "photo");
        var dir = Path.Combine(storage, "problems", id.ToString());
        Assert.Single(Directory.GetFiles(dir));
        Assert.Contains("item_problem_attachments", StoragePaths.FileTables);

        (await admin.DeleteAsync($"/api/items/{itemId}")).EnsureSuccessStatusCode();
        Assert.Equal(0, await OpenCountAsync(admin, itemId));
        Assert.DoesNotContain(await ListAsync(admin, "/api/my-work/problems"), p => p.GetProperty("id").GetGuid() == id);

        await admin.DeleteAsync($"/api/recycle-bin/{await admin.RecycleBinEntryAsync(itemId)}");
        Assert.Empty(Directory.GetFiles(dir));
    }
}
