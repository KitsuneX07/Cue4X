using System.Text.Json;
using Cue4X.Core;
using Xunit;

namespace Cue4X.Tests;

public sealed class MappingTests(CliHost host) : CliTestBase(host)
{
    internal sealed class MappingServer : HttpMessageHandler
    {
        public byte[] Data = [0xc4, 0x30, 0, 0, 12, 0, 0, 0, 12, 0, 0, 0, ..new byte[12]];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("https", request.RequestUri!.Scheme);
            Assert.Equal("localhost", request.RequestUri.Host);
            HttpContent content = request.RequestUri.AbsolutePath switch
            {
                "/metadata" => new StringContent("""[{"url":"https://localhost/file?token=synthetic","name":"../unsafe"}]"""),
                "/file" => new ByteArrayContent(Data),
                _ => throw new InvalidOperationException()
            };
            return Task.FromResult(new HttpResponseMessage { Content = content });
        }
    }

    [Fact]
    public async Task NamedMappingsRefreshAndOfflineReuse()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var config = Path.Combine(folder.FullName, "config");
            var data = folder.CreateSubdirectory("data");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Base.pak"), Path.Combine(data.FullName, "Base.pak"));
            var file = Path.Combine(folder.FullName, "source.json");
            var saved = Path.Combine(config, "Cue4X", "profiles", "demo.json");
            const string json = """
                {"root":"data","game":"GAME_UE4_26","mappingsEndpoint":{"url":"https://localhost/metadata","path":"$[0]['url','name']"}}
                """;
            File.WriteAllText(file, json);

            async Task<JsonElement> Invoke(int exit, params string[] args)
            {
                var result = await Run(["profile", ..args], folder.FullName, config);
                Assert.Equal(exit, result.Exit);
                Assert.Empty(exit == 0 ? result.Stderr : result.Stdout);
                Assert.DoesNotContain("synthetic", result.Stdout + result.Stderr);
                Assert.DoesNotContain("localhost", result.Stdout + result.Stderr);
                return JsonLine(exit == 0 ? result.Stdout : result.Stderr);
            }

            var schema = JsonLine(await Success("schema", "profile", "update"));
            Assert.False(schema.GetProperty("options")[0].GetProperty("required").GetBoolean());
            Assert.Contains("changed", schema.GetProperty("result").GetRawText());
            Assert.Contains("HTTPS", await Success("help", "profile", "update"));
            await Invoke(2, "check", "./source.json");
            await Invoke(0, "create", "demo", "--from", "./source.json");
            await Invoke(0, "list");
            File.WriteAllText(file, json.Replace("localhost", "localhost:1"));
            await Invoke(0, "update", "demo", "--from", "./source.json");
            Assert.False((await Invoke(5, "update", "demo")).GetProperty("mappings").GetBoolean());
            File.WriteAllText(file, json);
            await Invoke(0, "update", "demo", "--from", "./source.json");
            Assert.False((await Invoke(5, "check", "demo")).GetProperty("mappings").GetBoolean());
            var profile = LocalProfile.ReadSaved(saved);
            using var server = new MappingServer();
            using var client = new HttpClient(server);
            var endpoint = Assert.IsType<MappingEndpoint>(profile.MappingsEndpoint);
            Assert.True(endpoint.Refresh(profile, client, client));
            Assert.Equal(Path.Combine(config, "Cue4X", "cache", "mappings"), Path.GetDirectoryName(profile.Mappings));
            Assert.False(endpoint.Refresh(profile, client, client));
            server.Data = [1, 2, 3];
            Assert.Throws<InvalidDataException>(() => endpoint.Refresh(profile, client, client));
            Assert.DoesNotContain("synthetic", File.ReadAllText(saved));
            var info = await Run(["info", "--profile", "demo"], folder.FullName, config);
            Assert.Equal(0, info.Exit);
            Assert.Empty(info.Stderr);
            Assert.True(JsonLine(info.Stdout).GetProperty("mappings").GetBoolean());
            await Invoke(0, "update", "demo", "--from", "./source.json");
            Assert.True((await Invoke(0, "check", "demo")).GetProperty("mappings").GetBoolean());

            foreach (var invalid in new[] { "http://localhost", "https://user:synthetic@localhost", "https://localhost/?token=synthetic" })
            {
                File.WriteAllText(file, json.Replace("https://localhost/metadata", invalid));
                await Invoke(2, "update", "demo", "--from", "./source.json");
                Assert.DoesNotContain("synthetic", File.ReadAllText(saved));
            }
            File.WriteAllText(file, json.Replace("\"mappingsEndpoint\"", "\"mappings\":\"demo.usmap\",\"mappingsEndpoint\""));
            await Invoke(2, "update", "demo", "--from", "./source.json");
            Assert.True(File.Exists(profile.Mappings));
            File.WriteAllText(file, json.Replace("metadata", "next"));
            await Invoke(0, "update", "demo", "--from", "./source.json");
            Assert.False(File.Exists(profile.Mappings));
            await Invoke(5, "check", "demo");
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
