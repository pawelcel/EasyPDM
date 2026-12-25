using System.IO;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace EasyPDM.Api.Tests;

// Small actions of the app that no other test goes through.
[Collection("EasyPDM database")]
public class SeldomUsedTests
{
    [Fact]
    public async Task Somebody_taken_off_the_team_loses_their_assemblies_too()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var project = await admin.CreateProjectAsync($"Team {Guid.NewGuid()}");
        var frame = await admin.CreateNodeAsync(project, "Frame", "assembly");
        var name = "su" + Guid.NewGuid().ToString("N")[..8];
        var ewa = await admin.CreateUserAsync(name, "haslo123");
        await admin.GrantProjectAccessAsync(project, ewa);
        using var ewaClient = factory.CreateClient();
        await ewaClient.LoginAsync(name, "haslo123");
        // The lead hands out the work, so Ewa leads and assigns herself; then the lead is taken away.
        (await admin.PutAsJsonAsync($"/api/projects/{project}/lead-user", new { userId = ewa })).EnsureSuccessStatusCode();
        var team = $"/api/projects/{project}/team";
        (await admin.PostAsJsonAsync(team, new { userId = ewa, role = "Design" })).EnsureSuccessStatusCode();
        async Task<JsonElement[]> MembersAsync() =>
            (await admin.GetFromJsonAsync<JsonElement>(team)).GetProperty("members").EnumerateArray().ToArray();
        async Task<int> AssignedAsync() =>
            (await admin.GetFromJsonAsync<JsonElement>($"/api/items/{frame}/assignees")).GetProperty("assignees").GetArrayLength();
        var member = Assert.Single(await MembersAsync()).GetProperty("id").GetInt64();

        Assert.Equal(HttpStatusCode.Forbidden, (await ewaClient.PatchAsJsonAsync($"{team}/{member}", new { role = "Boss" })).StatusCode);
        (await admin.PatchAsJsonAsync($"{team}/{member}", new { role = "Welding" })).EnsureSuccessStatusCode();
        Assert.Equal("Welding", Assert.Single(await MembersAsync()).GetProperty("role").GetString());

        (await ewaClient.PostAsJsonAsync($"/api/items/{frame}/assignees", new { userId = ewa })).EnsureSuccessStatusCode();
        Assert.Equal(1, await AssignedAsync());
        (await ewaClient.DeleteAsync($"/api/items/{frame}/assignees/{ewa}")).EnsureSuccessStatusCode();
        Assert.Equal(0, await AssignedAsync());

        (await ewaClient.PostAsJsonAsync($"/api/items/{frame}/assignees", new { userId = ewa })).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync($"/api/projects/{project}/lead-user", new { userId = (Guid?)null })).EnsureSuccessStatusCode();
        Assert.Equal(1, await AssignedAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await ewaClient.DeleteAsync($"{team}/{member}")).StatusCode);
        (await admin.DeleteAsync($"{team}/{member}")).EnsureSuccessStatusCode();
        Assert.Empty(await MembersAsync());
        Assert.Equal(0, await AssignedAsync());
    }

    [Fact]
    public async Task The_answer_of_a_client_and_the_file_of_an_item_are_downloaded_and_deleted()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var project = await admin.CreateProjectAsync($"Files {Guid.NewGuid()}");

        using var upload = new MultipartFormDataContent { { new ByteArrayContent("offer"u8.ToArray()), "file", "offer.txt" } };
        var file = (await (await admin.PostAsync($"/api/projects/{project}/items", upload)).EnsureSuccessStatusCode()
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal("offer", await admin.GetStringAsync($"/api/items/{file}/file"));

        var part = await admin.CreateNodeAsync(project, "Shaft", "part");
        foreach (var status in new[] { "sprawdzany", "wydany" })
            (await admin.PatchAsJsonAsync($"/api/items/{part}/status", new { status })).EnsureSuccessStatusCode();
        var entries = $"/api/projects/{project}/items/{part}/client-verifications";
        using var answer = new MultipartFormDataContent
        {
            { new StringContent("Fits"), "comment" },
            { new ByteArrayContent(Encoding.UTF8.GetBytes("signed")), "files", "answer.txt" },
        };
        (await admin.PostAsync(entries, answer)).EnsureSuccessStatusCode();
        var entry = Assert.Single((await admin.GetFromJsonAsync<JsonElement>(entries)).EnumerateArray());
        var attachment = Assert.Single(entry.GetProperty("attachments").EnumerateArray()).GetProperty("id").GetGuid();
        Assert.Equal("signed", await admin.GetStringAsync($"/api/client-verification-attachments/{attachment}/download"));

        int Stored(string text = "signed") => Directory.EnumerateFiles(factory.StorageRoot, "*", SearchOption.AllDirectories).Count(f => File.ReadAllText(f) == text);
        Assert.Equal(1, Stored());
        (await admin.DeleteAsync($"/api/client-verifications/{entry.GetProperty("id").GetGuid()}")).EnsureSuccessStatusCode();
        Assert.Equal(0, (await admin.GetFromJsonAsync<JsonElement>(entries)).GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/client-verification-attachments/{attachment}/download")).StatusCode);
        Assert.Equal(0, Stored());
        Assert.Equal(1, Stored("offer"));
    }

    // Releasing an item ends its lock in the same moment.
    [Fact]
    public async Task Entries_of_one_moment_have_a_fixed_order_in_the_history()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var part = await admin.CreateNodeAsync(await admin.CreateProjectAsync($"History {Guid.NewGuid()}"), "Pin", "part");
        foreach (var status in new[] { "sprawdzany", "wydany" })
            (await admin.PatchAsJsonAsync($"/api/items/{part}/status", new { status })).EnsureSuccessStatusCode();
        var history = (await admin.GetFromJsonAsync<JsonElement>($"/api/items/{part}/history")).EnumerateArray().ToList();
        Assert.Equal(history[0].GetProperty("at").GetDateTime(), history[1].GetProperty("at").GetDateTime());
        Assert.Equal(["owner_released", "status", "status", "created"], history.Select(e => e.GetProperty("type").GetString()));
    }
}
