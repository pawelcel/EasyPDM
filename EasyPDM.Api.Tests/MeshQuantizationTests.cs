using System.Buffers.Binary;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EasyPDM.Api.Tests;

// The GLB of the 3D view is made smaller on upload (GlbQuantizer.cs) and sent gzipped. What has to
// hold: the file shrinks, it says it needs KHR_mesh_quantization, every vertex comes back where it
// was to within the quantization step, and a client asking for gzip gets gzip.
[Collection("EasyPDM database")]
public class MeshQuantizationTests
{
    // A 200 x 100 x 50 mm box away from the origin, as a CAD exporter writes it: float positions
    // and normals, 32-bit indices, one node with its own translation.
    static (byte[] Glb, float[] Positions) Box()
    {
        float[] lo = [100, 20, -5], hi = [300, 120, 45];
        var positions = new List<float>();
        var normals = new List<float>();
        var indices = new List<uint>();
        for (var axis = 0; axis < 3; axis++)
            foreach (var side in new[] { 0, 1 })
            {
                var start = (uint)(positions.Count / 3);
                int u = (axis + 1) % 3, v = (axis + 2) % 3;
                foreach (var (a, b) in new[] { (0, 0), (1, 0), (1, 1), (0, 1) })
                {
                    var p = new float[3];
                    p[axis] = side == 0 ? lo[axis] : hi[axis];
                    p[u] = a == 0 ? lo[u] : hi[u];
                    p[v] = b == 0 ? lo[v] : hi[v];
                    positions.AddRange(p);
                    var n = new float[3];
                    n[axis] = side == 0 ? -1 : 1;
                    normals.AddRange(n);
                }
                indices.AddRange([start, start + 1, start + 2, start, start + 2, start + 3]);
            }

        var bin = new MemoryStream();
        void Floats(IEnumerable<float> values) { foreach (var f in values) { var b = new byte[4]; BinaryPrimitives.WriteSingleLittleEndian(b, f); bin.Write(b); } }
        Floats(positions);
        var normalsAt = (int)bin.Length;
        Floats(normals);
        var indicesAt = (int)bin.Length;
        foreach (var i in indices) { var b = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, i); bin.Write(b); }
        var count = positions.Count / 3;
        var json = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0" },
            ["scene"] = 0,
            ["scenes"] = new JsonArray(new JsonObject { ["nodes"] = new JsonArray(0) }),
            ["nodes"] = new JsonArray(new JsonObject { ["mesh"] = 0, ["translation"] = new JsonArray(10, 0, 0) }),
            ["meshes"] = new JsonArray(new JsonObject
            {
                ["primitives"] = new JsonArray(new JsonObject
                {
                    ["attributes"] = new JsonObject { ["POSITION"] = 0, ["NORMAL"] = 1 },
                    ["indices"] = 2,
                }),
            }),
            ["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = (int)bin.Length }),
            ["bufferViews"] = new JsonArray(
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = 0, ["byteLength"] = normalsAt },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = normalsAt, ["byteLength"] = indicesAt - normalsAt },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = indicesAt, ["byteLength"] = (int)bin.Length - indicesAt }),
            ["accessors"] = new JsonArray(
                new JsonObject { ["bufferView"] = 0, ["componentType"] = 5126, ["count"] = count, ["type"] = "VEC3",
                    ["min"] = new JsonArray(lo[0], lo[1], lo[2]), ["max"] = new JsonArray(hi[0], hi[1], hi[2]) },
                new JsonObject { ["bufferView"] = 1, ["componentType"] = 5126, ["count"] = count, ["type"] = "VEC3" },
                new JsonObject { ["bufferView"] = 2, ["componentType"] = 5125, ["count"] = indices.Count, ["type"] = "SCALAR" }),
        };
        return (Pack(json, bin.ToArray()), positions.ToArray());
    }

    static byte[] Pack(JsonObject json, byte[] bin)
    {
        var text = Encoding.UTF8.GetBytes(json.ToJsonString());
        var jl = (text.Length + 3) & ~3;
        var bl = (bin.Length + 3) & ~3;
        var glb = new byte[28 + jl + bl];
        BinaryPrimitives.WriteUInt32LittleEndian(glb, 0x46546C67);
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(4), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(8), (uint)glb.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(12), (uint)jl);
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(16), 0x4E4F534A);
        text.CopyTo(glb, 20);
        for (var i = 20 + text.Length; i < 20 + jl; i++) glb[i] = 0x20;
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(20 + jl), (uint)bl);
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(24 + jl), 0x004E4942);
        bin.CopyTo(glb, 28 + jl);
        return glb;
    }

    static async Task<(HttpClient Client, EasyPDMWebApplicationFactory Factory, Guid ItemId)> PartAsync()
    {
        var factory = new EasyPDMWebApplicationFactory();
        var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        var projectId = await client.CreateProjectAsync($"Mesh {Guid.NewGuid()}");
        var response = await client.PostAsJsonAsync($"/api/projects/{projectId}/nodes", new
        {
            name = $"Box {Guid.NewGuid()}", itemType = "part", properties = new { rodzaj = "Wykonywana" }, parentId = (Guid?)null,
        });
        response.EnsureSuccessStatusCode();
        return (client, factory, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
    }

    static async Task<Guid> UploadMeshAsync(HttpClient client, Guid itemId, byte[] glb)
    {
        using var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(glb), "file", "box.glb" },
            { new StringContent("mesh"), "role" },
        };
        var response = await client.PostAsync($"/api/items/{itemId}/attachments", form);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task An_uploaded_mesh_is_quantized_and_its_vertices_stay_in_place()
    {
        var (client, factory, itemId) = await PartAsync();
        await using var _ = factory;
        using var __ = client;
        var (glb, positions) = Box();

        var id = await UploadMeshAsync(client, itemId, glb);
        var stored = await client.GetByteArrayAsync($"/api/attachments/{id}/file");

        Assert.True(stored.Length < glb.Length, $"{stored.Length} bytes stored for {glb.Length} sent");
        var jsonLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(stored.AsSpan(12));
        var json = JsonNode.Parse(Encoding.UTF8.GetString(stored, 20, jsonLength))!;
        var bin = stored.AsSpan(28 + jsonLength).ToArray();
        Assert.Contains("KHR_mesh_quantization", json["extensionsRequired"]!.AsArray().Select(e => e!.GetValue<string>()));

        // The original node keeps its translation; the mesh sits on a child that undoes the
        // quantization. World position = node translation + child translation + child scale * q.
        var nodes = json["nodes"]!.AsArray();
        Assert.Null(nodes[0]!["mesh"]);
        var child = nodes[nodes[0]!["children"]![0]!.GetValue<int>()]!;
        var t = child["translation"]!.AsArray().Select(x => x!.GetValue<double>()).ToArray();
        var s = child["scale"]![0]!.GetValue<double>();
        var accessor = json["accessors"]![json["meshes"]![0]!["primitives"]![0]!["attributes"]!["POSITION"]!.GetValue<int>()]!;
        Assert.Equal(5122, accessor["componentType"]!.GetValue<int>());
        var view = json["bufferViews"]![accessor["bufferView"]!.GetValue<int>()]!;
        var offset = view["byteOffset"]!.GetValue<int>();
        var stride = view["byteStride"]!.GetValue<int>();
        var tolerance = s / 32767 + 1e-6;
        for (var i = 0; i < positions.Length / 3; i++)
            for (var k = 0; k < 3; k++)
            {
                var q = BinaryPrimitives.ReadInt16LittleEndian(bin.AsSpan(offset + i * stride + k * 2)) / 32767.0;
                Assert.InRange(t[k] + s * q, positions[i * 3 + k] - tolerance, positions[i * 3 + k] + tolerance);
            }
    }

    [Fact]
    public async Task A_mesh_goes_out_gzipped_to_a_client_that_asks_for_it()
    {
        var (client, factory, itemId) = await PartAsync();
        await using var _ = factory;
        using var __ = client;
        var id = await UploadMeshAsync(client, itemId, Box().Glb);
        var plain = await client.GetByteArrayAsync($"/api/attachments/{id}/file");

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/attachments/{id}/file");
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        Assert.Contains("gzip", response.Content.Headers.ContentEncoding);
        await using var gzip = new GZipStream(await response.Content.ReadAsStreamAsync(), CompressionMode.Decompress);
        var unpacked = new MemoryStream();
        await gzip.CopyToAsync(unpacked);
        Assert.Equal(plain, unpacked.ToArray());
    }

    [Fact]
    public async Task A_file_that_is_not_a_proper_GLB_is_kept_as_sent()
    {
        var (client, factory, itemId) = await PartAsync();
        await using var _ = factory;
        using var __ = client;
        var junk = Encoding.UTF8.GetBytes("not a glb at all, but named like one");

        var id = await UploadMeshAsync(client, itemId, junk);

        Assert.Equal(junk, await client.GetByteArrayAsync($"/api/attachments/{id}/file"));
    }

    // A 10 mm cube as an STL: 12 triangles, each corner written out on its own.
    static byte[] CubeStl(bool binary)
    {
        float[][] v = [[0, 0, 0], [10, 0, 0], [10, 10, 0], [0, 10, 0], [0, 0, 10], [10, 0, 10], [10, 10, 10], [0, 10, 10]];
        int[][] faces = [[0, 2, 1], [0, 3, 2], [4, 5, 6], [4, 6, 7], [0, 1, 5], [0, 5, 4], [1, 2, 6], [1, 6, 5], [2, 3, 7], [2, 7, 6], [3, 0, 4], [3, 4, 7]];
        if (!binary)
        {
            var text = new StringBuilder("solid cube\n");
            foreach (var f in faces)
            {
                text.Append("facet normal 0 0 0\nouter loop\n");
                foreach (var c in f) text.Append(FormattableString.Invariant($"vertex {v[c][0]} {v[c][1]} {v[c][2]}\n"));
                text.Append("endloop\nendfacet\n");
            }
            return Encoding.ASCII.GetBytes(text.Append("endsolid cube\n").ToString());
        }
        var data = new byte[84 + 50 * faces.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(80), (uint)faces.Length);
        for (var i = 0; i < faces.Length; i++)
            for (var c = 0; c < 3; c++)
                for (var k = 0; k < 3; k++)
                    BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(84 + i * 50 + 12 + c * 12 + k * 4), v[faces[i][c]][k]);
        return data;
    }

    // SolidWorks saves STL, not glTF: the server turns an STL "mesh" into the GLB the viewer
    // reads, welding its corners so a box keeps sharp edges (three normals at each corner, 24
    // vertices) instead of 36 loose ones, and stores it under the .glb name.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_STL_mesh_is_stored_as_a_GLB(bool binary)
    {
        var (client, factory, itemId) = await PartAsync();
        await using var _ = factory;
        using var __ = client;
        using var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(CubeStl(binary)), "file", "3(Cube).A.stl" },
            { new StringContent("mesh"), "role" },
        };
        var response = await client.PostAsync($"/api/items/{itemId}/attachments", form);
        response.EnsureSuccessStatusCode();
        var created = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("3(Cube).A.glb", created.GetProperty("fileName").GetString());

        var glb = await client.GetByteArrayAsync($"/api/attachments/{created.GetProperty("id").GetGuid()}/file");
        Assert.Equal(0x46546C67u, BinaryPrimitives.ReadUInt32LittleEndian(glb));
        var jsonLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(12));
        var json = JsonNode.Parse(Encoding.UTF8.GetString(glb, 20, jsonLength))!;
        var primitive = json["meshes"]![0]!["primitives"]![0]!;
        Assert.Equal(24, json["accessors"]![primitive["attributes"]!["POSITION"]!.GetValue<int>()]!["count"]!.GetValue<int>());
        Assert.Equal(36, json["accessors"]![primitive["indices"]!.GetValue<int>()]!["count"]!.GetValue<int>());
    }
}
