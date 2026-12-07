using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace EasyPDM.Api.Tests;

// Milestones per project (migration 090): the company's list minus what the project switches off,
// plus milestones of its own, each with an optional due date -- what the project's assemblies
// report on in My work, and what the project view sums up, per milestone and as a tree of assemblies.
[Collection("EasyPDM database")]
public class ProjectMilestoneTests
{
    static async Task<JsonElement> ProjectMilestonesAsync(HttpClient client, Guid projectId) =>
        await client.GetFromJsonAsync<JsonElement>($"/api/projects/{projectId}/milestones");

    static List<JsonElement> List(JsonElement body) => body.GetProperty("milestones").EnumerateArray().ToList();

    [Fact]
    public async Task A_project_keeps_its_own_list_that_my_work_and_the_summary_follow()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var adminId = (await admin.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("id").GetGuid();
        var projectId = await admin.CreateProjectAsync($"Etapy projektu {Guid.NewGuid()}");
        (await admin.PutAsJsonAsync($"/api/projects/{projectId}/lead-user", new { userId = adminId })).EnsureSuccessStatusCode();

        var name = "pm" + Guid.NewGuid().ToString("N")[..8];
        var ewa = await admin.CreateUserAsync(name, "haslo123");
        await admin.GrantProjectAccessAsync(projectId, ewa);
        using var ewaClient = factory.CreateClient();
        await ewaClient.LoginAsync(name, "haslo123");

        var frame = await admin.CreateNodeAsync(projectId, "Rama", "assembly");
        var lower = await admin.CreateNodeAsync(projectId, "Rama dolna", "assembly");
        (await admin.PostAsJsonAsync($"/api/items/{frame}/children", new { childId = lower, quantity = 1 })).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync($"/api/projects/{projectId}/team", new { userId = ewa, role = "Konstrukcja" })).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync($"/api/items/{frame}/assignees", new { userId = ewa })).EnsureSuccessStatusCode();

        // At first, the company's four, all on, none of the project's own.
        var start = List(await ProjectMilestonesAsync(admin, projectId));
        Assert.Equal(4, start.Count);
        Assert.All(start, m => Assert.False(m.GetProperty("own").GetBoolean() || m.GetProperty("disabled").GetBoolean()));
        var global = start.Select(m => m.GetProperty("id").GetInt32()).ToList();

        // Everyone with access sees it; only the lead or an administrator changes it.
        var asEwa = await ProjectMilestonesAsync(ewaClient, projectId);
        Assert.False(asEwa.GetProperty("canEdit").GetBoolean());
        Assert.True((await ProjectMilestonesAsync(admin, projectId)).GetProperty("canEdit").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await ewaClient.PostAsJsonAsync($"/api/projects/{projectId}/milestones", new { name = "Nope" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ewaClient.PatchAsJsonAsync($"/api/projects/{projectId}/milestones/{global[0]}", new { disabled = true })).StatusCode);

        // An own milestone goes after the company's; the company's list does not get it.
        var added = List(await (await admin.PostAsJsonAsync($"/api/projects/{projectId}/milestones", new { name = "Odbiór u klienta" })).Content.ReadFromJsonAsync<JsonElement>());
        var own = added.Last();
        Assert.True(own.GetProperty("own").GetBoolean());
        Assert.Equal("Odbiór u klienta", own.GetProperty("name").GetString());
        var ownId = own.GetProperty("id").GetInt32();
        Assert.Equal(4, (await admin.GetFromJsonAsync<JsonElement>("/api/settings/milestones")).GetProperty("milestones").GetArrayLength());

        // Switch "Documentation" off for this project: My work has the three left and the own one.
        (await admin.PatchAsJsonAsync($"/api/projects/{projectId}/milestones/{global[3]}", new { disabled = true })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PatchAsJsonAsync($"/api/projects/{projectId}/milestones/{ownId}", new { disabled = true })).StatusCode);
        var work = await ewaClient.GetFromJsonAsync<JsonElement>("/api/my-work");
        var project = work.GetProperty("projects").EnumerateArray().Single(p => p.GetProperty("projectId").GetGuid() == projectId);
        Assert.Equal([global[0], global[1], global[2], ownId],
            project.GetProperty("milestones").EnumerateArray().Select(m => m.GetProperty("id").GetInt32()));

        // Dragged like BOM rows: the own milestone goes between the company's first and second.
        // The order names every milestone of the project, switched-off ones included.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PutAsJsonAsync($"/api/projects/{projectId}/milestones/order", new { ids = new[] { ownId, global[0] } })).StatusCode);
        (await admin.PutAsJsonAsync($"/api/projects/{projectId}/milestones/order",
            new { ids = new[] { global[0], ownId, global[1], global[2], global[3] } })).EnsureSuccessStatusCode();
        Assert.Equal([global[0], ownId, global[1], global[2], global[3]],
            List(await ProjectMilestonesAsync(admin, projectId)).Select(m => m.GetProperty("id").GetInt32()));
        work = await ewaClient.GetFromJsonAsync<JsonElement>("/api/my-work");
        Assert.Equal([global[0], ownId, global[1], global[2]],
            work.GetProperty("projects").EnumerateArray().Single(p => p.GetProperty("projectId").GetGuid() == projectId)
                .GetProperty("milestones").EnumerateArray().Select(m => m.GetProperty("id").GetInt32()));

        // A milestone added afterwards goes last, then leaves without disturbing the order.
        var extra = List(await (await admin.PostAsJsonAsync($"/api/projects/{projectId}/milestones", new { name = "Montaż" })).Content.ReadFromJsonAsync<JsonElement>()).Last();
        Assert.Equal("Montaż", extra.GetProperty("name").GetString());
        (await admin.DeleteAsync($"/api/projects/{projectId}/milestones/{extra.GetProperty("id").GetInt32()}")).EnsureSuccessStatusCode();
        Assert.Equal([global[0], ownId, global[1], global[2], global[3]],
            List(await ProjectMilestonesAsync(admin, projectId)).Select(m => m.GetProperty("id").GetInt32()));

        // A report on the own milestone counts; one on the switched-off milestone is refused.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await ewaClient.PostAsJsonAsync($"/api/items/{frame}/progress", new { note = "x", percent = 10, milestoneId = global[3] })).StatusCode);
        (await ewaClient.PostAsJsonAsync($"/api/items/{frame}/progress", new { note = "x", percent = 100, milestoneId = ownId })).EnsureSuccessStatusCode();
        work = await ewaClient.GetFromJsonAsync<JsonElement>("/api/my-work");
        var progress = work.GetProperty("projects").EnumerateArray().Single(p => p.GetProperty("projectId").GetGuid() == projectId)
            .GetProperty("assemblies").EnumerateArray().Single().GetProperty("progress");
        Assert.Equal(25, progress.GetProperty("overallPercent").GetInt32());   // 100 of four that apply

        // A due date in the past makes a milestone late while not every assembly has done it.
        (await admin.PatchAsJsonAsync($"/api/projects/{projectId}/milestones/{global[0]}", new { dueDate = "2020-01-31" })).EnsureSuccessStatusCode();
        Assert.Equal("2020-01-31", List(await ProjectMilestonesAsync(admin, projectId))[0].GetProperty("dueDate").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PatchAsJsonAsync($"/api/projects/{projectId}/milestones/{global[0]}", new { dueDate = "31.01.2020" })).StatusCode);

        // The summary: per milestone across both assemblies, and the sub-assembly below the frame.
        var summary = await ewaClient.GetFromJsonAsync<JsonElement>($"/api/projects/{projectId}/milestone-progress");
        var perMilestone = summary.GetProperty("milestones").EnumerateArray().ToList();
        Assert.Equal(4, perMilestone.Count);
        Assert.True(perMilestone[0].GetProperty("late").GetBoolean());
        Assert.Equal(ownId, perMilestone[1].GetProperty("id").GetInt32());   // in the project's order
        var ownSummary = perMilestone.Single(m => m.GetProperty("id").GetInt32() == ownId);
        Assert.Equal(50, ownSummary.GetProperty("averagePercent").GetInt32());   // 100 and 0
        Assert.Equal(2, ownSummary.GetProperty("applicableCount").GetInt32());
        Assert.Equal(0, ownSummary.GetProperty("doneCount").GetInt32());          // not accepted yet
        var top = summary.GetProperty("assemblies").EnumerateArray().ToList();
        Assert.Single(top);
        Assert.Equal(frame, top[0].GetProperty("itemId").GetGuid());
        Assert.Equal(lower, top[0].GetProperty("children").EnumerateArray().Single().GetProperty("itemId").GetGuid());

        // The due date is cleared with an empty value; an own milestone is renamed and deleted.
        (await admin.PatchAsJsonAsync($"/api/projects/{projectId}/milestones/{global[0]}", new { dueDate = "" })).EnsureSuccessStatusCode();
        Assert.Equal(JsonValueKind.Null, List(await ProjectMilestonesAsync(admin, projectId))[0].GetProperty("dueDate").ValueKind);
        (await admin.PutAsJsonAsync($"/api/projects/{projectId}/milestones/{ownId}", new { name = "Odbiór" })).EnsureSuccessStatusCode();
        Assert.Equal("Odbiór", List(await ProjectMilestonesAsync(admin, projectId))[1].GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync($"/api/projects/{projectId}/milestones/{global[0]}", new { name = "X" })).StatusCode);
        (await admin.DeleteAsync($"/api/projects/{projectId}/milestones/{ownId}")).EnsureSuccessStatusCode();
        Assert.DoesNotContain(List(await ProjectMilestonesAsync(admin, projectId)), m => m.GetProperty("id").GetInt32() == ownId);
    }

    // Another project is not affected: switching a milestone off or adding one stays in its project.
    [Fact]
    public async Task Changes_stay_in_their_project()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var a = await admin.CreateProjectAsync($"Etapy A {Guid.NewGuid()}");
        var b = await admin.CreateProjectAsync($"Etapy B {Guid.NewGuid()}");
        var first = List(await ProjectMilestonesAsync(admin, a))[0].GetProperty("id").GetInt32();

        (await admin.PatchAsJsonAsync($"/api/projects/{a}/milestones/{first}", new { disabled = true, dueDate = "2030-06-01" })).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync($"/api/projects/{a}/milestones", new { name = "Tylko w A" })).EnsureSuccessStatusCode();

        var inB = List(await ProjectMilestonesAsync(admin, b));
        Assert.Equal(4, inB.Count);
        Assert.False(inB[0].GetProperty("disabled").GetBoolean());
        Assert.Equal(JsonValueKind.Null, inB[0].GetProperty("dueDate").ValueKind);
        Assert.Equal(HttpStatusCode.NotFound,
            (await admin.PutAsJsonAsync($"/api/projects/{b}/milestones/{List(await ProjectMilestonesAsync(admin, a)).Last().GetProperty("id").GetInt32()}", new { name = "X" })).StatusCode);
    }

    // The item panel shows an assembly's milestones and My work entries read-only, and says when
    // nobody is assigned yet; someone outside the project sees nothing.
    [Fact]
    public async Task The_assembly_shows_its_progress_and_entries_read_only()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var adminId = (await admin.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("id").GetGuid();
        var projectId = await admin.CreateProjectAsync($"Postęp złożenia {Guid.NewGuid()}");
        (await admin.PutAsJsonAsync($"/api/projects/{projectId}/lead-user", new { userId = adminId })).EnsureSuccessStatusCode();
        var frame = await admin.CreateNodeAsync(projectId, "Rama", "assembly");

        var empty = await admin.GetFromJsonAsync<JsonElement>($"/api/items/{frame}/progress");
        Assert.False(empty.GetProperty("assigned").GetBoolean());
        Assert.Equal(0, empty.GetProperty("entries").GetArrayLength());
        Assert.Equal(4, empty.GetProperty("milestones").GetArrayLength());

        var name = "ap" + Guid.NewGuid().ToString("N")[..8];
        var ewa = await admin.CreateUserAsync(name, "haslo123");
        await admin.GrantProjectAccessAsync(projectId, ewa);
        (await admin.PostAsJsonAsync($"/api/projects/{projectId}/team", new { userId = ewa, role = "Konstrukcja" })).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync($"/api/items/{frame}/assignees", new { userId = ewa })).EnsureSuccessStatusCode();
        using var ewaClient = factory.CreateClient();
        await ewaClient.LoginAsync(name, "haslo123");
        var first = (await admin.GetFromJsonAsync<JsonElement>($"/api/items/{frame}/progress")).GetProperty("milestones")[0].GetProperty("id").GetInt32();
        var r1 = await ewaClient.PostAsJsonAsync($"/api/items/{frame}/progress", new { note = "Ustalenia z klientem", percent = 50, milestoneId = first });
        var e1 = (await r1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        (await ewaClient.PostAsJsonAsync($"/api/items/{frame}/progress", new { note = "Zakończone", percent = 100, milestoneId = first })).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync($"/api/progress/{e1}/review", new { status = "remarks", comment = "Brakuje wymiarów" })).EnsureSuccessStatusCode();

        var shown = await admin.GetFromJsonAsync<JsonElement>($"/api/items/{frame}/progress");
        Assert.True(shown.GetProperty("assigned").GetBoolean());
        var entries = shown.GetProperty("entries").EnumerateArray().ToList();
        Assert.Equal(["Zakończone", "Ustalenia z klientem"], entries.Select(e => e.GetProperty("note").GetString()));
        Assert.Equal("Brakuje wymiarów", entries[1].GetProperty("reviewComment").GetString());
        Assert.Equal(first, entries[0].GetProperty("milestoneId").GetInt32());
        Assert.Equal(25, shown.GetProperty("progress").GetProperty("overallPercent").GetInt32());

        var outsiderName = "ao" + Guid.NewGuid().ToString("N")[..8];
        await admin.CreateUserAsync(outsiderName, "haslo123");
        using var outsider = factory.CreateClient();
        await outsider.LoginAsync(outsiderName, "haslo123");
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync($"/api/items/{frame}/progress")).StatusCode);
    }

    // Milestones can be switched off in one project: its assemblies then report one percentage,
    // as with milestones off in Settings, while other projects keep theirs.
    [Fact]
    public async Task A_project_can_switch_milestones_off_for_itself()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var adminId = (await admin.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("id").GetGuid();
        var off = await admin.CreateProjectAsync($"Bez etapów {Guid.NewGuid()}");
        var other = await admin.CreateProjectAsync($"Z etapami {Guid.NewGuid()}");
        (await admin.PutAsJsonAsync($"/api/projects/{off}/lead-user", new { userId = adminId })).EnsureSuccessStatusCode();
        var frame = await admin.CreateNodeAsync(off, "Rama", "assembly");

        var name = "ps" + Guid.NewGuid().ToString("N")[..8];
        var ewa = await admin.CreateUserAsync(name, "haslo123");
        await admin.GrantProjectAccessAsync(off, ewa);
        (await admin.PostAsJsonAsync($"/api/projects/{off}/team", new { userId = ewa, role = "Konstrukcja" })).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync($"/api/items/{frame}/assignees", new { userId = ewa })).EnsureSuccessStatusCode();
        using var ewaClient = factory.CreateClient();
        await ewaClient.LoginAsync(name, "haslo123");

        // Only the project's lead or an administrator switches it.
        Assert.Equal(HttpStatusCode.Forbidden, (await ewaClient.PatchAsJsonAsync($"/api/projects/{off}/milestones-enabled", new { enabled = false })).StatusCode);
        var switched = await (await admin.PatchAsJsonAsync($"/api/projects/{off}/milestones-enabled", new { enabled = false })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(switched.GetProperty("enabled").GetBoolean());
        Assert.False(switched.GetProperty("projectEnabled").GetBoolean());
        Assert.True(switched.GetProperty("companyEnabled").GetBoolean());

        // My work: no milestones here, and an entry needs none.
        var work = await ewaClient.GetFromJsonAsync<JsonElement>("/api/my-work");
        Assert.Equal(0, work.GetProperty("projects").EnumerateArray().Single(p => p.GetProperty("projectId").GetGuid() == off)
            .GetProperty("milestones").GetArrayLength());
        (await ewaClient.PostAsJsonAsync($"/api/items/{frame}/progress", new { note = "x", percent = 40 })).EnsureSuccessStatusCode();
        var panel = await ewaClient.GetFromJsonAsync<JsonElement>($"/api/items/{frame}/progress");
        Assert.False(panel.GetProperty("milestonesEnabled").GetBoolean());
        Assert.Equal(40, panel.GetProperty("progress").GetProperty("overallPercent").GetInt32());
        Assert.False((await admin.GetFromJsonAsync<JsonElement>($"/api/projects/{off}/milestone-progress")).GetProperty("enabled").GetBoolean());

        // The other project keeps them.
        Assert.True((await ProjectMilestonesAsync(admin, other)).GetProperty("enabled").GetBoolean());

        // Back on, an entry names its milestone again.
        (await admin.PatchAsJsonAsync($"/api/projects/{off}/milestones-enabled", new { enabled = true })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await ewaClient.PostAsJsonAsync($"/api/items/{frame}/progress", new { note = "x", percent = 50 })).StatusCode);
    }
}
