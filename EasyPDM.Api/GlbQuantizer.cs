using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;

// Makes the GLB of the 3D view (attachment role "mesh") smaller once, when it is uploaded, so that
// every add-on benefits without shipping its own compressor and every viewer downloads less.
//
// A CAD exporter writes positions and normals as 32-bit floats and indices as 32-bit integers:
// about 27 bytes per triangle. KHR_mesh_quantization -- part of glTF 2.0, read by three.js's
// GLTFLoader without any decoder -- lets them be 16-bit (positions) and 8-bit (normals), and indices
// 16-bit whenever a primitive has fewer than 65536 vertices. That roughly halves the file, and the
// smaller integers also gzip far better than floats (the download is gzipped, AttachmentEndpoints).
//
// Positions become normalized shorts in a mesh's own bounding cube: q = (p - centre) / halfSize,
// so 16 bits give halfSize / 32767 of resolution -- 5 µm on a 300 mm part. glTF puts the way back
// (p = centre + halfSize * q) into a node, and since a node's transform also moves its children, the
// mesh moves onto a new child node carrying only that transform; the original node keeps its own
// transform, children and any other node referring to the same mesh (instances of a repeated part)
// simply get a child of their own pointing at it.
//
// Anything this does not fully understand is left exactly as uploaded: an external buffer,
// another compression already applied, skins, morph targets, sparse accessors or extensions that
// may point into the binary chunk. Then it returns false and the original file stays.
static class GlbQuantizer
{
    const uint Magic = 0x46546C67;     // "glTF"
    const uint JsonChunk = 0x4E4F534A; // "JSON"
    const uint BinChunk = 0x004E4942;  // "BIN\0"

    const int Float = 5126, Byte = 5120, UnsignedByte = 5121, Short = 5122, UnsignedShort = 5123, UnsignedInt = 5125;

    // Extensions that change no binary layout this code relies on.
    static readonly string[] HarmlessExtensions = ["KHR_materials_", "KHR_texture_transform", "KHR_lights_punctual"];

    // The same mesh in fewer bytes, or null when it is best left as it is.
    public static byte[]? TryQuantize(byte[] original)
    {
        try
        {
            return Quantize(original) is { } quantized && quantized.Length < original.Length ? quantized : null;
        }
        catch (Exception e) when (e is InvalidDataException or FormatException or InvalidOperationException
                                     or ArgumentException or IndexOutOfRangeException or NullReferenceException
                                     or ArithmeticException or System.Text.Json.JsonException)
        {
            // A file that does not parse as this code expects is shown -- or not -- by the viewer as it
            // is; the upload must not fail because an optimisation could not be made.
            return null;
        }
    }

