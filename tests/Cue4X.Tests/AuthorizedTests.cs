using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Cue4X.Core;
using Xunit;

namespace Cue4X.Tests;

public sealed class AuthorizedTests(CliHost host) : CliTestBase(host)
{
    private sealed class TestOrigins(HttpMessageHandler tls, HttpClient mapping) : DelegatingHandler(tls)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            request.RequestUri!.Host == "localhost" ? mapping.GetAsync(request.RequestUri, token) : base.SendAsync(request, token);
    }

    [Fact]
    public async Task AuthorizedRefreshIsAtomicAndOffline()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var config = Path.Combine(folder.FullName, "config");
            var data = folder.CreateSubdirectory("data");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Base.pak"), Path.Combine(data.FullName, "Base.pak"));
            using var server = new TcpListener(IPAddress.Loopback, 0);
            server.Start();
            var url = $"https://{server.LocalEndpoint}/authorized";
            var source = Path.Combine(folder.FullName, "source.json");
            var json = $$$"""
                {"root":"data","game":"GAME_UE4_26","mappingsEndpoint":{"url":"https://localhost/metadata","path":"$[0].url"},"keysEndpoint":{"url":"{{{url}}}","path":"$.inputs[0]"}}
                """;
            var first = new string('a', 64);
            var second = new string('b', 64);
            async Task Invoke(int exit, params string[] args)
            {
                var result = await Run(args, folder.FullName, config);
                Assert.Equal(exit, result.Exit);
                Assert.Empty(exit == 0 ? result.Stderr : result.Stdout);
                var output = result.Stdout + result.Stderr;
                Assert.DoesNotContain(first, output);
                Assert.DoesNotContain(second, output);
                Assert.DoesNotContain(url, output);
                JsonLine(output);
            }

            File.WriteAllText(source, json);
            await Invoke(0, "profile", "create", "demo", "--from", "./source.json");
            await Invoke(5, "profile", "check", "demo");
            Assert.False(server.Pending());
            var saved = Path.Combine(config, "Cue4X", "profiles", "demo.json");
            var profile = LocalProfile.ReadSaved(saved);
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var names = new SubjectAlternativeNameBuilder();
            names.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(names.Build());
            using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
            using var certificate = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.UserKeySet);
            using var tlsHandler = new HttpClientHandler
            {
                UseProxy = false,
                ServerCertificateCustomValidationCallback = (_, cert, _, errors) =>
                    errors == SslPolicyErrors.RemoteCertificateChainErrors && cert?.Thumbprint == certificate.Thumbprint
            };
            using var mappings = new MappingTests.MappingServer();
            using var download = new HttpClient(mappings);
            using var client = new HttpClient(new TestOrigins(tlsHandler, download));
            async Task<string[]> Refresh(string value)
            {
                var response = $$"""
                    {"inputs":[{"mainKey":"{{value}}"}]}
                    """;
                var pending = Task.Run(() => AuthorizedCache.Refresh(profile, client, download));
                using var connection = await server.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(10));
                using var tls = new SslStream(connection.GetStream());
                await tls.AuthenticateAsServerAsync(certificate);
                using var reader = new StreamReader(tls);
                while (await reader.ReadLineAsync() is { Length: > 0 }) { }
                await tls.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {response.Length}\r\nConnection: close\r\n\r\n{response}"));
                return await pending;
            }

            Assert.Equal(["mappings", "keysFile"], await Refresh(first));
            Assert.Equal(new ConfiguredKeys(true, 0), ProfileCheck.CountKeys(profile));
            Assert.Empty(await Refresh(first));
            Assert.Equal(Path.Combine(config, "Cue4X", "secrets"), Path.GetDirectoryName(profile.KeyCache));
            var clean = await Run(["cache", "clean", "--type", "mappings"], config: config);
            Assert.Equal(0, clean.Exit);
            Assert.Equal(1, JsonLine(clean.Stdout).GetProperty("files").GetInt32());
            Assert.Equal(first, profile.Keys()[Guid.Empty]);
            await Invoke(5, "profile", "check", "demo");
            Assert.Equal(["mappings"], await Refresh(first));
            await Invoke(0, "profile", "check", "demo");
            await Invoke(0, "info", "--profile", "demo");
            var valid = mappings.Data;
            mappings.Data = [1, 2];
            await Assert.ThrowsAnyAsync<Exception>(() => Refresh(second));
            Assert.Equal(first, profile.Keys()[Guid.Empty]);
            Assert.Equal(valid, profile.MappingBytes());
            mappings.Data = valid;
            Assert.Equal(["keysFile"], await Refresh(second));
            await Assert.ThrowsAsync<InvalidDataException>(() => Refresh("synthetic"));
            Assert.Equal(second, profile.Keys()[Guid.Empty]);
            await Invoke(0, "info", "--profile", "demo", "--no-daemon");
            await Invoke(0, "info", "--profile", "demo");
            Assert.False(server.Pending());
            var rejection = Invoke(5, "profile", "update", "demo");
            using (var socket = await server.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(10)))
            using (var stream = new SslStream(socket.GetStream()))
            {
                try
                {
                    await stream.AuthenticateAsServerAsync(certificate);
                }
                catch (IOException) { }
                catch (System.Security.Authentication.AuthenticationException) { }
            }
            await rejection;
            server.Stop();
            await Invoke(5, "profile", "update", "demo");
            await Invoke(0, "profile", "check", "demo");
            foreach (var file in Directory.GetFiles(Path.GetDirectoryName(saved)!))
                Assert.DoesNotContain(second, File.ReadAllText(file));
            foreach (var invalid in new[] { "http://localhost", "https://user:synthetic@localhost", "https://localhost/?token=synthetic" })
            {
                File.WriteAllText(source, json.Replace(url, invalid));
                await Invoke(2, "profile", "update", "demo", "--from", "./source.json");
                Assert.DoesNotContain("synthetic", File.ReadAllText(saved));
            }
            File.WriteAllText(source, json.Replace("authorized", "next"));
            await Invoke(0, "profile", "update", "demo", "--from", "./source.json");
            Assert.False(File.Exists(profile.KeyCache));
            await Invoke(5, "profile", "check", "demo");
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
