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

public sealed class DatabaseTests
{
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
        var filtered = Inspect(new("a\"b", ["value"], "select=3"));
        Assert.Equal(1.5, Assert.Single(Assert.IsType<Dictionary<string, object?>>(Assert.Single(filtered.Items)["values"])).Value);
        Assert.Empty(Inspect(new("second", Where: "k=a' OR 1=1")).Items);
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
        Assert.Equal("unsupported", Error(new Mounted("a.db", header, 65 * 1024 * 1024)));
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
            """);
        var file = new Mounted("large.db3", image);
        var partial = DatabaseInspection.Read(file, new(Find: "target"), 0, 1);
        Assert.Empty(partial.Items);
        Assert.Equal("budget", partial.Coverage.Reason);
        Assert.Equal("docs", partial.Coverage.StoppedAt);
        var next = DatabaseInspection.Read(file, new(Find: "target"), partial.Coverage.Next!.Value, 1);
        Assert.Equal(500000, Assert.Single(next.Items)["row"]);
        Assert.Null(next.Coverage.Next);
    }

    [Fact]
    public void LargeSyntheticDatabaseReachesLastRowAndBoundsPreview()
    {
        var image = Fixture("""
            CREATE TABLE rows(id INTEGER PRIMARY KEY, title TEXT, payload BLOB);
            WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i<365000)
            INSERT INTO rows SELECT i, CASE WHEN i=365000 THEN 'last needle' ELSE 'item' END, zeroblob(116) FROM n;
            """);
        Assert.InRange(image.Length, 44 * 1024 * 1024, 60 * 1024 * 1024);
        var file = new Mounted("demo.sqlite", image);
        var hit = DatabaseInspection.Read(file, new(Find: "needle"), 0, 1);
        Assert.Equal(365000, hit.Coverage.Scanned);
        Assert.Null(hit.Coverage.Next);
        Assert.Equal(364999, Assert.Single(hit.Items)["row"]);
        var page = DatabaseInspection.Read(file, new("rows", ["id"]), 364999, 1);
        Assert.Equal(365000L, Assert.Single(Assert.IsType<Dictionary<string, object?>>(page.Items[0]["values"])).Value);
    }
}
