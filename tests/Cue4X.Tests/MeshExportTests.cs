using System.Text.Json;
using Xunit;

namespace Cue4X.Tests;

public partial class CliTests
{
    [Fact]
    public async Task MeshExportDiscovery()
    {
        var schema = JsonLine(await Success("schema", "export"));
        Assert.Contains("glb", schema.GetProperty("conversions").EnumerateArray().Select(value => value.GetString()));
        Assert.Contains("glb", await Success("help", "export"));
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
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }

    // Read the GLB chunks and interleaved accessors independently of the conversion library.
    private static void VerifyTriangle(JsonElement row, bool skinned)
    {
        Assert.True(row.GetProperty("written").GetBoolean());
        var path = row.GetProperty("path").GetString()!;
        Assert.EndsWith(skinned ? "Rig.glb" : "Triangle.glb", path);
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
            Assert.Equal(i == 1 ? (skinned ? 1f : 2f) : 0f, reader.ReadSingle());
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
