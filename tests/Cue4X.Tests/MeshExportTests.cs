using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public sealed class MeshExportTests(CliHost host) : CliTestBase(host)
{
    [Fact]
    public async Task MeshExportDiscovery()
    {
        var schema = JsonLine(await Success("schema", "export"));
        var help = await Success("help", "export");
        Assert.Contains("--nanite", help);
        Assert.Contains("--nanite", schema.ToString());
        Assert.Contains("--lod", help);
        Assert.Contains("--morph-targets", help);
        Assert.Contains("--morph-targets", schema.ToString());
        Assert.Contains("--sockets", help);
        Assert.Contains("--sockets", schema.ToString());
        Assert.Contains("LandscapeComponent", help);
        Assert.Contains("LandscapeComponent", schema.ToString());
        Assert.Contains("World", help);
        Assert.Contains("BlueprintGeneratedClass", help);
        Assert.Contains("mesh for World", schema.ToString());
        foreach (var format in new[] { "abc", "glb", "psk", "pskx", "uemodel", "usda" })
        {
            Assert.Contains(format, schema.GetProperty("conversions").EnumerateArray().Select(value => value.GetString()));
            Assert.Contains(format, help);
        }
    }

    [Theory]
    [InlineData("UE5_8", true)]
    [InlineData("UE6_0", false)]
    public async Task NaniteGeometry(string version, bool independent)
    {
        var directory = Directory.CreateTempSubdirectory();
        var profile = Path.Combine(directory.FullName, "demo.json");
        var config = directory.CreateSubdirectory("config").FullName;
        var root = directory.CreateSubdirectory("data");
        var fixture = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../../external/CUE4Parse/CUE4Parse.Tests/Fixtures", version, "IoStore/Tagged"));

        async Task<JsonElement> Read(params string[] args)
        {
            var result = await Run(independent ? [.. args, "--no-daemon"] : args, directory.FullName, config, profile);
            Assert.Equal(0, result.Exit);
            Assert.Empty(result.Stderr);
            return JsonLine(result.Stdout).GetProperty("items");
        }

        static void Geometry(JsonElement item, int triangles, int vertices)
        {
            using var reader = new BinaryReader(File.OpenRead(item.GetProperty("path").GetString()!));
            Assert.Equal(0x46546C67u, reader.ReadUInt32());
            reader.BaseStream.Position = 12;
            var length = reader.ReadInt32();
            Assert.Equal(0x4E4F534Au, reader.ReadUInt32());
            using var json = JsonDocument.Parse(reader.ReadBytes(length));
            var glb = json.RootElement;
            var primitive = Assert.Single(Assert.Single(glb.GetProperty("meshes").EnumerateArray()).GetProperty("primitives").EnumerateArray());
            var accessors = glb.GetProperty("accessors");
            Assert.Equal(0, primitive.GetProperty("material").GetInt32());
            Assert.Equal(triangles * 3, accessors[primitive.GetProperty("indices").GetInt32()].GetProperty("count").GetInt32());
            Assert.Equal(vertices, accessors[primitive.GetProperty("attributes").GetProperty("POSITION").GetInt32()].GetProperty("count").GetInt32());
        }

        try
        {
            File.WriteAllText(profile, JsonSerializer.Serialize(new { game = "GAME_" + version, root = "data" }));
            foreach (var file in Directory.GetFiles(fixture, "global.*").Concat(Directory.GetFiles(Path.Combine(fixture, "Uncompressed"))))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));
            var package = (await Read("search", "SM_Nanite"))[0].GetProperty("id").GetString()!;
            var mesh = (await Read("inspect", package)).EnumerateArray().Single(row => row.GetProperty("type").GetString() == "StaticMesh")
                .GetProperty("id").GetString()!;
            string[] args = ["export", mesh, "--format", "glb", "--output", "out", "--overwrite"];
            Geometry((await Read(args))[0], 2042, 1083);
            var first = (await Read([.. args, "--nanite", "first", "--lod", "all"]))[0].GetProperty("artifacts");
            Assert.Equal(2, first.GetArrayLength());
            Geometry(first[0], 2048, 1089);
            Geometry(first[1], 2042, 1083);
            Geometry((await Read([.. args, "--nanite", "none"]))[0], 2042, 1083);
            var last = (await Read([.. args, "--nanite", "last", "--lod", "0"]))[0].GetProperty("artifacts");
            Assert.Equal(2, last.GetArrayLength());
            Assert.Equal("nanite", last[1].GetProperty("role").GetString());
            Geometry(last[0], 2042, 1083);
            Geometry(last[1], 2048, 1089);
            Geometry((await Read([.. args, "--nanite", "only"]))[0], 2048, 1089);
            string[] missing = [.. args, "--nanite", "first", "--lod", "99"];
            var failure = await Run(independent ? [.. missing, "--no-daemon"] : missing, directory.FullName, config, profile);
            Assert.Equal(3, failure.Exit);
            Assert.Empty(failure.Stdout);
            Assert.Equal("not_found", JsonLine(failure.Stderr).GetProperty("code").GetString());
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExportMesh(bool independent)
    {
        var directory = Directory.CreateTempSubdirectory();
        var profile = Path.Combine(directory.FullName, "demo.json");
        var config = directory.CreateSubdirectory("config").FullName;
        var root = directory.CreateSubdirectory("data");
        async Task<JsonElement> Check(int exit, string? code, params string[] args)
        {
            var result = await Run(independent ? [.. args, "--no-daemon"] : args, directory.FullName, config, profile);
            Assert.True(result.Exit == exit, result.Stderr);
            if (code == null) Assert.Empty(result.Stderr);
            else Assert.Equal(code, JsonLine(result.Stderr).GetProperty("code").GetString());
            if (exit is 0 or 6) return JsonLine(result.Stdout).GetProperty("items");
            Assert.Empty(result.Stdout);
            return default;
        }
        async Task<string> ObjectId(string name)
        {
            var package = (await Check(0, null, "search", name))[0].GetProperty("id").GetString()!;
            return (await Check(0, null, "inspect", package))[0].GetProperty("id").GetString()!;
        }

        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "meshes", "Meshes.pak"),
                Path.Combine(root.FullName, "Meshes.pak"));
            var package = (await Check(0, null, "search", "Triangle"))[0].GetProperty("id").GetString()!;
            var mesh = (await Check(0, null, "inspect", package))[1].GetProperty("id").GetString()!;
            var rig = await ObjectId("Rig");
            var other = await ObjectId("Other");
            string[] options = ["--format", "glb", "--output", "out"];
            var rows = await Check(0, null, ["export", mesh, ..options]);
            VerifyTriangle(rows[0], skinned: false);
            await Check(5, "unsupported", ["export", mesh, ..options, "--nanite", "only"]);
            await Check(2, "invalid_argument", ["export", mesh, ..options, "--nanite", "only", "--lod", "all"]);
            await Check(2, "invalid_argument", ["export", rig, ..options, "--nanite", "last"]);
            await Check(2, "invalid_argument", ["export", mesh, ..options, "--sockets"]);
            await Check(5, "unsupported", "export", mesh, "--format", "uemodel", "--sockets", "--output", "static");
            var empty = await Check(0, null, "export", mesh, "--format", "pskx", "--sockets", "--output", "empty");
            Assert.DoesNotContain("SKELSOCK", System.Text.Encoding.ASCII.GetString(
                File.ReadAllBytes(empty[0].GetProperty("path").GetString()!)));
            var retry = await Check(6, "partial", ["export", mesh, rig, ..options]);
            Assert.Equal("output_exists", retry[0].GetProperty("code").GetString());
            VerifyTriangle(retry[1], skinned: true);
            await Check(2, "invalid_argument", ["export", mesh, ..options, "--quality", "80"]);
            await Check(2, "invalid_argument", ["export", package, ..options]);
            await Check(3, "not_found", ["export", mesh[..^1] + "2", ..options]);
            await Check(2, "invalid_argument", "export", mesh, "--format", "glb", "--output", "out/../data");
            await Check(4, "output_exists", ["export", mesh, ..options]);
            await Check(5, "unsupported", ["export", other, ..options]);
            await Check(2, "invalid_argument", "export", mesh, mesh[..^1] + "0", "--format", "glb", "--output", "conflict");
            Assert.False(Directory.Exists(Path.Combine(directory.FullName, "conflict")));
            var mixed = await Check(6, "partial", ["export", other, mesh, ..options, "--overwrite"]);
            Assert.Equal("unsupported", mixed[0].GetProperty("code").GetString());
            VerifyTriangle(mixed[1], skinned: false);
            File.WriteAllLines(Path.Combine(directory.FullName, "meshes.txt"), [rig, mesh]);
            var batch = await Check(0, null, "export", "--ids-file", "meshes.txt", "--format", "glb", "--output", "batch");
            VerifyTriangle(batch[0], skinned: true);
            VerifyTriangle(batch[1], skinned: false);

            await Check(2, "invalid_argument", ["export", mesh, ..options, "--lod", "-1"]);
            await Check(2, "invalid_argument", "export", mesh, "--format", "json", "--output", "out", "--lod", "all");
            await Check(3, "not_found", ["export", rig, ..options, "--lod", "2"]);
            await Check(5, "unsupported", "export", mesh, "--format", "psk", "--output", "out");
            await Check(5, "unsupported", "export", rig, "--format", "pskx", "--output", "out");
            var lower = await Check(0, null, ["export", mesh, ..options, "--lod", "1"]);
            VerifyTriangle(lower[0], false, 1);
            await Check(4, "output_exists", ["export", mesh, ..options, "--lod", "all"]);
            Assert.False(File.Exists(Path.Combine(directory.FullName, "out", "Triangle.LOD0.glb")));
            var levels = await Check(6, "partial", ["export", other, mesh, ..options, "--lod", "all", "--overwrite"]);
            Assert.Equal("unsupported", levels[0].GetProperty("code").GetString());
            Assert.Equal(2, levels[1].GetProperty("artifacts").GetArrayLength());

            foreach (var format in new[] { "glb", "pskx", "psk", "uemodel", "usda" })
            {
                var inputs = format switch
                {
                    "pskx" => new[] { mesh },
                    "psk" => new[] { rig },
                    _ => new[] { mesh, rig }
                };
                File.WriteAllLines(Path.Combine(directory.FullName, "levels.txt"), inputs);
                var items = await Check(0, null, "export", "--ids-file", "levels.txt", "--format", format,
                    "--lod", "all", "--output", "levels");
                Assert.Equal(inputs, items.EnumerateArray().Select(item => item.GetProperty("id").GetString()));
                foreach (var item in items.EnumerateArray())
                {
                    var files = item.GetProperty("artifacts");
                    Assert.Equal(2, files.GetArrayLength());
                    Assert.Equal(item.GetProperty("path").GetString(), files[0].GetProperty("path").GetString());
                    Assert.Equal(item.GetProperty("bytes").GetInt64(), files[0].GetProperty("bytes").GetInt64());
                    for (var i = 0; i < 2; i++)
                    {
                        var path = files[i].GetProperty("path").GetString()!;
                        Assert.EndsWith($".LOD{i}.{format}", path);
                        Assert.Equal(i == 0 ? "primary" : "lod", files[i].GetProperty("role").GetString());
                        Assert.Equal(files[i].GetProperty("bytes").GetInt64(), new FileInfo(path).Length);
                        VerifyLevel(files[i], format, item.GetProperty("id").GetString() == rig, i);
                    }
                }
            }
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExportSockets(bool independent)
    {
        var directory = Directory.CreateTempSubdirectory();
        var config = directory.CreateSubdirectory("config").FullName;
        var profile = Path.Combine(directory.FullName, "demo.json");
        async Task<JsonElement> Items(params string[] args)
        {
            var result = await Run(independent ? [.. args, "--no-daemon"] : args, directory.FullName, config, profile);
            Assert.True(result.Exit == 0, result.Stderr);
            Assert.Empty(result.Stderr);
            return JsonLine(result.Stdout).GetProperty("items");
        }

        try
        {
            var data = directory.CreateSubdirectory("data");
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "IoStore")))
                File.Copy(file, Path.Combine(data.FullName, Path.GetFileName(file)));
            File.WriteAllText(profile, """{"game":"GAME_UE5_8","root":"data"}""");
            foreach (var (name, type, format) in new[] { ("SM_Fixture", "StaticMesh", "pskx"),
                         ("SK_Fixture", "SkeletalMesh", "psk"), ("SKEL_Fixture", "Skeleton", "pskx") })
            {
                var package = (await Items("search", name))[0].GetProperty("id").GetString()!;
                var obj = (await Items("inspect", package)).EnumerateArray().Single(item => item.GetProperty("type").GetString() == type);
                var rows = await Items("export", obj.GetProperty("id").GetString()!, "--format", format, "--sockets", "--output", "out");
                var bytes = File.ReadAllBytes(rows[0].GetProperty("path").GetString()!);
                var chunk = bytes.AsSpan().IndexOf("SKELSOCK"u8);
                Assert.True(chunk >= 0);
                Assert.Equal(1, BitConverter.ToInt32(bytes, chunk + 28));
                var start = chunk + 32;
                Assert.Equal("FixtureSocket", System.Text.Encoding.ASCII.GetString(bytes, start, 64).TrimEnd('\0'));
                var isStatic = type == "StaticMesh";
                Assert.Equal(isStatic ? "" : "Joint_1", System.Text.Encoding.ASCII.GetString(bytes, start + 64, 64).TrimEnd('\0'));
                float[] expected = isStatic ? [12.5f, -25, 37.5f, 10, 20, 30, 1.25f, .75f, 2]
                    : [2.5f, -5, 7.5f, 5, 15, 25, 1, 1.25f, .75f];
                for (var i = 0; i < expected.Length; i++)
                    Assert.Equal(expected[i], BitConverter.ToSingle(bytes, start + 128 + i * 4));
            }
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }

    private static void VerifyLevel(JsonElement file, string format, bool skinned, int lod)
    {
        if (format == "glb")
        {
            VerifyTriangle(file, skinned, lod);
            return;
        }
        var path = file.GetProperty("path").GetString()!;
        var edge = (skinned ? 100 : 200) >> lod;
        if (format == "usda")
        {
            var text = File.ReadAllText(path);
            Assert.StartsWith("#usda 1.0", text);
            Assert.Contains($"points = [(0, -0, 0), ({edge}, -0, 0), (0, -100, 0)]", text);
            Assert.Contains("faceVertexIndices = [0, 1, 2]", text);
            Assert.DoesNotContain("@", text);
            if (skinned)
            {
                Assert.Contains("joints = [\"root\", \"root/tip\"]", text);
                Assert.Contains("jointIndices = [0, 1, 0]", text);
                Assert.Contains("jointWeights = [1, 1, 1]", text);
                Assert.Contains("rel skel:skeleton = </Rig/Rig>", text);
            }
            return;
        }
        using var reader = new BinaryReader(File.OpenRead(path));
        if (format == "uemodel") ReadModel(reader, skinned, edge, lod);
        else ReadActorX(reader, skinned, edge);
    }

    private static void ReadActorX(BinaryReader reader, bool skinned, int edge)
    {
        var chunks = new Dictionary<string, long>();
        while (reader.BaseStream.Position < reader.BaseStream.Length)
        {
            var name = System.Text.Encoding.ASCII.GetString(reader.ReadBytes(20)).TrimEnd('\0');
            reader.ReadInt32();
            var size = reader.ReadInt32();
            var count = reader.ReadInt32();
            chunks.Add(name, reader.BaseStream.Position);
            reader.BaseStream.Position += size * count;
        }
        Assert.Equal(reader.BaseStream.Length, reader.BaseStream.Position);
        Assert.Contains("ACTRHEAD", chunks.Keys);
        reader.BaseStream.Position = chunks["PNTS0000"] + 12;
        Assert.Equal(edge, reader.ReadSingle());
        for (var i = 0; i < 3; i++)
        {
            reader.BaseStream.Position = chunks["VTXW0000"] + i * 16;
            Assert.Equal(i, reader.ReadInt32());
        }
        reader.BaseStream.Position = chunks["FACE0000"];
        Assert.Equal(new ushort[] { 1, 0, 2 }, new[] { reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt16() });
        if (!skinned) return;
        reader.BaseStream.Position = chunks["REFSKELT"];
        Assert.Equal("root", System.Text.Encoding.ASCII.GetString(reader.ReadBytes(4)));
        reader.BaseStream.Position = chunks["REFSKELT"] + 120;
        Assert.Equal("tip", System.Text.Encoding.ASCII.GetString(reader.ReadBytes(3)));
        reader.BaseStream.Position = chunks["RAWWEIGHTS"];
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(1f, reader.ReadSingle());
            Assert.Equal(i, reader.ReadInt32());
            Assert.Equal(i == 1 ? 1 : 0, reader.ReadInt32());
        }
    }

    private static void ReadModel(BinaryReader reader, bool skinned, int edge, int lod)
    {
        string Text() => System.Text.Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
        Dictionary<string, long> Attributes()
        {
            var count = reader.ReadInt32();
            var offsets = new Dictionary<string, long>();
            for (var i = 0; i < count; i++)
            {
                var name = Text();
                var length = reader.ReadInt32();
                offsets.Add(name, reader.BaseStream.Position);
                reader.BaseStream.Position += length;
            }
            return offsets;
        }
        Assert.Equal("UEFORMAT", System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)));
        Assert.Equal("UEMODEL", Text());
        reader.ReadByte();
        Assert.Equal(skinned ? "Rig" : "Triangle", Text());
        Assert.StartsWith("Fixture/", Text());
        Assert.False(reader.ReadBoolean());
        var root = Attributes();
        reader.BaseStream.Position = root["LODS"];
        Assert.Equal(1, reader.ReadInt32());
        Assert.Equal($"LOD{lod}", Text());
        var fields = Attributes();
        reader.BaseStream.Position = fields["VERTICES"];
        Assert.Equal(3, reader.ReadInt32());
        reader.BaseStream.Position += 12;
        Assert.Equal(edge, reader.ReadSingle());
        reader.BaseStream.Position = fields["INDICES"];
        Assert.Equal(new[] { 3, 0, 1, 2 }, Enumerable.Range(0, 4).Select(_ => reader.ReadInt32()));
        if (!skinned) return;
        reader.BaseStream.Position = root["SKELETON"];
        reader.BaseStream.Position = Attributes()["BONES"];
        Assert.Equal(2, reader.ReadInt32());
        Assert.Equal("root", Text());
        reader.BaseStream.Position = fields["WEIGHTS"];
        Assert.Equal(3, reader.ReadInt32());
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(i == 1 ? 1 : 0, reader.ReadInt16());
            Assert.Equal(i, reader.ReadInt32());
            Assert.Equal(1f, reader.ReadSingle());
        }
    }

    // Read the GLB chunks and interleaved accessors independently of the conversion library.
    private static void VerifyTriangle(JsonElement row, bool skinned, int? lod = null)
    {
        if (lod == null) Assert.True(row.GetProperty("written").GetBoolean());
        var path = row.GetProperty("path").GetString()!;
        var suffix = lod == null ? "" : $".LOD{lod}";
        Assert.EndsWith((skinned ? "Rig" : "Triangle") + suffix + ".glb", path);
        using var reader = new BinaryReader(File.OpenRead(path));
        var stream = reader.BaseStream;
        Assert.Equal(row.GetProperty("bytes").GetInt64(), stream.Length);
        Assert.Equal(0x46546C67u, reader.ReadUInt32());
        Assert.Equal(2u, reader.ReadUInt32());
        Assert.Equal(stream.Length, reader.ReadUInt32());
        int length = reader.ReadInt32();
        Assert.Equal(0x4E4F534Au, reader.ReadUInt32());
        using var document = JsonDocument.Parse(reader.ReadBytes(length));
        var gltf = document.RootElement;
        Assert.Equal("2.0", gltf.GetProperty("asset").GetProperty("version").GetString());
        int binaryLength = reader.ReadInt32();
        Assert.Equal(0x004E4942u, reader.ReadUInt32());
        long start = stream.Position;
        Assert.Equal(stream.Length, start + binaryLength);
        Assert.False(gltf.GetProperty("buffers")[0].TryGetProperty("uri", out _));
        Assert.False(gltf.TryGetProperty("images", out _));
        var primitive = gltf.GetProperty("meshes")[0].GetProperty("primitives")[0];
        var attributes = primitive.GetProperty("attributes");

        static int Offset(JsonElement item) => item.TryGetProperty("byteOffset", out var value) ? value.GetInt32() : 0;

        void Seek(JsonElement index, int component, int vertex = 0)
        {
            var accessor = gltf.GetProperty("accessors")[index.GetInt32()];
            Assert.Equal(component, accessor.GetProperty("componentType").GetInt32());
            Assert.Equal(3, accessor.GetProperty("count").GetInt32());
            var view = gltf.GetProperty("bufferViews")[accessor.GetProperty("bufferView").GetInt32()];
            int stride = view.TryGetProperty("byteStride", out var size) ? size.GetInt32() : 0;
            stream.Position = start + Offset(view) + Offset(accessor) + vertex * stride;
        }

        Seek(primitive.GetProperty("indices"), 5123);
        Assert.Equal(new ushort[] { 0, 1, 2 }, new[] { reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt16() });
        if (skinned)
        {
            var joints = gltf.GetProperty("skins")[0].GetProperty("joints");
            Assert.Equal(2, joints.GetArrayLength());
            var nodes = gltf.GetProperty("nodes");
            Assert.Equal("root", nodes[joints[0].GetInt32()].GetProperty("name").GetString());
            Assert.Equal("tip", nodes[joints[1].GetInt32()].GetProperty("name").GetString());
        }
        else Assert.False(gltf.TryGetProperty("skins", out _));

        for (var i = 0; i < 3; i++)
        {
            Seek(attributes.GetProperty("POSITION"), 5126, i);
            Assert.Equal(i == 1 ? (skinned ? 1f : 2f) / (lod == 1 ? 2 : 1) : 0f, reader.ReadSingle());
            Assert.Equal(0f, reader.ReadSingle());
            Assert.Equal(i == 2 ? 1f : 0f, reader.ReadSingle());
            if (!skinned) continue;
            Seek(attributes.GetProperty("JOINTS_0"), 5121, i);
            Assert.Equal(i == 1 ? 1 : 0, reader.ReadByte());
            Seek(attributes.GetProperty("WEIGHTS_0"), 5126, i);
            Assert.Equal(1f, reader.ReadSingle());
            Assert.Equal(new byte[12], reader.ReadBytes(12));
        }
    }
}
