using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace EasyPDM.Api.Tests;

// Findings of the integrity tests of 2026-12-23: a stored file that is no longer what was saved.
public partial class BackupRestoreTests
{
    private static async Task DamageAsync(string file, bool cutShort)
    {
        var bytes = await File.ReadAllBytesAsync(file);
        if (cutShort)
            bytes = bytes[..100];
        else
            bytes[50] ^= 1;
        await File.WriteAllBytesAsync(file, bytes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_damaged_file_is_named_in_the_backup_and_does_not_replace_a_good_one(bool cutShort)
    {
        var connection = await FreshDatabaseAsync();
        try
        {
            await using var factory = Factory(connection);
            using var admin = factory.CreateClient();
            await admin.LoginAsync("admin", "admin");
            var bytes = RandomNumberGenerator.GetBytes(3000);
            var (_, attachment) = await ItemWithFileAsync(admin, "Plate", bytes);
            var file = factory.FilesInStorage().Single();

            static string? Listed(byte[] zip)
            {
                using var archive = new ZipArchive(new MemoryStream(zip));
                if (archive.GetEntry("damaged-files.txt") is not { } entry)
                    return null;
                using var reader = new StreamReader(entry.Open());
                return reader.ReadToEnd();
            }
            Assert.Null(Listed(await admin.GetByteArrayAsync("/api/settings/backup")));
            await DamageAsync(file, cutShort);
            var zip = await admin.GetByteArrayAsync("/api/settings/backup");
            Assert.Contains(file, Listed(zip));

            // The good file is here: it stays.
            await File.WriteAllBytesAsync(file, bytes);
            var body = await RestoreAsync(admin, zip);
            Assert.Equal((1, 0), (body.GetProperty("filesKeptIntact").GetInt32(), body.GetProperty("filesDamaged").GetInt32()));
            await admin.LoginAsync("admin", "admin");
            Assert.Equal(bytes, await admin.GetByteArrayAsync($"/api/attachments/{attachment}/file"));

            // It is not: the damaged one is better than none, and is named.
            File.Delete(file);
            body = await RestoreAsync(admin, zip);
            Assert.Equal((0, 1), (body.GetProperty("filesKeptIntact").GetInt32(), body.GetProperty("filesDamaged").GetInt32()));
            Assert.Equal("Plate.step", body.GetProperty("damagedFiles")[0].GetString());
        }
        finally { await DropDatabaseAsync(); }
    }

    // Uploading the original again answered "saved" and left the damaged file; with the file gone,
    // every upload added one more entry.
    [Theory]
    [InlineData("cut")]
    [InlineData("changed")]
    [InlineData("gone")]
    public async Task Uploading_the_original_again_mends_the_stored_file(string damage)
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        var project = await client.CreateProjectAsync($"Mend {Guid.NewGuid()}");
        var item = await client.CreateNodeAsync(project, "Axle", "part");
        var created = await client.PostAsJsonAsync("/api/clients", new { name = $"Client {Guid.NewGuid()}" });
        var clientId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var urls = new List<string> { $"/api/items/{item}/attachments", $"/api/clients/{clientId}/nodes/file" };
        // Project files have no recorded hash, so one of the right length passes for another file.
        if (damage != "changed")
            urls.Add($"/api/projects/{project}/attachments");
        foreach (var url in urls)
        {
            var bytes = RandomNumberGenerator.GetBytes(3000);
            var before = factory.FilesInStorage().ToHashSet();
            async Task<Guid> UploadAsync()
            {
                using var form = new MultipartFormDataContent { { new ByteArrayContent(bytes), "file", "certificate.pdf" } };
                var answer = await client.PostAsync(url, form);
                Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync());
                return (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            }
            var id = await UploadAsync();
            var file = factory.FilesInStorage().Single(f => !before.Contains(f));
            if (damage == "gone")
                File.Delete(file);
            else
                await DamageAsync(file, damage == "cut");
            for (var i = 0; i < 3; i++)
                Assert.Equal(id, await UploadAsync());
            Assert.Equal(bytes, await File.ReadAllBytesAsync(file));
            Assert.Equal(before.Count + 1, factory.FilesInStorage().Count());
        }
    }

    // A download keeps the file's hash for a while, and a disk that goes bad changes neither the size
    // nor the time: the archive that goes to a workshop reads the file again.
    [Fact]
    public async Task The_documentation_does_not_rely_on_an_earlier_check()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        var item = await client.CreateNodeAsync(await client.CreateProjectAsync($"Kept hash {Guid.NewGuid()}"), "Plate", "part");
        using var form = new MultipartFormDataContent { { new ByteArrayContent(RandomNumberGenerator.GetBytes(3000)), "file", "Plate.step" } };
        var id = (await (await client.PostAsync($"/api/items/{item}/attachments", form)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var file = factory.FilesInStorage().Single();
        (await client.GetAsync($"/api/attachments/{id}/file")).EnsureSuccessStatusCode();

        var saved = File.GetLastWriteTimeUtc(file);
        await DamageAsync(file, cutShort: false);
        File.SetLastWriteTimeUtc(file, saved);

        using var archive = new ZipArchive(new MemoryStream(await client.GetByteArrayAsync($"/api/items/{item}/documentation")));
        Assert.Null(archive.GetEntry("Plate.step"));
        Assert.NotNull(archive.GetEntry("DAMAGED FILES.txt"));
        // What the archive found out holds for the next download as well.
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync($"/api/attachments/{id}/file")).StatusCode);
    }

