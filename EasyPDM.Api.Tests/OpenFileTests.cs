using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace EasyPDM.Api.Tests;

// A stored file another program has open: a CAD program that opened it on the server's disk, or an
// antivirus looking at it. On Windows it can then be neither deleted nor, at times, read. (Linux has
// no such locks between programs; .NET plays them within one, which is enough for reading.)
[Collection("EasyPDM database")]
public class OpenFileTests
{
    private static async Task<Guid> SendAsync(HttpClient client, Guid item, string content)
    {
        using var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(Encoding.UTF8.GetBytes(content)), "file", "axle.step" }, { new StringContent("step"), "role" },
        };
        var answer = await client.PostAsync($"/api/items/{item}/attachments", form);
        Assert.True(answer.IsSuccessStatusCode, $"{(int)answer.StatusCode} {await answer.Content.ReadAsStringAsync()}");
        return (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task A_file_that_is_open_elsewhere_can_be_replaced_and_is_cleared_later()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        var project = await client.CreateProjectAsync($"Open {Guid.NewGuid()}");
        var item = await client.CreateNodeAsync(project, "Axle", "part");
        await SendAsync(client, item, "first");
        var old = factory.FilesInStorage().Single();

        Guid next;
        using (File.Open(old, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            next = await SendAsync(client, item, "second");
            Assert.Equal("second", await client.GetStringAsync($"/api/attachments/{next}/file"));
            (await client.DeleteAsync($"/api/attachments/{next}")).EnsureSuccessStatusCode();
            next = await SendAsync(client, item, "third");
        }
        await StoredFiles.DeleteWaitingAsync(EasyPDMWebApplicationFactory.ConnectionString, backupEnded: false);
        Assert.False(File.Exists(old));
        Assert.Equal("third", await client.GetStringAsync($"/api/attachments/{next}/file"));
    }

    [Fact]
    public async Task A_file_locked_by_another_program_is_not_called_missing_or_damaged()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        var project = await client.CreateProjectAsync($"Locked {Guid.NewGuid()}");
        var item = await client.CreateNodeAsync(project, "Axle", "part");
        var id = await SendAsync(client, item, "content");
        using (File.Open(factory.FilesInStorage().Single(), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var answer = await client.GetAsync($"/api/attachments/{id}/file");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.StatusCode);
            Assert.Contains("another program", await answer.Content.ReadAsStringAsync());
        }
        Assert.Equal("content", await client.GetStringAsync($"/api/attachments/{id}/file"));
    }
}
