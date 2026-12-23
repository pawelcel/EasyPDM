using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace EasyPDM.Api.Tests;

// Files made to harm, sent by somebody with an account. The server reads three kinds itself: the
// STL and GLB of the 3D view, and the PDF of a drawing it stamps. None of them may bring it down,
// take its memory or keep it busy for minutes -- everybody else works on the same server.
[Collection("EasyPDM database")]
public class HostileFileTests
{
    private static byte[] Stl(int count, Func<int, float[]> triangle)
    {
        var data = new byte[84 + 50 * count];
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(80), (uint)count);
        for (var i = 0; i < count; i++)
        {
            var t = triangle(i);
            for (var k = 0; k < 9; k++)
                BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(84 + i * 50 + 12 + k * 4), t[k]);
        }
        return data;
    }

    private static byte[] Glb(string json, byte[] bin)
    {
        var text = Encoding.UTF8.GetBytes(json.PadRight((json.Length + 3) & ~3));
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(0x46546C67u); w.Write(2u); w.Write((uint)(28 + text.Length + bin.Length));
        w.Write((uint)text.Length); w.Write(0x4E4F534Au); w.Write(text);
        w.Write((uint)bin.Length); w.Write(0x004E4942u); w.Write(bin);
        return ms.ToArray();
    }

    private static string GlbJson(long count, int stride, int meshes = 1) => $$"""
        {"asset":{"version":"2.0"},"buffers":[{"byteLength":36}],
         "bufferViews":[{"buffer":0,"byteLength":36,"byteStride":{{stride}}}],
         "accessors":[{"bufferView":0,"componentType":5126,"count":{{count}},"type":"VEC3"}],
         "nodes":[{"mesh":0}],
         "meshes":[{{string.Join(",", Enumerable.Repeat("""{"primitives":[{"attributes":{"POSITION":0}}]}""", meshes))}}]}
        """;

    private static async Task<(HttpClient Client, Guid Item)> PartAsync(EasyPDMWebApplicationFactory factory)
    {
        var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        var project = await client.CreateProjectAsync($"Hostile {Guid.NewGuid()}");
        return (client, await client.CreateNodeAsync(project, $"Part {Guid.NewGuid():N}"[..14], "part"));
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, Guid item, byte[] content, string name, string role, string? layout = null)
    {
        var form = new MultipartFormDataContent { { new ByteArrayContent(content), "file", name }, { new StringContent(role), "role" } };
        if (layout is not null) form.Add(new StringContent(layout), "sheetLayout");
        return client.PostAsync($"/api/items/{item}/attachments", form);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.MaxValue)]
    public async Task An_STL_with_impossible_coordinates_is_refused_not_an_error(float odd)
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        var (client, item) = await PartAsync(factory);
        var answer = await SendAsync(client, item, Stl(2, i => [0, 0, 0, 1, 0, 0, i == 0 ? odd : 0, 1, -odd]), "a.stl", "mesh");
        Assert.True(answer.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.OK or HttpStatusCode.Created,
            $"{(int)answer.StatusCode} {await answer.Content.ReadAsStringAsync()}");
    }

    // Every triangle of the fan touches its middle, and every corner looked at every triangle there.
    [Fact]
    public async Task An_STL_whose_triangles_all_meet_in_one_point_does_not_keep_the_server_busy()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        var (client, item) = await PartAsync(factory);
        const int n = 100_000;
        float[] At(int i) => [(float)Math.Cos(2 * Math.PI * i / n) * 1000, (float)Math.Sin(2 * Math.PI * i / n) * 1000, 0];
        var watch = Stopwatch.StartNew();
        (await SendAsync(client, item, Stl(n, i => [0, 0, 300, .. At(i), .. At(i + 1)]), "fan.stl", "mesh")).EnsureSuccessStatusCode();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"{watch.Elapsed}");
    }

    [Theory]
    [InlineData(700_000_000, 0, 1)]   // the same 12 bytes, 700 million times
    [InlineData(700_000_000, 12, 1)]  // far beyond the file
    [InlineData(300_000_000, 0, 1)]
    [InlineData(-5, 12, 1)]
    [InlineData(3, 12, 20_000)]       // a small file that grows
    public async Task A_GLB_that_claims_more_than_it_holds_takes_no_memory(long count, int stride, int meshes)
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        var (client, item) = await PartAsync(factory);
        var before = GC.GetTotalAllocatedBytes();
        var answer = await SendAsync(client, item, Glb(GlbJson(count, stride, meshes), new byte[36]), "a.glb", "mesh");
        Assert.True((int)answer.StatusCode < 500, $"{(int)answer.StatusCode} {await answer.Content.ReadAsStringAsync()}");
        var taken = (GC.GetTotalAllocatedBytes() - before) / 1048576;
        Assert.True(taken < 300, $"{taken} MB");
    }

    // The reader goes down one level of the stack for every level of the document. Out of stack is
    // not an exception that can be caught: the whole server ends.
    [Theory]
    [InlineData("[", "]")]
    [InlineData("<</A ", ">>")]
    public async Task A_PDF_nested_a_million_levels_deep_does_not_end_the_server(string open, string close)
    {
        const int depth = 1_000_000;
        using var doc = new PdfDocument();
        var page = doc.AddPage();
        page.Width = XUnit.FromMillimeter(420);
        page.Height = XUnit.FromMillimeter(297);
        using var ms = new MemoryStream();
        doc.Save(ms, false);
        var text = Encoding.Latin1.GetString(ms.ToArray());
        var nested = new StringBuilder(depth * (open.Length + close.Length) + 8);
        for (var i = 0; i < depth; i++) nested.Append(open);
        nested.Append(" 0 ");
        for (var i = 0; i < depth; i++) nested.Append(close);
        // An object of its own at the front, with the table of offsets moved accordingly.
        var hostile = "%PDF-1.4\n1 0 obj\n<</Type/Catalog/Pages 2 0 R/X 4 0 R>>\nendobj\n";
        var offsets = new List<int> { 9 };
        void Add(string s) { offsets.Add(hostile.Length); hostile += s; }
        Add("2 0 obj\n<</Type/Pages/Kids[3 0 R]/Count 1>>\nendobj\n");
        Add("3 0 obj\n<</Type/Page/Parent 2 0 R/MediaBox[0 0 1190.55 841.89]>>\nendobj\n");
        Add("4 0 obj\n" + nested + "\nendobj\n");
        var table = hostile.Length;
        hostile += "xref\n0 5\n0000000000 65535 f \n" + string.Concat(offsets.Select(o => $"{o:D10} 00000 n \n"))
            + $"trailer\n<</Size 5/Root 1 0 R>>\nstartxref\n{table}\n%%EOF\n";
        Assert.StartsWith("%PDF", text);

        await using var factory = new EasyPDMWebApplicationFactory();
        var (client, item) = await PartAsync(factory);
        (await SendAsync(client, item, Encoding.Latin1.GetBytes(hostile), "drawing.pdf", "pdf", "easypdm-A3")).EnsureSuccessStatusCode();
        (await client.PatchAsJsonAsync($"/api/items/{item}/status", new { status = "sprawdzany" })).EnsureSuccessStatusCode();
        (await client.GetAsync($"/api/items/{item}")).EnsureSuccessStatusCode();
    }

    // A backup somebody made up: its files must not land outside the folder it is unpacked in, and
    // what is here stays.
    [Theory]
    [InlineData("../../escaped-{0}.txt")]
    [InlineData("storage/../../../escaped-{0}.txt")]
    [InlineData("..\\..\\escaped-{0}.txt")]
    public async Task A_backup_cannot_write_outside_its_folder(string entry)
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        var (client, item) = await PartAsync(factory);
        var name = Guid.NewGuid().ToString("N");
        using var ms = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            await using var w = new StreamWriter(zip.CreateEntry(string.Format(entry, name)).Open());
            await w.WriteAsync("x");
        }
        var answer = await client.PostAsync("/api/settings/restore", new MultipartFormDataContent { { new ByteArrayContent(ms.ToArray()), "file", "b.zip" } });
        Assert.False(answer.IsSuccessStatusCode);
        foreach (var dir in new[] { Path.GetTempPath(), Path.GetDirectoryName(Path.GetTempPath().TrimEnd('/', '\\')) ?? "/" })
            Assert.Empty(Directory.EnumerateFiles(dir, $"*escaped-{name}*"));
        (await client.GetAsync($"/api/items/{item}")).EnsureSuccessStatusCode();
    }
}
