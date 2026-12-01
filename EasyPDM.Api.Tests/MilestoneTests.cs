using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace EasyPDM.Api.Tests;

// Milestones (Settings -> Milestones, My work): the company's list with names per documentation
// language, and how they shape an assembly's progress -- per milestone, the overall mean over the
// milestones that apply, the current one, "not applicable", and done.
[Collection("EasyPDM database")]
public class MilestoneTests
{
    static string? NameIn(JsonElement milestone, int languageId) =>
        milestone.GetProperty("texts").EnumerateArray().Where(t => t.GetProperty("languageId").GetInt32() == languageId)
            .Select(t => t.GetProperty("name").GetString()).FirstOrDefault();

    static async Task<(int En, int Pl)> LanguagesAsync(HttpClient client)
    {
        var list = (await client.GetFromJsonAsync<JsonElement>("/api/project-languages")).EnumerateArray().ToList();
        int Id(string code) => list.Single(l => l.GetProperty("code").GetString() == code).GetProperty("id").GetInt32();
        return (Id("EN"), Id("PL"));
    }

    static async Task<List<JsonElement>> MilestonesAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/settings/milestones")).GetProperty("milestones").EnumerateArray().ToList();

    [Fact]
    public async Task The_list_starts_with_four_translated_milestones_and_only_an_administrator_changes_it()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var (en, pl) = await LanguagesAsync(admin);   // English is the default documentation language here
        var before = await MilestonesAsync(admin);
        Assert.True(before.Count >= 4);
        Assert.Equal("Agreements", NameIn(before[0], en));
        Assert.Equal("Ustalenia", NameIn(before[0], pl));

