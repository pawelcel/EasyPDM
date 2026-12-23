using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace EasyPDM.Api.Tests;

// Registering makes an attachment of a file that is already in the storage, and deleting the
// attachment deletes the file. So a path that belongs to something else must not get in.
[Collection("EasyPDM database")]
public class AttachmentRegisterTests
{
    [Fact]
    public async Task Only_a_file_that_belongs_to_nothing_else_can_be_registered()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var project = await admin.CreateProjectAsync($"Restricted {Guid.NewGuid()}");
        async Task<string> StoredAsync(string url, string name)
        {
            var before = factory.FilesInStorage().ToHashSet();
            using var form = new MultipartFormDataContent { { new ByteArrayContent(RandomNumberGenerator.GetBytes(500)), "file", name } };
            (await admin.PostAsync(url, form)).EnsureSuccessStatusCode();
            return factory.FilesInStorage().Single(f => !before.Contains(f));
        }
        var part = await admin.CreateNodeAsync(project, "Axle", "part");
        var taken = new List<string>
        {
            await StoredAsync($"/api/projects/{project}/items", "model.step"),
            await StoredAsync($"/api/items/{part}/attachments", "axle.step"),
            await StoredAsync($"/api/projects/{project}/attachments", "offer.pdf"),
            Path.Combine(factory.StorageRoot, ".easypdm-storage"),
        };

        // On Windows one file answers to many names.
        var spellings = new List<string>(taken);
        if (OperatingSystem.IsWindows())
            foreach (var file in taken)
            {
                var inside = Path.GetRelativePath(factory.StorageRoot, file);
                spellings.AddRange([
                    Path.Combine(factory.StorageRoot, inside.ToUpperInvariant()), file.ToUpperInvariant(),
                    file.Replace('\\', '/'), file + ".", file + " ", file + "::$DATA", @"\\?\" + file,
                    Path.Combine(factory.StorageRoot, ".", "x", "..", inside),
                ]);
            }

        var name = $"user{Guid.NewGuid():N}"[..16];
        await admin.CreateUserAsync(name, "strong-password-42");
        using var user = factory.CreateClient();
        await user.LoginAsync(name, "strong-password-42");
        var created = await user.PostAsJsonAsync("/api/nodes", new
        {
            name = "Temp", itemType = "part", properties = new { rodzaj = "Wykonywana" }, parentId = (Guid?)null,
        });
        created.EnsureSuccessStatusCode();
        var own = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Task<HttpResponseMessage> RegisterAsync(string path, string? role = null) =>
            user.PostAsJsonAsync($"/api/items/{own}/attachments/register", new { filePath = path, role });

        var lost = new List<string>();
        foreach (var file in spellings)
        {
            var answer = await RegisterAsync(file);
            if (answer.IsSuccessStatusCode)
            {
                var id = (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
                await user.DeleteAsync($"/api/attachments/{id}");
            }
            else
                Assert.True(answer.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest or HttpStatusCode.NotFound, $"{file}: {answer.StatusCode}");
            lost.AddRange(taken.Where(f => !File.Exists(f)).Select(f => $"{Path.GetFileName(f)} by {file}"));
        }
        Assert.Empty(lost);

        // What the endpoint is for: a file a CAD macro put there, also when it is put there again.
        var folder = Directory.CreateDirectory(Path.Combine(factory.StorageRoot, own.ToString()));
        var model = Path.Combine(folder.FullName, "Temp.sldprt");
        for (var i = 0; i < 2; i++)
        {
            await File.WriteAllTextAsync(model, $"model {i}");
            Assert.Equal(HttpStatusCode.Created, (await RegisterAsync(model, "cad")).StatusCode);
            Assert.True(File.Exists(model));
        }
    }
}