    public static byte[]? Quantize(byte[] glb)
    {
        var (json, bin) = Read(glb);
        if (bin is null) return null;

        if (json["extensionsUsed"] is JsonArray used)
            foreach (var e in used)
            {
                var name = e?.GetValue<string>() ?? "";
                if (!HarmlessExtensions.Any(name.StartsWith)) return null;
            }
        if (json["buffers"] is not JsonArray { Count: 1 } buffers || buffers[0]?["uri"] is not null) return null;
        if (json["skins"] is JsonArray { Count: > 0 }) return null;

        var accessors = json["accessors"]?.AsArray() ?? [];
        var views = json["bufferViews"]?.AsArray() ?? [];
        var meshes = json["meshes"]?.AsArray() ?? [];
        var nodes = json["nodes"]?.AsArray() ?? [];
        foreach (var a in accessors)
            if (a?["sparse"] is not null) return null;

        // Many meshes may point at the same few bytes: re-encoded for each, a small file would grow
        // without end. Past the original's size there is nothing to gain anyway.
        var output = new BinWriter(glb.Length);
        var newViews = new JsonArray();
        var newAccessors = new JsonArray();

        // Images stored in the binary chunk keep their bytes, in a view of their own.
        if (json["images"] is JsonArray images)
            foreach (var image in images)
                if (image?["bufferView"] is JsonNode v)
                {
                    var view = views[v.GetValue<int>()]!;
                    var bytes = Slice(bin, view);
                    image["bufferView"] = output.AddView(newViews, bytes, stride: null, target: null);
                }

        // Every accessor no primitive attribute is re-encoded for (texture coordinates, colours,
        // animation data) is copied, tightly packed; the cache keeps shared accessors shared.
        var copied = new Dictionary<int, int>();
        int Copy(int index)
        {
            if (copied.TryGetValue(index, out var done)) return done;
            var a = accessors[index]!;
            var bytes = Pack(bin, views, a, out var stride);
            var copy = (JsonObject)a.DeepClone();
            copy.Remove("byteOffset");
            copy["bufferView"] = output.AddView(newViews, bytes, stride, target: null);
            newAccessors.Add(copy);
            return copied[index] = newAccessors.Count - 1;
        }

        var meshTransforms = new Dictionary<int, (double[] Centre, double Half)>();
        for (var m = 0; m < meshes.Count; m++)
        {
            var primitives = meshes[m]?["primitives"]?.AsArray() ?? [];
            var lo = new[] { double.MaxValue, double.MaxValue, double.MaxValue };
            var hi = new[] { double.MinValue, double.MinValue, double.MinValue };
            foreach (var p in primitives)
            {
                if (p?["targets"] is not null || p?["extensions"] is not null) return null;
                if (p?["attributes"]?["POSITION"] is not JsonNode pos) continue;
                var values = ReadFloats(bin, views, accessors[pos.GetValue<int>()]!, 3);
                for (var i = 0; i < values.Length; i += 3)
                    for (var k = 0; k < 3; k++)
                    {
                        lo[k] = Math.Min(lo[k], values[i + k]);
                        hi[k] = Math.Max(hi[k], values[i + k]);
                    }
            }
            // A mesh without positions is something this does not know how to show either.
            if (lo[0] > hi[0]) return null;
            var centre = new[] { (lo[0] + hi[0]) / 2, (lo[1] + hi[1]) / 2, (lo[2] + hi[2]) / 2 };
            var half = Math.Max(Math.Max(hi[0] - lo[0], hi[1] - lo[1]), hi[2] - lo[2]) / 2;
            meshTransforms[m] = (centre, half > 0 ? half : 1);

            // Primitives of one mesh often share their vertices; they keep sharing the re-encoded ones.
            var encoded = new Dictionary<(string, int), int>();
            foreach (var p in primitives)
            {
                var attributes = p!["attributes"]!.AsObject();
                foreach (var (name, value) in attributes.ToList())
                {
                    var index = value!.GetValue<int>();
                    if (!encoded.TryGetValue((name, index), out var target))
                        encoded[(name, index)] = target = name switch
                        {
                            "POSITION" => AddPositions(output, newViews, newAccessors, ReadFloats(bin, views, accessors[index]!, 3), centre, meshTransforms[m].Half),
                            "NORMAL" => AddNormals(output, newViews, newAccessors, ReadFloats(bin, views, accessors[index]!, 3)),
                            _ => Copy(index),
                        };
                    attributes[name] = target;
                }
                if (p["indices"] is JsonNode ind)
                {
                    var vertexCount = attributes["POSITION"] is JsonNode np ? newAccessors[np.GetValue<int>()]!["count"]!.GetValue<int>() : int.MaxValue;
                    p["indices"] = AddIndices(output, newViews, newAccessors, ReadIndices(bin, views, accessors[ind.GetValue<int>()]!), vertexCount);
                }
            }
        }

        // Animation samplers and anything else pointing at accessors keep pointing at a copy.
        if (json["animations"] is JsonArray animations)
            foreach (var animation in animations)
                foreach (var sampler in animation?["samplers"]?.AsArray() ?? [])
                {
                    sampler!["input"] = Copy(sampler["input"]!.GetValue<int>());
                    sampler["output"] = Copy(sampler["output"]!.GetValue<int>());
                }

        // The way back from the quantized cube, on a child node of every node showing the mesh.
        var nodeCount = nodes.Count;
        for (var n = 0; n < nodeCount; n++)
        {
            var node = nodes[n]!.AsObject();
            if (node["mesh"] is not JsonNode mesh || !meshTransforms.TryGetValue(mesh.GetValue<int>(), out var t)) continue;
            if (node["weights"] is not null) return null;
            var child = new JsonObject
            {
                ["mesh"] = mesh.GetValue<int>(),
                ["translation"] = new JsonArray(t.Centre[0], t.Centre[1], t.Centre[2]),
                ["scale"] = new JsonArray(t.Half, t.Half, t.Half),
            };
            if (node["name"] is JsonNode name) child["name"] = name.GetValue<string>() + " (mesh)";
            node.Remove("mesh");
            nodes.Add(child);
            var children = node["children"] as JsonArray ?? new JsonArray();
            children.Add(nodes.Count - 1);
            node["children"] = children;
        }

        json["bufferViews"] = newViews;
        json["accessors"] = newAccessors;
        var binBytes = output.ToArray();
        buffers[0] = new JsonObject { ["byteLength"] = binBytes.Length };
        var usedList = json["extensionsUsed"] as JsonArray ?? new JsonArray();
        usedList.Add("KHR_mesh_quantization");
        json["extensionsUsed"] = usedList;
        var required = json["extensionsRequired"] as JsonArray ?? new JsonArray();
        required.Add("KHR_mesh_quantization");
        json["extensionsRequired"] = required;
        return Write(json, binBytes);
    }