    // Findings of the regression tests of 2026-12-23: a damaged STEP of a released part was
    // downloaded and packed into the documentation as if nothing were wrong with it.
    [Theory]
    [InlineData("cut")]
    [InlineData("changed")]
    [InlineData("changed, same time")]
    public async Task A_damaged_file_is_not_handed_out(string damage)
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        var project = await client.CreateProjectAsync($"Damaged {Guid.NewGuid()}");
        var item = await client.CreateNodeAsync(project, "Plate", "part");
        async Task<(Guid Id, string File)> UploadAsync(string url, string name, string? role = null)
        {
            var before = factory.FilesInStorage().ToHashSet();
            using var form = new MultipartFormDataContent { { new ByteArrayContent(RandomNumberGenerator.GetBytes(3000)), "file", name } };
            if (role is not null)
                form.Add(new StringContent(role), "role");
            var answer = await client.PostAsync(url, form);
            Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync());
            var id = (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            return (id, factory.FilesInStorage().Single(f => !before.Contains(f)));
        }
        var step = await UploadAsync($"/api/items/{item}/attachments", "Plate.step", "step");
        await UploadAsync($"/api/items/{item}/attachments", "good.txt");
        var link = $"/api/attachments/{step.Id}/file";
        var good = await File.ReadAllBytesAsync(step.File);
        if (damage != "changed, same time")
            Assert.Equal(good, await client.GetByteArrayAsync(link));

        var saved = File.GetLastWriteTimeUtc(step.File);
        await DamageAsync(step.File, damage == "cut");
        if (damage == "changed, same time")
            File.SetLastWriteTimeUtc(step.File, saved);

        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync(link)).StatusCode);
        using var range = new HttpRequestMessage(HttpMethod.Get, link);
        range.Headers.Range = new(10, 20);
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(range)).StatusCode);
        foreach (var url in new[] { $"/api/items/{item}/documentation", $"/api/projects/{project}/documentation" })
        {
            using var archive = new ZipArchive(new MemoryStream(await client.GetByteArrayAsync(url)));
            Assert.Equal(["DAMAGED FILES.txt", "NOT RELEASED.txt", "good.txt"], archive.Entries.Select(e => e.Name).Order(StringComparer.Ordinal));
            using var note = new StreamReader(archive.GetEntry("DAMAGED FILES.txt")!.Open());
            Assert.Contains("- Plate.step", await note.ReadToEndAsync());
        }

        // The good file is back: handed out again.
        await File.WriteAllBytesAsync(step.File, good);
        Assert.Equal(good, await client.GetByteArrayAsync(link));

        // Without a recorded checksum the size is compared.
        var plain = await UploadAsync($"/api/projects/{project}/attachments", "offer.pdf");
        await DamageAsync(plain.File, cutShort: true);
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync($"/api/project-attachments/{plain.Id}/download")).StatusCode);
    }
}
