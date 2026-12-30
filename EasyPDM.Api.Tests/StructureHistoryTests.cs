using System.Net.Http.Json;
using System.Text.Json;

namespace EasyPDM.Api.Tests;

// Who changed a BOM, a folder's contents or an item's project is in the item's history, and a CAD
// add-on sending an unchanged BOM on every save adds nothing (StructureHistory.cs).
[Collection("EasyPDM database")]
public class StructureHistoryTests
{
    private static async Task<HttpClient> AdminAsync(EasyPDMWebApplicationFactory factory)
    {
        var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        return admin;
    }

    // Oldest first: "type key old new", null as "-".
    private static async Task<List<string>> HistoryAsync(HttpClient client, Guid itemId)
    {
        var list = await client.GetFromJsonAsync<JsonElement>($"/api/items/{itemId}/history");
        return list.EnumerateArray().Reverse()
            .Where(e => e.GetProperty("type").GetString() is { } type && (type.StartsWith("bom_") || type.StartsWith("folder_") || type == "project"))
            .Select(e => string.Join("|", new[] { "type", "key", "oldValue", "newValue" }.Select(n => e.GetProperty(n).GetString() ?? "-")))
            .ToList();
    }

    private static async Task<string> LabelAsync(HttpClient client, Guid id)
    {
        var item = await client.GetFromJsonAsync<JsonElement>($"/api/items/{id}");
        return $"{item.GetProperty("itemNumberLabel").GetString()}({item.GetProperty("fileName").GetString()})";
    }

    private static async Task PutAsync(HttpClient client, Guid parent, Guid child, decimal quantity) =>
        (await client.PostAsJsonAsync($"/api/items/{parent}/children", new { childId = child, quantity })).EnsureSuccessStatusCode();

    [Fact]
    public async Task A_bom_change_is_recorded_once_with_its_author()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        var admin = await AdminAsync(factory);
        var projectId = await admin.CreateProjectAsync($"Bom {Guid.NewGuid()}");
        var username = $"bom{Guid.NewGuid():N}"[..20];
        await admin.GrantProjectAccessAsync(projectId, await admin.CreateUserAsync(username, "Haslo-123!-test"));
        var user = factory.CreateClient();
        await user.LoginAsync(username, "Haslo-123!-test");

        var assembly = await user.CreateNodeAsync(projectId, "Frame", "assembly");
        var part = await user.CreateNodeAsync(projectId, "Bolt", "part");
        var made = await user.CreateNodeAsync(projectId, "Plate", "part", assembly);
        await PutAsync(user, assembly, part, 4);
        await PutAsync(user, assembly, part, 4.0m);
        await PutAsync(user, assembly, part, 6.5m);
        (await user.DeleteAsync($"/api/items/{assembly}/children/{part}")).EnsureSuccessStatusCode();
        (await user.DeleteAsync($"/api/items/{assembly}/children/{part}")).EnsureSuccessStatusCode();

        var bolt = await LabelAsync(user, part);
        Assert.Equal(
            [$"bom_added|{await LabelAsync(user, made)}|-|1", $"bom_added|{bolt}|-|4", $"bom_quantity|{bolt}|4|6.5", $"bom_removed|{bolt}|6.5|-"],
            await HistoryAsync(user, assembly));
        Assert.Empty(await HistoryAsync(user, part));

