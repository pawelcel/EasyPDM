using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

// Turns an STL into the GLB the 3D view reads (attachment role "mesh"). A CAD program that can
// save STL but not glTF -- SolidWorks through its plain Save As, the way its macro already saves
// STEP and PNG -- sends the STL, and the server converts it once on upload, so the add-on needs
// no mesh writer of its own and nobody's browser ever sees the STL.
//
// STL is a soup of triangles with one flat normal each, and its vertices are not shared. Drawn
// like that, a cylinder looks faceted. So the vertices are welded by position, and each corner
// gets the mean of the neighbouring faces' normals that lie within CreaseAngle of its own face:
// curved surfaces shade round, while the edge between two faces meeting at a sharp angle (a
// box's edge) stays sharp, as in CAD. Both binary and ASCII STL are read; the facet normals
// in the file are ignored and computed from the vertices, as exporters disagree on them.
//
// Units are what the exporter wrote (SolidWorks: its STL export setting, usually millimetres);
// the viewer fits the camera to the model, so only the proportions matter.
static class StlToGlb
{
    private const double CreaseAngleDegrees = 30;

    public static bool LooksLikeStl(string fileName) =>
        string.Equals(Path.GetExtension(fileName), ".stl", StringComparison.OrdinalIgnoreCase);

    // Above this many triangles in one point their directions are grouped (Build).
    private const int CrowdedPoint = 256;

    // The GLB, or null when the file holds no triangles this can read.
    public static byte[]? Convert(byte[] stl)
    {
        var triangles = ReadBinary(stl) ?? ReadAscii(stl);
        if (triangles is null || triangles.Count == 0) return null;
        // Not a number, infinity, or so far away that the distances are: no model, and no JSON either.
        if (triangles.Any(t => t.Any(v => !(Math.Abs(v) <= 1e18f)))) return null;
        return Build(triangles);
    }