    static int AddPositions(BinWriter output, JsonArray views, JsonArray accessors, float[] values, double[] centre, double half)
    {
        var count = values.Length / 3;
        var bytes = new byte[count * 8];
        var min = new[] { short.MaxValue, short.MaxValue, short.MaxValue };
        var max = new[] { short.MinValue, short.MinValue, short.MinValue };
        for (var i = 0; i < count; i++)
            for (var k = 0; k < 3; k++)
            {
                var q = (short)Math.Clamp(Math.Round((values[i * 3 + k] - centre[k]) / half * 32767), -32767, 32767);
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 8 + k * 2), q);
                min[k] = Math.Min(min[k], q);
                max[k] = Math.Max(max[k], q);
            }
        accessors.Add(new JsonObject
        {
            ["bufferView"] = output.AddView(views, bytes, stride: 8, target: 34962),
            ["componentType"] = Short,
            ["normalized"] = true,
            ["count"] = count,
            ["type"] = "VEC3",
            ["min"] = new JsonArray(min[0], min[1], min[2]),
            ["max"] = new JsonArray(max[0], max[1], max[2]),
        });
        return accessors.Count - 1;
    }

    static int AddNormals(BinWriter output, JsonArray views, JsonArray accessors, float[] values)
    {
        var count = values.Length / 3;
        var bytes = new byte[count * 4];
        for (var i = 0; i < count; i++)
        {
            double x = values[i * 3], y = values[i * 3 + 1], z = values[i * 3 + 2];
            var length = Math.Sqrt(x * x + y * y + z * z);
            if (length > 0) { x /= length; y /= length; z /= length; }
            bytes[i * 4] = (byte)(sbyte)Math.Round(x * 127);
            bytes[i * 4 + 1] = (byte)(sbyte)Math.Round(y * 127);
            bytes[i * 4 + 2] = (byte)(sbyte)Math.Round(z * 127);
        }
        accessors.Add(new JsonObject
        {
            ["bufferView"] = output.AddView(views, bytes, stride: 4, target: 34962),
            ["componentType"] = Byte,
            ["normalized"] = true,
            ["count"] = count,
            ["type"] = "VEC3",
        });
        return accessors.Count - 1;
    }

    static int AddIndices(BinWriter output, JsonArray views, JsonArray accessors, uint[] indices, int vertexCount)
    {
        var small = vertexCount <= ushort.MaxValue;
        var bytes = new byte[indices.Length * (small ? 2 : 4)];
        for (var i = 0; i < indices.Length; i++)
            if (small) BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), (ushort)indices[i]);
            else BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), indices[i]);
        accessors.Add(new JsonObject
        {
            ["bufferView"] = output.AddView(views, bytes, stride: null, target: 34963),
            ["componentType"] = small ? UnsignedShort : UnsignedInt,
            ["count"] = indices.Length,
            ["type"] = "SCALAR",
        });
        return accessors.Count - 1;
    }

    static int Components(string type) => type switch
    {
        "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT2" => 4, "MAT3" => 9, "MAT4" => 16,
        _ => throw new InvalidDataException($"accessor type {type}"),
    };

    static int ComponentSize(int componentType) => componentType switch
    {
        Byte or UnsignedByte => 1, Short or UnsignedShort => 2, UnsignedInt or Float => 4,
        _ => throw new InvalidDataException($"component type {componentType}"),
    };

    // Where an accessor's elements are, as (start of the first, distance between two, size of one).
    static (int Start, int Stride, int Size, int Count) Layout(int binLength, JsonArray views, JsonNode accessor)
    {
        var size = Components(accessor["type"]!.GetValue<string>()) * ComponentSize(accessor["componentType"]!.GetValue<int>());
        var count = accessor["count"]!.GetValue<int>();
        if (accessor["bufferView"] is not JsonNode v) throw new InvalidDataException("accessor without a buffer view");
        var view = views[v.GetValue<int>()]!;
        var start = (view["byteOffset"]?.GetValue<int>() ?? 0) + (accessor["byteOffset"]?.GetValue<int>() ?? 0);
        var stride = view["byteStride"]?.GetValue<int>() ?? size;
        // Looked at before any memory is taken for them: a few bytes of JSON can claim millions of
        // elements, all of them outside the file or, with no distance between them, the same one.
        if (count < 0 || start < 0 || stride < size || count > 0 && start + (long)(count - 1) * stride + size > binLength)
            throw new InvalidDataException("accessor outside the binary chunk");
        return (start, stride, size, count);
    }

    static float[] ReadFloats(byte[] bin, JsonArray views, JsonNode accessor, int components)
    {
        if (accessor["componentType"]!.GetValue<int>() != Float || Components(accessor["type"]!.GetValue<string>()) != components)
            throw new InvalidDataException("expected float vectors");
        var (start, stride, _, count) = Layout(bin.Length, views, accessor);
        var values = new float[count * components];
        for (var i = 0; i < count; i++)
            for (var k = 0; k < components; k++)
                values[i * components + k] = BinaryPrimitives.ReadSingleLittleEndian(bin.AsSpan(start + i * stride + k * 4));
        return values;
    }

    static uint[] ReadIndices(byte[] bin, JsonArray views, JsonNode accessor)
    {
        var type = accessor["componentType"]!.GetValue<int>();
        var (start, stride, size, count) = Layout(bin.Length, views, accessor);
        var values = new uint[count];
        for (var i = 0; i < count; i++)
        {
            var at = bin.AsSpan(start + i * stride);
            values[i] = type switch
            {
                UnsignedByte => at[0],
                UnsignedShort => BinaryPrimitives.ReadUInt16LittleEndian(at),
                UnsignedInt => BinaryPrimitives.ReadUInt32LittleEndian(at),
                _ => throw new InvalidDataException("index type"),
            };
        }
        _ = size;
        return values;
    }

    // An accessor's elements, tightly packed (each padded to 4 bytes when it is a vertex attribute,
    // as glTF requires of a stride).
    static byte[] Pack(byte[] bin, JsonArray views, JsonNode accessor, out int? stride)
    {
        var (start, sourceStride, size, count) = Layout(bin.Length, views, accessor);
        var padded = (size + 3) & ~3;
        stride = padded != size || sourceStride != size ? padded : null;
        var target = stride ?? size;
        var bytes = new byte[count * target];
        for (var i = 0; i < count; i++)
            Array.Copy(bin, start + i * sourceStride, bytes, i * target, size);
        return bytes;
    }

    static byte[] Slice(byte[] bin, JsonNode view)
    {
        var offset = view["byteOffset"]?.GetValue<int>() ?? 0;
        var length = view["byteLength"]!.GetValue<int>();
        return bin.AsSpan(offset, length).ToArray();
    }

    static (JsonObject Json, byte[]? Bin) Read(byte[] glb)
    {
        if (glb.Length < 20 || BinaryPrimitives.ReadUInt32LittleEndian(glb) != Magic || BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(4)) != 2)
            throw new InvalidDataException("not a glTF 2.0 binary");
        var jsonLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(12));
        if (BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(16)) != JsonChunk)
            throw new InvalidDataException("first chunk is not JSON");
        var json = JsonNode.Parse(Encoding.UTF8.GetString(glb, 20, jsonLength))!.AsObject();
        var at = 20 + jsonLength;
        if (at + 8 > glb.Length) return (json, null);
        var binLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(at));
        if (BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(at + 4)) != BinChunk) return (json, null);
        return (json, glb.AsSpan(at + 8, binLength).ToArray());
    }

    // A GLB from its JSON and binary chunk (StlToGlb builds its file with it).
    public static byte[] Pack(JsonObject json, byte[] bin) => Write(json, bin);

    static byte[] Write(JsonObject json, byte[] bin)
    {
        var text = Encoding.UTF8.GetBytes(json.ToJsonString());
        var jsonPadded = (text.Length + 3) & ~3;
        var binPadded = (bin.Length + 3) & ~3;
        var total = 12 + 8 + jsonPadded + 8 + binPadded;
        var glb = new byte[total];
        BinaryPrimitives.WriteUInt32LittleEndian(glb, Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(4), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(8), (uint)total);
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(12), (uint)jsonPadded);
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(16), JsonChunk);
        text.CopyTo(glb, 20);
        for (var i = 20 + text.Length; i < 20 + jsonPadded; i++) glb[i] = 0x20;
        var at = 20 + jsonPadded;
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(at), (uint)binPadded);
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(at + 4), BinChunk);
        bin.CopyTo(glb, at + 8);
        return glb;
    }

    sealed class BinWriter(int limit)
    {
        readonly MemoryStream _stream = new();

        public int AddView(JsonArray views, byte[] bytes, int? stride, int? target)
        {
            if (_stream.Length + bytes.Length > limit) throw new InvalidDataException("larger than the original");
            while (_stream.Length % 4 != 0) _stream.WriteByte(0);
            var view = new JsonObject { ["buffer"] = 0, ["byteOffset"] = (int)_stream.Length, ["byteLength"] = bytes.Length };
            if (stride is int s) view["byteStride"] = s;
            if (target is int t) view["target"] = t;
            _stream.Write(bytes);
            views.Add(view);
            return views.Count - 1;
        }

        public byte[] ToArray() => _stream.ToArray();
    }
}