        var entries = await user.GetFromJsonAsync<JsonElement>($"/api/items/{assembly}/history");
        Assert.All(entries.EnumerateArray(), e => Assert.Equal($"Jan Testowy {username}", e.GetProperty("userDisplayName").GetString()));
    }

    [Fact]
    public async Task A_copy_beside_the_original_is_a_new_line_of_the_bom()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        var admin = await AdminAsync(factory);
        var projectId = await admin.CreateProjectAsync($"Copy {Guid.NewGuid()}");
        var assembly = await admin.CreateNodeAsync(projectId, "Frame", "assembly");
        var part = await admin.CreateNodeAsync(projectId, "Bolt", "part");
        await PutAsync(admin, assembly, part, 3);
        var response = await admin.PostAsJsonAsync($"/api/items/{part}/duplicate", new { insertAfterOriginal = true, parentId = assembly });
        response.EnsureSuccessStatusCode();
        var copy = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        Assert.Equal($"bom_added|{await LabelAsync(admin, copy)}|-|3", (await HistoryAsync(admin, assembly)).Last());
    }

    [Fact]
    public async Task Moves_between_folders_and_projects_are_in_the_items_own_history()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        var admin = await AdminAsync(factory);
        string first = $"First {Guid.NewGuid()}", second = $"Second {Guid.NewGuid()}";
        var projectId = await admin.CreateProjectAsync(first);
        var otherId = await admin.CreateProjectAsync(second);
        var a = await admin.CreateNodeAsync(projectId, "A", "folder");
        var b = await admin.CreateNodeAsync(projectId, "B", "folder");
        var part = await admin.CreateNodeAsync(projectId, "Bolt", "part");

        await PutAsync(admin, a, part, 1);
        (await admin.DeleteAsync($"/api/items/{a}/children/{part}")).EnsureSuccessStatusCode();
        await PutAsync(admin, b, part, 1);
        foreach (var target in new Guid?[] { otherId, otherId, null })
            (await admin.PatchAsJsonAsync($"/api/items/{part}/project", new { projectId = target })).EnsureSuccessStatusCode();
        // An item without a project comes into the one of the assembly it is put in.
        var assembly = await admin.CreateNodeAsync(otherId, "Frame", "assembly");
        await PutAsync(admin, assembly, part, 1);
        (await admin.DeleteAsync($"/api/projects/{otherId}")).EnsureSuccessStatusCode();

        Assert.Equal(
            ["folder_added|-|-|A", "folder_removed|-|A|-", "folder_added|-|-|B",
             $"project|-|{first}|{second}", $"project|-|{second}|-", $"project|-|-|{second}", $"project|-|{second}|-"],
            await HistoryAsync(admin, part));
    }

    [Fact]
    public async Task Deleting_a_component_and_restoring_it_is_in_the_history_of_the_assembly()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        var admin = await AdminAsync(factory);
        var projectId = await admin.CreateProjectAsync($"Bin {Guid.NewGuid()}");
        var assembly = await admin.CreateNodeAsync(projectId, "Frame", "assembly");
        var part = await admin.CreateNodeAsync(projectId, "Bolt", "part");
        await PutAsync(admin, assembly, part, 2);
        var bolt = await LabelAsync(admin, part);

        async Task<Guid> DeleteAsync(Guid id)
        {
            (await admin.DeleteAsync($"/api/items/{id}")).EnsureSuccessStatusCode();
            return (await admin.RecycleBinEntryAsync(id))!.Value;
        }
        async Task RestoreAsync(Guid entry) => (await admin.PostAsync($"/api/recycle-bin/{entry}/restore", null)).EnsureSuccessStatusCode();

        await RestoreAsync(await DeleteAsync(part));
        string[] once = [$"bom_added|{bolt}|-|2", $"bom_removed|{bolt}|2|-", $"bom_added|{bolt}|-|2"];
        Assert.Equal(once, await HistoryAsync(admin, assembly));

        // Restored after the part, the assembly is the one that brings the line back.
        var partEntry = await DeleteAsync(part);
        var assemblyEntry = await DeleteAsync(assembly);
        await RestoreAsync(partEntry);
        await RestoreAsync(assemblyEntry);
        Assert.Equal([.. once, .. once[1..]], await HistoryAsync(admin, assembly));

        // The assembly alone in the bin and back: its BOM was never changed.
        var shared = await admin.CreateNodeAsync(projectId, "Keep", "assembly");
        await PutAsync(admin, shared, part, 1);
        await RestoreAsync(await DeleteAsync(assembly));
        Assert.Equal(5, (await HistoryAsync(admin, assembly)).Count);
        Assert.Single(await HistoryAsync(admin, shared));
    }
}