    private static List<float[]>? ReadBinary(byte[] data)
    {
        if (data.Length < 84) return null;
        var count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(80));
        // A binary STL is exactly its header, the count and 50 bytes per triangle; an ASCII one
        // that happens to start with "solid" fails this test.
        if (84L + 50L * count != data.Length) return null;
        var list = new List<float[]>((int)count);
        for (var i = 0; i < count; i++)
        {
            var t = new float[9];
            var at = 84 + i * 50 + 12;   // skip the stored normal
            for (var k = 0; k < 9; k++) t[k] = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(at + k * 4));
            list.Add(t);
        }
        return list;
    }

    private static List<float[]>? ReadAscii(byte[] data)
    {
        var text = Encoding.ASCII.GetString(data);
        if (!text.TrimStart().StartsWith("solid", StringComparison.OrdinalIgnoreCase)) return null;
        var list = new List<float[]>();
        var corner = new List<float>(9);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("vertex", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4) return null;
            for (var k = 1; k <= 3; k++)
            {
                if (!float.TryParse(parts[k], NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return null;
                corner.Add(v);
            }
            if (corner.Count == 9)
            {
                list.Add(corner.ToArray());
                corner.Clear();
            }
        }
        return list;
    }

    private static byte[] Build(List<float[]> triangles)
    {
        // Weld positions closer than a millionth of the model's size.
        float[] lo = [float.MaxValue, float.MaxValue, float.MaxValue], hi = [float.MinValue, float.MinValue, float.MinValue];
        foreach (var t in triangles)
            for (var c = 0; c < 3; c++)
                for (var k = 0; k < 3; k++)
                {
                    lo[k] = Math.Min(lo[k], t[c * 3 + k]);
                    hi[k] = Math.Max(hi[k], t[c * 3 + k]);
                }
        var size = Math.Max(Math.Max(hi[0] - lo[0], hi[1] - lo[1]), hi[2] - lo[2]);
        var cell = size > 0 ? size * 1e-6 : 1e-6;

        var welded = new Dictionary<(long, long, long), int>();
        var points = new List<(float X, float Y, float Z)>();
        var faceCorners = new int[triangles.Count * 3];
        var faceNormals = new (double X, double Y, double Z)[triangles.Count];
        for (var f = 0; f < triangles.Count; f++)
        {
            var t = triangles[f];
            for (var c = 0; c < 3; c++)
            {
                var key = ((long)Math.Round(t[c * 3] / cell), (long)Math.Round(t[c * 3 + 1] / cell), (long)Math.Round(t[c * 3 + 2] / cell));
                if (!welded.TryGetValue(key, out var index))
                {
                    welded[key] = index = points.Count;
                    points.Add((t[c * 3], t[c * 3 + 1], t[c * 3 + 2]));
                }
                faceCorners[f * 3 + c] = index;
            }
            // Area-weighted (not normalised): a sliver contributes little to a corner's normal.
            double ux = t[3] - t[0], uy = t[4] - t[1], uz = t[5] - t[2];
            double vx = t[6] - t[0], vy = t[7] - t[1], vz = t[8] - t[2];
            faceNormals[f] = (uy * vz - uz * vy, uz * vx - ux * vz, ux * vy - uy * vx);
        }

        var facesAt = new List<int>[points.Count];
        for (var f = 0; f < triangles.Count; f++)
            for (var c = 0; c < 3; c++)
                (facesAt[faceCorners[f * 3 + c]] ??= []).Add(f);

        var cosCrease = Math.Cos(CreaseAngleDegrees * Math.PI / 180);
        static (double, double, double) Unit((double X, double Y, double Z) n)
        {
            var l = Math.Sqrt(n.X * n.X + n.Y * n.Y + n.Z * n.Z);
            return l > 0 ? (n.X / l, n.Y / l, n.Z / l) : (0, 0, 1);
        }

        // At the tip of a cone every triangle meets every other, and comparing each with all takes
        // the square of their number: a 5 MB file kept the server busy for minutes. In such a point
        // the triangles facing nearly the same way (within about 10 degrees) count as one direction,
        // and each direction is compared once.
        var directions = new Dictionary<int, Dictionary<(int, int, int), (double X, double Y, double Z)>>();
        var smoothed = new Dictionary<(int, (int, int, int)), (double, double, double)>();
        static (int, int, int) Direction((double X, double Y, double Z) n) =>
            ((int)Math.Round(n.X * 5), (int)Math.Round(n.Y * 5), (int)Math.Round(n.Z * 5));
        (double, double, double) Crowded(int point, (double, double, double) own)
        {
            var direction = Direction(own);
            if (smoothed.TryGetValue((point, direction), out var known)) return known;
            if (!directions.TryGetValue(point, out var here))
            {
                directions[point] = here = [];
                foreach (var g in facesAt[point])
                {
                    var key = Direction(Unit(faceNormals[g]));
                    var sum = here.GetValueOrDefault(key);
                    here[key] = (sum.X + faceNormals[g].X, sum.Y + faceNormals[g].Y, sum.Z + faceNormals[g].Z);
                }
            }
            var mine = Unit(here[direction]);
            double x = 0, y = 0, z = 0;
            foreach (var sum in here.Values)
            {
                var other = Unit(sum);
                if (mine.Item1 * other.Item1 + mine.Item2 * other.Item2 + mine.Item3 * other.Item3 < cosCrease) continue;
                (x, y, z) = (x + sum.X, y + sum.Y, z + sum.Z);
            }
            return smoothed[(point, direction)] = Unit((x, y, z));
        }

        var vertices = new Dictionary<(int, short, short, short), uint>();
        var positions = new List<float>();
        var normals = new List<float>();
        var indices = new uint[triangles.Count * 3];
        for (var f = 0; f < triangles.Count; f++)
        {
            var own = Unit(faceNormals[f]);
            for (var c = 0; c < 3; c++)
            {
                var p = faceCorners[f * 3 + c];
                double sx = 0, sy = 0, sz = 0;
                var crowded = facesAt[p].Count > CrowdedPoint;
                if (!crowded) foreach (var g in facesAt[p])
                {
                    var other = Unit(faceNormals[g]);
                    if (own.Item1 * other.Item1 + own.Item2 * other.Item2 + own.Item3 * other.Item3 < cosCrease) continue;
                    sx += faceNormals[g].X;
                    sy += faceNormals[g].Y;
                    sz += faceNormals[g].Z;
                }
                var n = crowded ? Crowded(p, own) : Unit((sx, sy, sz));
                // Corners with the same position and (nearly) the same normal share a vertex.
                var key = (p, (short)Math.Round(n.Item1 * 1000), (short)Math.Round(n.Item2 * 1000), (short)Math.Round(n.Item3 * 1000));
                if (!vertices.TryGetValue(key, out var v))
                {
                    vertices[key] = v = (uint)(positions.Count / 3);
                    positions.AddRange([points[p].X, points[p].Y, points[p].Z]);
                    normals.AddRange([(float)n.Item1, (float)n.Item2, (float)n.Item3]);
                }
                indices[f * 3 + c] = v;
            }
        }

        var bin = new MemoryStream();
        void Floats(List<float> values)
        {
            var bytes = new byte[values.Count * 4];
            for (var i = 0; i < values.Count; i++) BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4), values[i]);
            bin.Write(bytes);
        }
        Floats(positions);
        var normalsAt = (int)bin.Length;
        Floats(normals);
        var indicesAt = (int)bin.Length;
        var indexBytes = new byte[indices.Length * 4];
        for (var i = 0; i < indices.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(indexBytes.AsSpan(i * 4), indices[i]);
        bin.Write(indexBytes);

        var count = positions.Count / 3;
        var json = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = "EasyPDM (from STL)" },
            ["scene"] = 0,
            ["scenes"] = new JsonArray(new JsonObject { ["nodes"] = new JsonArray(0) }),
            ["nodes"] = new JsonArray(new JsonObject { ["mesh"] = 0 }),
            ["materials"] = new JsonArray(new JsonObject
            {
                ["pbrMetallicRoughness"] = new JsonObject
                {
                    ["baseColorFactor"] = new JsonArray(0.8, 0.82, 0.85, 1.0), ["metallicFactor"] = 0.1, ["roughnessFactor"] = 0.6,
                },
            }),
            ["meshes"] = new JsonArray(new JsonObject
            {
                ["primitives"] = new JsonArray(new JsonObject
                {
                    ["attributes"] = new JsonObject { ["POSITION"] = 0, ["NORMAL"] = 1 }, ["indices"] = 2, ["material"] = 0,
                }),
            }),
            ["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = (int)bin.Length }),
            ["bufferViews"] = new JsonArray(
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = 0, ["byteLength"] = normalsAt, ["target"] = 34962 },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = normalsAt, ["byteLength"] = indicesAt - normalsAt, ["target"] = 34962 },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = indicesAt, ["byteLength"] = (int)bin.Length - indicesAt, ["target"] = 34963 }),
            ["accessors"] = new JsonArray(
                new JsonObject
                {
                    ["bufferView"] = 0, ["componentType"] = 5126, ["count"] = count, ["type"] = "VEC3",
                    ["min"] = new JsonArray(lo[0], lo[1], lo[2]), ["max"] = new JsonArray(hi[0], hi[1], hi[2]),
                },
                new JsonObject { ["bufferView"] = 1, ["componentType"] = 5126, ["count"] = count, ["type"] = "VEC3" },
                new JsonObject { ["bufferView"] = 2, ["componentType"] = 5125, ["count"] = indices.Length, ["type"] = "SCALAR" }),
        };
        return GlbQuantizer.Pack(json, bin.ToArray());
    }
}
