using Cue4X.Core;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports.GeometryCollection;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Formats.Meshes;
using CUE4Parse.UE4.Versions;
using Xunit;

namespace Cue4X.Tests;

public sealed class GeometryCollectionTests(CliHost host) : CliTestBase(host)
{
    [Theory]
    [InlineData("UE5_8", true)]
    [InlineData("UE6_0", false)]
    public async Task GeometryCollectionExport(string version, bool independent)
    {
        var directory = Directory.CreateTempSubdirectory();
        var config = directory.CreateSubdirectory("config").FullName;
        try
        {
            var root = directory.CreateSubdirectory("data");
            var profile = Path.Combine(directory.FullName, "demo.json");

            File.WriteAllText(profile, $$"""{"game":"GAME_{{version}}","root":"data"}""");
            var tagged = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "../../../../../external/CUE4Parse/CUE4Parse.Tests/Fixtures", version, "IoStore", "Tagged"));
            foreach (var file in Directory.GetFiles(tagged, "global.u*").Concat(
                Directory.GetFiles(Path.Combine(tagged, "Uncompressed"), "*.u*")))
                File.Copy(file, Path.Combine(root.FullName, Path.GetFileName(file)));

            async Task<System.Text.Json.JsonElement> Check(params string[] args)
            {
                var result = await Run(independent ? [.. args, "--no-daemon"] : args, directory.FullName, config, profile);
                Assert.True(result.Exit == 0, result.Stderr);
                Assert.Empty(result.Stderr);
                return JsonLine(result.Stdout).GetProperty("items");
            }
            var asset = (await Check("search", "GC_Fixture.uasset")).EnumerateArray().Single();
            var obj = (await Check("inspect", asset.GetProperty("id").GetString()!)).EnumerateArray()
                .Single(item => item.GetProperty("type").GetString() == "GeometryCollection");
            var id = obj.GetProperty("id").GetString()!;
            foreach (var format in new[] { "usda", "glb", "pskx", "uemodel" })
            {
                var item = (await Check("export", id, "--format", format, "--lod", "all", "--output", "out"))[0];
                var file = item;
                var path = file.GetProperty("path").GetString()!;
                Assert.EndsWith("." + format, path);
                Assert.True(File.ReadAllBytes(path).Length > 0);
                if (format == "usda")
                {
                    var scene = File.ReadAllText(path);
                    Assert.Contains("points = [(-25.35534, 81.23724, 30), (71.23724, 55.35534, 30), (45.35534, -41.237244, 50), (-25.35534, 81.23724, 30), (45.35534, -41.237244, 50), (-51.237244, -15.355339, 30)]", scene);
                    Assert.Contains("faceVertexIndices = [0, 1, 2, 3, 4, 5]", scene);
                    Assert.Contains("indices = [0]", scene);
                    Assert.Contains("indices = [1]", scene);
                }
            }

            foreach (var option in new[] { new[] { "--lod", "1" }, new[] { "--nanite", "only" }, new[] { "--sockets" } })
            {
                string[] args = ["export", id, "--format", "glb", "--output", "bad", .. option];
                var result = await Run(independent ? [.. args, "--no-daemon"] : args, directory.FullName, config, profile);
                Assert.Equal(option[0] == "--lod" ? 3 : 2, result.Exit);
                Assert.Empty(result.Stdout);
                Assert.Equal(option[0] == "--lod" ? "not_found" : "invalid_argument", JsonLine(result.Stderr).GetProperty("code").GetString());
            }
            // Reuse the decoded triangles, but give each one a different piece in a private DTO.
            var versions = new VersionContainer(Enum.Parse<EGame>("GAME_" + version));
            using var provider = new DefaultFileProvider(root, SearchOption.TopDirectoryOnly, versions);
            provider.Initialize();
            provider.Mount();
            var package = provider.LoadPackage(provider.Files.Keys.Single(p => p.EndsWith("/GC_Fixture.uasset")));
            var collection = package.GetExports().OfType<UGeometryCollection>().Single();
            var options = new ExportOptions(exportMaterials: false);
            using var dto = new StaticMeshDto(collection, options);
            var level = Assert.Single(dto.LODs);
            var vertices = level.Vertices;
            var rootTransform = FTransform.Identity;
            rootTransform.Rotation = new FQuat(0, 0, 1, 0);
            rootTransform.Translation = new FVector(10, 20, 30);
            var child = FTransform.Identity;
            child.Translation = new FVector(2, 0, 0);
            child.Rotation = new FQuat(1, 0, 0, 0);
            var sample = new MeshVertex(new FVector(1, 2, 3), new FVector4(0, 0, 1, 1), new FVector4(1, 0, 0, 1), vertices[0].Uv);
            Array.Fill(vertices, sample);
            int[] bones = [0, 0, 0, 1, 1, 1];
            Assert.Throws<SelectionError>(() => MeshExport.ApplyCollectionTransforms(vertices, bones, [rootTransform, child], [1, 0]));
            MeshExport.ApplyCollectionTransforms(vertices, bones, [rootTransform, child], [-1, 0]);
            var data = new UsdMeshFormat().BuildStaticMesh(collection.Name, collection.GetPathName(), options, dto).Single().Data;
            var text = System.Text.Encoding.UTF8.GetString(data);
            Assert.Contains("(9, -18, 33)", text);
            Assert.Contains("(7, -22, 27)", text);
            Assert.Contains("(0, -0, -1)", text);
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }
}
