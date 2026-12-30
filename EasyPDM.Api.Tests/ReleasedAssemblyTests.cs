using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace EasyPDM.Api.Tests;

// What a released assembly hands out and what it is made of: the files of a component that is being
// changed do not go into its documentation unnoticed, and a component cannot be deleted from under it.
[Collection("EasyPDM database")]
public class ReleasedAssemblyTests
{
    private static async Task<HttpClient> AdminAsync(EasyPDMWebApplicationFactory factory)
    {
        var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        return client;
    }

    private static async Task StatusAsync(HttpClient client, Guid id, params string[] statuses)
    {
        foreach (var status in statuses)
            (await client.PatchAsJsonAsync($"/api/items/{id}/status", new { status, comment = "x" })).EnsureSuccessStatusCode();
    }

    private static async Task AttachAsync(HttpClient client, Guid id, string name, string text)
    {
        using var form = new MultipartFormDataContent { { new StringContent("step"), "role" }, { new ByteArrayContent(Encoding.UTF8.GetBytes(text)), "file", name } };
        (await client.PostAsync($"/api/items/{id}/attachments", form)).EnsureSuccessStatusCode();
    }

    private static async Task<Dictionary<string, string>> ZipAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        using var zip = new ZipArchive(await response.Content.ReadAsStreamAsync(), ZipArchiveMode.Read);
        var files = new Dictionary<string, string>();
        foreach (var entry in zip.Entries)
            files[entry.FullName] = await new StreamReader(entry.Open()).ReadToEndAsync();
        return files;
    }

    private static async Task PutAsync(HttpClient client, Guid parent, Guid child) =>
        (await client.PostAsJsonAsync($"/api/items/{parent}/children", new { childId = child, quantity = 1 })).EnsureSuccessStatusCode();

    [Fact]
    public async Task Documentation_of_a_released_assembly_tells_what_is_not_released()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var project = await client.CreateProjectAsync($"Released docs {Guid.NewGuid()}");
        var gearbox = await client.CreateNodeAsync(project, "Gearbox", "assembly");
        var shaft = await client.CreateNodeAsync(project, "Shaft", "part");
        var cover = await client.CreateNodeAsync(project, "Cover", "part");
        await PutAsync(client, gearbox, shaft);
        await PutAsync(client, gearbox, cover);
        await AttachAsync(client, shaft, "shaft.step", "100 mm");
        await AttachAsync(client, cover, "cover.step", "cover");
        foreach (var id in new[] { shaft, cover, gearbox })
            await StatusAsync(client, id, "sprawdzany", "wydany");

        var docs = $"/api/items/{gearbox}/documentation";
        Assert.Equal(["cover.step", "shaft.step"], (await ZipAsync(client, docs)).Keys.Order());
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>(docs + "/unreleased")).EnumerateArray());

        await StatusAsync(client, shaft, "w_pracy");
        await AttachAsync(client, shaft, "shaft.step", "125 mm");

        foreach (var url in new[] { docs, $"/api/projects/{project}/documentation" })
        {
            var item = Assert.Single((await client.GetFromJsonAsync<JsonElement>(url + "/unreleased")).EnumerateArray());
            Assert.Equal(shaft, item.GetProperty("id").GetGuid());
            Assert.Equal("w_pracy", item.GetProperty("status").GetString());
            Assert.EndsWith("(Shaft).B", item.GetProperty("label").GetString());

            var released = await ZipAsync(client, url + "?releasedOnly=true");
            Assert.Equal(["NOT RELEASED.txt", "cover.step"], released.Keys.Order(StringComparer.Ordinal));
            Assert.Contains("(Shaft).B (in progress)", released["NOT RELEASED.txt"]);
            Assert.Contains("not in this archive", released["NOT RELEASED.txt"]);

            var all = await ZipAsync(client, url);
            Assert.Equal("125 mm", all["shaft.step"]);
            Assert.Contains("(Shaft).B (in progress)", all["NOT RELEASED.txt"]);
            Assert.DoesNotContain("not in this archive", all["NOT RELEASED.txt"]);
        }
        // Only what the chosen file types would have brought is named.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(docs + "?ext=pdf&releasedOnly=true")).StatusCode);
    }

    [Fact]
    public async Task A_component_of_an_assembly_in_review_or_released_cannot_be_deleted()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var project = await client.CreateProjectAsync($"Released delete {Guid.NewGuid()}");
        var folder = await client.CreateNodeAsync(project, "Drive", "folder");
        var part = await client.CreateNodeAsync(project, "Shaft", "part");
        var gearbox = await client.CreateNodeAsync(project, "Gearbox", "assembly");
        await PutAsync(client, folder, part);
        await PutAsync(client, gearbox, part);

        async Task RefusedAsync(Guid id)
        {
            var response = await client.DeleteAsync($"/api/items/{id}");
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var assembly = Assert.Single((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("assemblies").EnumerateArray());
            Assert.EndsWith("(Gearbox).A", assembly.GetString());
            Assert.Single((await client.GetFromJsonAsync<JsonElement>($"/api/items/{gearbox}/children")).EnumerateArray());
        }

        await StatusAsync(client, part, "sprawdzany", "wydany");
        await StatusAsync(client, gearbox, "sprawdzany");
        await RefusedAsync(part);
        await StatusAsync(client, gearbox, "wydany");
        await RefusedAsync(part);

        // The part is in the gearbox as well, so it outlives its folder and nothing stands in the way.
        (await client.DeleteAsync($"/api/items/{folder}")).EnsureSuccessStatusCode();
        Assert.Single((await client.GetFromJsonAsync<JsonElement>($"/api/items/{gearbox}/children")).EnumerateArray());

        // The assembly itself may go, together with what is in one folder with it.
        var both = await client.CreateNodeAsync(project, "Both", "folder");
        await PutAsync(client, both, part);
        await PutAsync(client, both, gearbox);
        (await client.DeleteAsync($"/api/items/{both}")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/items/{gearbox}")).StatusCode);

        // Back in progress the assembly no longer holds its components.
        var pin = await client.CreateNodeAsync(project, "Pin", "part");
        var arm = await client.CreateNodeAsync(project, "Arm", "assembly");
        await PutAsync(client, arm, pin);
        await StatusAsync(client, pin, "sprawdzany", "wydany");
        await StatusAsync(client, arm, "sprawdzany", "wydany");
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/items/{pin}")).StatusCode);
        await StatusAsync(client, arm, "w_pracy");
        (await client.DeleteAsync($"/api/items/{pin}")).EnsureSuccessStatusCode();
    }
}