        var name = "u" + Guid.NewGuid().ToString("N")[..8];
        await admin.CreateUserAsync(name, "haslo123");
        using var user = factory.CreateClient();
        await user.LoginAsync(name, "haslo123");
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PostAsJsonAsync("/api/settings/milestones", new { texts = new[] { new { languageId = en, name = "Nope" } } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/settings/milestones", new { texts = new[] { new { languageId = en, name = " " } } })).StatusCode);
        // A translation alone is not enough: the default language names the milestone.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/settings/milestones", new { texts = new[] { new { languageId = pl, name = "Testy" } } })).StatusCode);

        // Added last, renamed, moved to the front, deleted.
        var added = (await (await admin.PostAsJsonAsync("/api/settings/milestones", new { texts = new[] { new { languageId = en, name = "Tests" }, new { languageId = pl, name = "Testy" } } }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("milestones").EnumerateArray().Last();
        var id = added.GetProperty("id").GetInt32();
        Assert.Equal("Testy", NameIn(added, pl));
        (await admin.PutAsJsonAsync($"/api/settings/milestones/{id}", new { texts = new[] { new { languageId = en, name = "Trials" } } })).EnsureSuccessStatusCode();
        var ids = (await MilestonesAsync(admin)).Select(m => m.GetProperty("id").GetInt32()).ToList();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/settings/milestones/order", new { ids = ids.Skip(1).ToArray() })).StatusCode);
        var reordered = ids.Where(x => x != id).Prepend(id).ToArray();
        (await admin.PutAsJsonAsync("/api/settings/milestones/order", new { ids = reordered })).EnsureSuccessStatusCode();
        var now = await MilestonesAsync(admin);
        Assert.Equal(id, now[0].GetProperty("id").GetInt32());
        Assert.Null(NameIn(now[0], pl));
        Assert.Equal("Trials", NameIn(now[0], en));
        (await admin.DeleteAsync($"/api/settings/milestones/{id}")).EnsureSuccessStatusCode();
        Assert.Equal(ids.Where(x => x != id), (await MilestonesAsync(admin)).Select(m => m.GetProperty("id").GetInt32()));
    }

    [Fact]
    public async Task Progress_follows_the_milestones_that_apply()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var projectId = await admin.CreateProjectAsync($"Kamienie {Guid.NewGuid()}");
        var milestones = (await MilestonesAsync(admin)).Select(m => m.GetProperty("id").GetInt32()).ToList();
        Assert.Equal(4, milestones.Count);

        var name = "mi" + Guid.NewGuid().ToString("N")[..8];
        var ewa = await admin.CreateUserAsync(name, "haslo123");
        await admin.GrantProjectAccessAsync(projectId, ewa);
        using var ewaClient = factory.CreateClient();
        await ewaClient.LoginAsync(name, "haslo123");
        var r = await admin.PostAsJsonAsync($"/api/projects/{projectId}/nodes", new { name = "Rama", itemType = "assembly", properties = new { } });
        r.EnsureSuccessStatusCode();
        var frame = (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        (await admin.PutAsJsonAsync($"/api/projects/{projectId}/lead-user", new { userId = Guid.Parse(await AdminIdAsync(admin)) })).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync($"/api/projects/{projectId}/team", new { userId = ewa, role = "Konstrukcja" })).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync($"/api/items/{frame}/assignees", new { userId = ewa })).EnsureSuccessStatusCode();

        // The project is written in English (its main language), so My work names them in English.
        var work0 = await ewaClient.GetFromJsonAsync<JsonElement>("/api/my-work");
        Assert.Equal("Agreements", work0.GetProperty("projects").EnumerateArray().Single(p => p.GetProperty("projectId").GetGuid() == projectId)
            .GetProperty("milestones").EnumerateArray().First().GetProperty("name").GetString());

        async Task<JsonElement> ProgressAsync()
        {
            var work = await ewaClient.GetFromJsonAsync<JsonElement>("/api/my-work");
            return work.GetProperty("projects").EnumerateArray().Single(p => p.GetProperty("projectId").GetGuid() == projectId)
                .GetProperty("assemblies").EnumerateArray().Single().GetProperty("progress");
        }
        async Task<long> ReportAsync(int milestone, int percent)
        {
            var res = await ewaClient.PostAsJsonAsync($"/api/items/{frame}/progress", new { note = "x", percent, milestoneId = milestone });
            res.EnsureSuccessStatusCode();
            return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        }

        // With milestones on, an entry names its milestone.
        Assert.Equal(HttpStatusCode.BadRequest, (await ewaClient.PostAsJsonAsync($"/api/items/{frame}/progress", new { note = "x", percent = 10 })).StatusCode);
        Assert.Equal(milestones[0], (await ProgressAsync()).GetProperty("currentMilestoneId").GetInt32());

        // Half of the first of four is an eighth of the whole.
        await ReportAsync(milestones[0], 50);
        var p = await ProgressAsync();
        Assert.Equal(12, p.GetProperty("overallPercent").GetInt32());   // 12.5, rounded to even
        Assert.Equal(milestones[0], p.GetProperty("currentMilestoneId").GetInt32());

        // Finished, it moves on; "not applicable" skips the second and leaves it out of the mean.
        var done1 = await ReportAsync(milestones[0], 100);
        Assert.Equal(milestones[1], (await ProgressAsync()).GetProperty("currentMilestoneId").GetInt32());
        (await ewaClient.PutAsJsonAsync($"/api/items/{frame}/milestones/{milestones[1]}/skip", new { skipped = true })).EnsureSuccessStatusCode();
        p = await ProgressAsync();
        Assert.Equal(milestones[2], p.GetProperty("currentMilestoneId").GetInt32());
        Assert.Equal(33, p.GetProperty("overallPercent").GetInt32());   // 100 of three that apply
        Assert.True(p.GetProperty("milestones").EnumerateArray().Single(m => m.GetProperty("id").GetInt32() == milestones[1]).GetProperty("skipped").GetBoolean());

        // Done only when every milestone that applies is at 100 % and accepted.
        var done3 = await ReportAsync(milestones[2], 100);
        var done4 = await ReportAsync(milestones[3], 100);
        p = await ProgressAsync();
        Assert.Equal(100, p.GetProperty("overallPercent").GetInt32());
        Assert.Equal(JsonValueKind.Null, p.GetProperty("currentMilestoneId").ValueKind);
        Assert.False(p.GetProperty("done").GetBoolean());
        foreach (var e in new[] { done1, done3, done4 })
            (await admin.PutAsJsonAsync($"/api/progress/{e}/review", new { status = "accepted" })).EnsureSuccessStatusCode();
        Assert.True((await ProgressAsync()).GetProperty("done").GetBoolean());

        // Undoing "not applicable" brings the second milestone back at 0 %.
        (await ewaClient.PutAsJsonAsync($"/api/items/{frame}/milestones/{milestones[1]}/skip", new { skipped = false })).EnsureSuccessStatusCode();
        p = await ProgressAsync();
        Assert.Equal(75, p.GetProperty("overallPercent").GetInt32());
        Assert.Equal(milestones[1], p.GetProperty("currentMilestoneId").GetInt32());
        Assert.False(p.GetProperty("done").GetBoolean());
    }

    static async Task<string> AdminIdAsync(HttpClient admin) =>
        (await admin.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("id").ToString();
}
