using System.Text;
using System.Text.Json;
using CUE4Parse.Compression;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Readers;
using Cue4X.Core;
using SQLitePCL;
using Xunit;

namespace Cue4X.Tests;

public sealed class DatabaseTests(CliHost host) : CliTestBase(host)
{
    [Fact]
    public async Task PartialMountDistinguishesMissingTableFromInvisibleFile()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var profile = Path.Combine(directory.FullName, "demo.json");
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","roots":["data","missing"]}""");
            var root = directory.CreateSubdirectory("data");
            File.WriteAllBytes(Path.Combine(root.FullName, "stub.uasset"), [0]);
            Create(Path.Combine(root.FullName, "Text.db"), "CREATE TABLE terms(id); INSERT INTO terms VALUES(7);");
            var search = await Run(["search", "--kind", "file", "--ext", "db"], profile: profile);
            var id = JsonLine(search.Stdout).GetProperty("items")[0].GetProperty("id").GetString()!;
            foreach (var table in new[] { "terms", "Terms", "other", "invisible" })
            {
                var target = table == "invisible" ? id.Replace("Text.db", "Other.db") : id;
                string[] args = ["inspect", target, "--table", table];
                var result = await Run(args, profile: profile);
                Assert.Equal(result, await Run([.. args, "--no-daemon"], profile: profile));
                Assert.Equal(6, result.Exit);
                var diagnostic = JsonLine(result.Stderr);
                Assert.Equal("partial", diagnostic.GetProperty("code").GetString());
                if (table == "terms")
                    Assert.Equal(7, JsonLine(result.Stdout).GetProperty("items")[0].GetProperty("values").GetProperty("id").GetInt32());
                else Assert.Empty(result.Stdout);
                if (table is "terms" or "invisible")
                    Assert.False(diagnostic.TryGetProperty("cause", out _));
                else
                {
                    var cause = diagnostic.GetProperty("cause");
                    Assert.Equal("not_found", cause.GetProperty("code").GetString());
                    Assert.Equal("--table", cause.GetProperty("field").GetString());
                    Assert.Equal(1, diagnostic.GetProperty("coverage").GetProperty("skipped").GetInt32());
                }
            }
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData("--where")]
    [InlineData("--where", "id=1", "--where")]
    [InlineData("--where", "id")]
    [InlineData("--where", "id=1", "--where", "name=a")]
    public async Task RejectInvalidFiltersBeforeMount(params string[] filters)
    {
        var id = $"file:{new string('A', 64)}:Terms.sqlite";
        var result = await Run(["inspect", id, "--table", "terms", .. filters], profile: Path.GetRandomFileName());
        Assert.Equal(2, result.Exit);
        Assert.Empty(result.Stdout);
        Assert.Equal("invalid_argument", JsonLine(result.Stderr).GetProperty("code").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InspectMountedDatabaseAndMixedRootBatch(bool independent)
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
            else
            {
                var diagnostic = JsonLine(result.Stderr);
                Assert.Equal(code, diagnostic.GetProperty("code").GetString());
                if (code == "database_too_large")
                {
                    Assert.Equal(67108865, diagnostic.GetProperty("actualBytes").GetInt64());
                    Assert.Equal(67108864, diagnostic.GetProperty("maxBytes").GetInt64());
                    Assert.Contains("--format raw", diagnostic.GetProperty("hint").GetString());
                }
            }
            if (exit is 0 or 6) return JsonLine(result.Stdout);
            Assert.Empty(result.Stdout);
            return default;
        }

        try
        {
            File.WriteAllText(profile, """{"game":"GAME_UE4_27","root":"data"}""");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "documents/Text.pak"), Path.Combine(root.FullName, "Text.pak"));
            var path = Path.Combine(root.FullName, "Terms.sqlite");
            Create(path, """
                CREATE TABLE terms(id INTEGER PRIMARY KEY, language TEXT, label TEXT, bytes BLOB);
                INSERT INTO terms VALUES (5, 'en', 'hello', x'004455434b'), (7, 'zh', '你好', zeroblob(80));
                CREATE TABLE tags(name TEXT);
                INSERT INTO tags VALUES ('Hello');
                """);
            var original = File.ReadAllBytes(path);
            Create(Path.Combine(root.FullName, "Many.db3"), string.Join(" ", Enumerable.Range(0, 21)
                .Select(i => $"CREATE TABLE t{i:D2}(k INTEGER PRIMARY KEY);")));
            File.WriteAllBytes(Path.Combine(root.FullName, "Bad.db"), new byte[512]);
            using (var large = File.Create(Path.Combine(root.FullName, "Large.db")))
                large.SetLength(DatabaseInspection.MaxBytes + 1);
            var files = (await Check(0, null, "search", "--kind", "file", "--limit", "100")).GetProperty("items").EnumerateArray()
                .ToDictionary(item => Path.GetFileName(item.GetProperty("path").GetString()!), item => item.GetProperty("id").GetString()!);
            var id = files["Terms.sqlite"];
            Assert.Contains("--blob-strings", await Success("inspect", "--help"));
            Assert.True(JsonLine(await Success("schema", "inspect")).GetProperty("result").GetProperty("modes").TryGetProperty("sqlite", out _));
            var schema = await Check(0, null, "inspect", id);
            Assert.Equal(2, schema.GetProperty("database").GetProperty("tables").GetInt32());
            Assert.Equal("tags", schema.GetProperty("items")[0].GetProperty("table").GetString());
            var detail = schema.GetProperty("items")[1].GetProperty("columns")[0];
            Assert.Equal(1, detail.GetProperty("primaryKey").GetInt32());
            string[] preview = ["inspect", id, "--table", "terms", "--columns", "id,label", "--limit", "1"];
            var first = await Check(0, null, preview);
            var cursor = first.GetProperty("next").GetString()!;
            var next = await Check(0, null, [.. preview, "--cursor", cursor]);
            Assert.Equal("你好", next.GetProperty("items")[0].GetProperty("values").GetProperty("label").GetString());
            Assert.Equal(JsonValueKind.Null, next.GetProperty("next").ValueKind);
            var filtered = await Check(0, null, "inspect", id, "--table", "terms", "--where", "language=en", "--blob-strings");
            var batch = await Check(0, null, "inspect", id, "--table", "terms", "--where", "label=你好", "--where", "label=你好");
            Assert.Single(batch.GetProperty("items").EnumerateArray());
            await Check(2, "invalid_argument", "inspect", id, "--table", "terms", "--where", "label=a", "--where", "id=2");
            var sample = filtered.GetProperty("items")[0].GetProperty("values").GetProperty("bytes");
            Assert.Equal("DUCK", sample.GetProperty("heuristicStrings")[0].GetProperty("text").GetString());
            Assert.Equal(1, sample.GetProperty("heuristicStrings")[0].GetProperty("offset").GetInt32());
            var binary = await Check(0, null, "inspect", id, "--find-blob", "DUCK");
            Assert.Equal(1, binary.GetProperty("items")[0].GetProperty("blobMatches")[0].GetProperty("offset").GetInt32());
            await Check(2, "invalid_argument", "inspect", id, "--find-blob", "x", "--find", "hello");
            var hits = await Check(0, null, "inspect", id, "--find", "hello");
            Assert.Equal(2, hits.GetProperty("items").GetArrayLength());
            var narrowed = await Check(0, null, "inspect", id, "--find", "hello", "--table", "terms", "--columns", "label");
            Assert.Equal("label", narrowed.GetProperty("items")[0].GetProperty("matches")[0].GetString());
            await Check(2, "invalid_cursor", "inspect", id, "--table", "terms", "--limit", "1", "--cursor", cursor);
            await Check(2, "invalid_argument", "inspect", id, "--at", "/0");
            await Check(2, "invalid_argument", "inspect", files["Readme.md"], "--table", "terms");
            await Check(2, "invalid_field", "inspect", id, "--table", "terms", "--columns", "secret");
            await Check(3, "not_found", "inspect", id, "--table", "other");
            await Check(5, "decode_failed", "inspect", files["Bad.db"]);
            var list = Path.Combine(directory.FullName, "ids.txt");
            await Check(5, "database_too_large", "inspect", files["Large.db"], "--table", "missing");
            File.WriteAllLines(list, [id, files["Large.db"]]);
            var oversized = (await Check(6, "partial", "inspect", "--ids-file", list)).GetProperty("items")[1].GetProperty("error");
            Assert.Equal("database_too_large", oversized.GetProperty("code").GetString());
            Assert.Equal(67108865, oversized.GetProperty("actualBytes").GetInt64());
            Assert.Equal(67108864, oversized.GetProperty("maxBytes").GetInt64());
            Assert.Contains("--format raw", oversized.GetProperty("hint").GetString());
            File.WriteAllLines(list, [id, files["Readme.md"], files["Bad.db"]]);
            var mixed = (await Check(6, "partial", "inspect", "--ids-file", list)).GetProperty("items");
            Assert.Equal("tags", mixed[0].GetProperty("result").GetProperty("items")[0].GetProperty("table").GetString());
            Assert.Equal(2, mixed[0].GetProperty("result").GetProperty("database").GetProperty("tables").GetInt32());
            Assert.True(mixed[1].GetProperty("result").TryGetProperty("selected", out _));
            Assert.Equal("decode_failed", mixed[2].GetProperty("error").GetProperty("code").GetString());
            Assert.Equal(original, File.ReadAllBytes(path));
            File.WriteAllLines(list, [files["Many.db3"], files["Readme.md"]]);
            var roots = (await Check(0, null, "inspect", "--ids-file", list)).GetProperty("items");
            var inner = roots[0].GetProperty("result");
            Assert.Equal(20, inner.GetProperty("items").GetArrayLength());
            var remaining = await Check(0, null, "inspect", files["Many.db3"], "--cursor", inner.GetProperty("next").GetString()!);
            Assert.Equal("t20", remaining.GetProperty("items")[0].GetProperty("table").GetString());
            Assert.Equal(5, root.GetFiles().Length);
        }
        finally
        {
            if (!independent && OperatingSystem.IsWindows()) await Run(["daemon", "stop"], config: config);
            directory.Delete(true);
        }
    }

    private sealed class Mounted(string path, byte[] data, long? size = null) : GameFile(path, size ?? data.Length)
    {
        public override bool IsEncrypted => false;
        public override CompressionMethod CompressionMethod => CompressionMethod.None;
        public override byte[] Read(FByteBulkDataHeader? header = null) => data;
        public override FArchive CreateReader(FByteBulkDataHeader? header = null) => throw new NotSupportedException();
    }

    internal static void Create(string path, string sql)
    {
        Batteries_V2.Init();
        Assert.Equal(raw.SQLITE_OK, raw.sqlite3_open(path, out var db));
        using (db)
            Assert.Equal(raw.SQLITE_OK, raw.sqlite3_exec(db, sql));
    }

    [Fact]
    public void AlternativesCompareStoredValuesOnceInScanOrder()
    {
        var file = new Mounted("mixed.sqlite", Fixture("""
            CREATE TABLE mixed(v COLLATE NOCASE);
            INSERT INTO mixed VALUES (NULL), (x'31'), (1), (1.0), ('01'), ('A'), ('a'), (''), ('a=b'), ('1');
            """));
        var query = new DatabaseOptions("mixed", Where: ["v=a", "v=1", "v=", "v=a=b", "v=1"]);
        var first = DatabaseInspection.Read(file, query, 0, 2);
        Assert.Equal(new[] { 2, 3 }, first.Items.Select(item => (int)item["row"]!));
        var rest = DatabaseInspection.Read(file, query, first.Coverage.Next!.Value, 10);
        Assert.Equal(new[] { 6, 7, 8, 9 }, rest.Items.Select(item => (int)item["row"]!));
        Assert.Empty(DatabaseInspection.Read(file, new("mixed", Where: ["v=1.0", "v=001"]), 0, 10).Items);
    }

    private static byte[] Fixture(string sql)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "example.db");
            Create(path, sql);
            return File.ReadAllBytes(path);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void BlobStringsRespectUtf8ScalarAndByteBoundaries()
    {
        byte[][] blobs =
        [
            [0xff, 0, .. "中文Theme🎵"u8, 0xc0, 0xaf, .. "ABCD"u8, 0x0a, .. "终曲"u8],
            [.. Encoding.UTF8.GetBytes(new string('声', 63)), .. "🚀尾"u8],
            [.. new byte[1020], .. "stop"u8],
            [.. new byte[1020], .. "stop!"u8],
            [.. new byte[1019], .. "abcd音"u8],
            [.. "done"u8, 0xe4, 0xb8],
            [.. "abcd"u8, 0xc2, 0x85, .. "last"u8]
        ];
        var image = Fixture("CREATE TABLE clips(data BLOB);" + string.Concat(blobs.Select(bytes =>
            $"INSERT INTO clips VALUES(x'{Convert.ToHexString(bytes)}');")));
        var page = DatabaseInspection.Read(new Mounted("clips.db", image), new("clips", BlobStrings: true), 0, 10);
        JsonElement Runs(int row) => JsonSerializer.SerializeToElement(page.Items[row]["values"]).GetProperty("data").GetProperty("heuristicStrings");
        void Check(int row, int slot, int offset, string text, bool truncated)
        {
            var run = Runs(row)[slot];
            Assert.Equal(offset, run.GetProperty("offset").GetInt32());
            Assert.Equal(text, run.GetProperty("text").GetString());
            Assert.Equal(truncated, run.GetProperty("truncated").GetBoolean());
        }

        Assert.Equal(3, Runs(0).GetArrayLength());
        Check(0, 0, 2, "中文Theme🎵", false);
        Check(0, 1, 19, "ABCD", false);
        Check(0, 2, 24, "终曲", false);
        Check(1, 0, 0, new string('声', 63) + "🚀", true);
        Check(2, 0, 1020, "stop", false);
        Check(3, 0, 1020, "stop", true);
        Check(4, 0, 1019, "abcd", true);
        Check(5, 0, 0, "done", false);
        Check(6, 0, 0, "abcd", false);
        Check(6, 1, 6, "last", false);
    }

    [Fact]
    public void ReadOnlySchemaPreviewAndSearchPreserveDynamicStorageTypes()
    {
        var image = Fixture("""
            PRAGMA encoding='UTF-16le';
            CREATE TABLE "a""b"("select" INTEGER PRIMARY KEY, value, data BLOB, label TEXT GENERATED ALWAYS AS (hex(data)));
            INSERT INTO "a""b" VALUES (2, 'Hello world', x'014142434400776f726c64'), (1, NULL, x''), (3, 1.5, zeroblob(4000));
            CREATE TABLE second(k TEXT, v, PRIMARY KEY(k)) WITHOUT ROWID;
            INSERT INTO second VALUES ('c', 'HELLO'), ('a', 42), ('b', 'b');
            CREATE VIEW bad AS SELECT load_extension('absent');
            """);
        var saved = image.ToArray();
        var file = new Mounted("Demo/Test.SQLITE3", image);
        DatabasePage Inspect(DatabaseOptions options, int start = 0, int limit = 20) =>
            DatabaseInspection.Read(file, options, start, limit);
        var schema = Inspect(new(), limit: 1);
        Assert.Equal(1, schema.Coverage.Next);
        Assert.Equal("a\"b", schema.Items[0]["table"]);
        var columns = Assert.IsType<DatabaseColumn[]>(schema.Items[0]["columns"]);
        Assert.Equal(3, columns.Length);
        Assert.Equal(1, columns[0].PrimaryKey);
        Assert.Equal("INTEGER", columns[0].Type);
        Assert.True((bool)Inspect(new(), 1).Items[0]["withoutRowid"]!);
        var first = Inspect(new("a\"b"), limit: 1);
        Assert.Null(Assert.IsType<Dictionary<string, object?>>(first.Items[0]["values"])["value"]);
        var second = Inspect(new("a\"b", BlobStrings: true), first.Coverage.Next!.Value, 1);
        var blob = JsonSerializer.SerializeToElement(second.Items[0]["values"]).GetProperty("data");
        Assert.Equal(1, blob.GetProperty("heuristicStrings")[0].GetProperty("offset").GetInt32());
        Assert.Equal("ABCD", blob.GetProperty("heuristicStrings")[0].GetProperty("text").GetString());
        var last = Inspect(new("a\"b"), 2);
        Assert.True(last.Coverage.Truncated);
        Assert.Equal(128, JsonSerializer.SerializeToElement(last.Items[0]["values"]).GetProperty("data").GetProperty("hex").GetString()!.Length);
        var filtered = Inspect(new("a\"b", ["value"], ["select=3"]));
        Assert.Equal(1.5, Assert.Single(Assert.IsType<Dictionary<string, object?>>(Assert.Single(filtered.Items)["values"])).Value);
        Assert.Empty(Inspect(new("second", Where: ["k=a' OR 1=1"])).Items);
        var hits = Inspect(new(Find: "hello"), limit: 1);
        Assert.Equal("a\"b", Assert.Single(hits.Items)["table"]);
        var more = Inspect(new(Find: "hello"), hits.Coverage.Next!.Value, 1);
        Assert.Equal("second", Assert.Single(more.Items)["table"]);
        Assert.Null(more.Coverage.Next);
        Assert.Single(Inspect(new(Columns: ["v"], Find: "hello")).Items);
        Assert.Equal("not_found", Assert.Throws<SelectionError>(() => Inspect(new("second; DROP TABLE second"))).Code);
        Assert.Equal("invalid_field", Assert.Throws<SelectionError>(() => Inspect(new("second", ["v, k"]))).Code);
        Assert.Equal(saved, image);
    }

    [Fact]
    public void InvalidAndOversizedImagesDoNotEnterOrdinaryDocumentParsing()
    {
        var header = new byte[4096];
        "SQLite format 3\0"u8.CopyTo(header);
        header[18] = header[19] = 1;
        string Error(GameFile file) => Assert.Throws<SelectionError>(() => DatabaseInspection.Read(file, new(), 0, 1)).Code;
        Assert.Equal("unsupported", Error(new Mounted("a.json", header)));
        Assert.Equal("decode_failed", Error(new Mounted("a.db", header, 64 * 1024 * 1024)));
        Assert.Equal("database_too_large", Error(new Mounted("a.db", header, 64 * 1024 * 1024 + 1)));
        Assert.Equal("decode_failed", Error(new Mounted("a.db", new byte[512])));
        Assert.Equal("decode_failed", Error(new Mounted("a.db", header)));
        header[18] = 2;
        Assert.Equal("unsupported", Error(new Mounted("a.sqlite", header)));
        var text = new Mounted("demo.txt", Encoding.UTF8.GetBytes("notes"));
        Assert.Equal("notes", Standalone.Open(text).Value);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => DatabaseInspection.Read(new Mounted("a.db", header), new(), 0, 1, stop.Token));
    }

    [Fact]
    public void ScanBudgetResumesWithoutSkippingUnseenRows()
    {
        var image = Fixture("""
            CREATE TABLE docs(id INTEGER PRIMARY KEY, body);
            WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i<500001)
            INSERT INTO docs SELECT i, CASE WHEN i=500001 THEN 'target' ELSE 'x' END FROM n;
            INSERT INTO docs(body) VALUES (CAST(zeroblob(1100) || '目标目标目标目标目标目标目标目标目标目标' AS BLOB)),
                (CAST('目标目标' AS BLOB));
            """);
        var file = new Mounted("large.db3", image);
        var binary = new DatabaseOptions(Columns: ["body"], FindBlob: "目标目标");
        var empty = DatabaseInspection.Read(file, binary, 0, 1);
        Assert.Empty(empty.Items);
        Assert.Equal("budget", empty.Coverage.Reason);
        var resumed = DatabaseInspection.Read(file, binary, empty.Coverage.Next!.Value, 1);
        var matches = JsonSerializer.SerializeToElement(Assert.Single(resumed.Items)["blobMatches"]);
        Assert.Equal(8, matches.GetArrayLength());
        Assert.Equal(1106, matches[1].GetProperty("offset").GetInt32());
        Assert.True(resumed.Coverage.Truncated);
        var last = DatabaseInspection.Read(file, binary, resumed.Coverage.Next!.Value, 1);
        Assert.Equal(500002, Assert.Single(last.Items)["row"]);
        var partial = DatabaseInspection.Read(file, new(Find: "target"), 0, 1);
        Assert.Empty(partial.Items);
        Assert.Equal("budget", partial.Coverage.Reason);
        Assert.Equal("docs", partial.Coverage.StoppedAt);
        var next = DatabaseInspection.Read(file, new(Find: "target"), partial.Coverage.Next!.Value, 2);
        Assert.Equal(500000, Assert.Single(next.Items)["row"]);
        Assert.Null(next.Coverage.Next);
    }

    [Fact]
    public void LargeSyntheticDatabaseReachesLastRowAndBoundsPreview()
    {
        var image = Fixture("""
            CREATE TABLE rows(id INTEGER PRIMARY KEY, title TEXT, payload BLOB);
            WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i<365007)
            INSERT INTO rows SELECT i, CASE WHEN i=365007 THEN 'last needle' ELSE 'item' END, zeroblob(116) FROM n;
            """);
        Assert.InRange(image.Length, 44 * 1024 * 1024, 60 * 1024 * 1024);
        var file = new Mounted("demo.sqlite", image);
        string[] filters = ["id=1", "id=200", "id=365007", "id=365008"];
        var singles = filters.Select(filter => DatabaseInspection.Read(file, new("rows", ["title"], [filter]), 0, 10)).ToArray();
        var batch = DatabaseInspection.Read(file, new("rows", ["title"], [.. filters.Reverse(), "id=1"]), 0, 10);
        Assert.Equal(1460028, singles.Sum(page => page.Coverage.Scanned));
        Assert.Equal(365007, batch.Coverage.Scanned);
        Assert.Equal(new[] { 0, 199, 365006 }, batch.Items.Select(item => (int)item["row"]!));
        Assert.Equal(JsonSerializer.Serialize(singles.SelectMany(page => page.Items)), JsonSerializer.Serialize(batch.Items));
        var hit = DatabaseInspection.Read(file, new(Find: "needle"), 0, 1);
        Assert.Equal(365007, hit.Coverage.Scanned);
        Assert.Null(hit.Coverage.Next);
        Assert.Equal(365006, Assert.Single(hit.Items)["row"]);
        var page = DatabaseInspection.Read(file, new("rows", ["id"]), 365006, 1);
        Assert.Equal(365007L, Assert.Single(Assert.IsType<Dictionary<string, object?>>(page.Items[0]["values"])).Value);
    }
}
