// Copyright (c) Tekium. Licensed under the MIT License.

using System.Runtime.CompilerServices;
using TekiumDB.Storage;

namespace TekiumDB.Tests.Format;

/// <summary>
/// Un archivo que ya existe tiene que seguir abriendo (Fase 21). Los archivos de <c>Golden/</c> se escribieron
/// con un build anterior y este build los lee igual: si una prueba de aquí falla, el cambio rompe archivos reales.
/// Nunca se regeneran para que pase. <see cref="Write_the_golden_files"/> los escribe y sólo corre si se pide.
/// </summary>
public sealed class GoldenFileTests
{
    public const int Rows = 120;
    public const string Password = "golden-v2";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly (string File, string? Password)[] All = [("v2-plain.tkdb", null), ("v2-encrypted.tkdb", Password)];

    public static TheoryData<string, string?> Files
    {
        get
        {
            var data = new TheoryData<string, string?>();
            foreach (var (file, password) in All)
            {
                data.Add(file, password);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Files))]
    public async Task A_file_written_by_an_earlier_build_opens_and_reads_the_same(string file, string? password)
    {
        await using var db = await OpenCopyAsync(file, password);
        var table = db.Table<GoldenRow>();

        var read = new List<GoldenRow>();
        await foreach (var row in table.ScanAsync(Ct))
        {
            read.Add(row);
        }

        Assert.Equal(Rows, read.Count);
        for (var i = 0; i < Rows; i++)
        {
            AssertSame(GoldenRow.Make(i), read[i]);
        }

        // Los índices responden, el único sigue siendo único y la verificación no encuentra nada.
        var byCode = new List<GoldenRow>();
        await foreach (var row in table.QueryAsync(GoldenRow.Fields.Code.EqualTo("G-0042"), Ct))
        {
            byCode.Add(row);
        }

        AssertSame(GoldenRow.Make(42), Assert.Single(byCode));
        Assert.Equal("Code", (await table.ExplainAsync(GoldenRow.Fields.Code.EqualTo("G-0042"), Ct)).Index);
        await using (var tx = await db.BeginWriteAsync(Ct))
        {
            var duplicate = GoldenRow.Make(7);
            duplicate.Id = Guid.CreateVersion7();
            await Assert.ThrowsAsync<TkConstraintException>(async () => await table.InsertAsync(tx, duplicate, Ct));
        }

        Assert.True((await db.VerifyAsync(Ct)).IsHealthy);
    }

    [Theory]
    [MemberData(nameof(Files))]
    public async Task A_file_written_by_an_earlier_build_takes_new_writes_and_reopens(string file, string? password)
    {
        var path = Copy(file);
        await using (var db = await OpenAsync(path, password))
        {
            await using var tx = await db.BeginWriteAsync(Ct);
            await db.Table<GoldenRow>().InsertAsync(tx, GoldenRow.Make(Rows), Ct);
            await tx.CommitAsync(Ct);
        }

        await using var reopened = await OpenAsync(path, password);
        AssertSame(GoldenRow.Make(Rows), (await reopened.Table<GoldenRow>().GetAsync(GoldenRow.Make(Rows).Id, Ct))!);
        Assert.True((await reopened.VerifyAsync(Ct)).IsHealthy);
    }

    [Fact]
    public async Task The_golden_files_are_of_the_format_this_build_writes()
    {
        foreach (var (file, _) in All)
        {
            var header = new byte[2];
            await using var stream = File.OpenRead(Golden(file));
            stream.Position = 8;
            await stream.ReadExactlyAsync(header, Ct);

            // Si esto falla es que subió la versión de formato: los archivos de esta versión se conservan y se
            // agregan los de la nueva, con una prueba que lea o convierta los viejos (CLAUDE.md, Fase 21).
            Assert.Equal(FileHeader.FormatVersion, BitConverter.ToUInt16(header));
        }
    }

    [Theory]
    [InlineData(3, "newer build")]
    [InlineData(1, "older format, version 1")]
    public async Task A_version_this_build_does_not_read_says_which_way_it_is_off(ushort version, string expected)
    {
        var path = Copy("v2-plain.tkdb");
        await using (var file = File.OpenWrite(path))
        {
            // Las dos copias de la cabecera, al principio de las páginas 0 y 1 (8 KiB).
            foreach (var offset in new long[] { 8, 8192 + 8 })
            {
                file.Position = offset;
                await file.WriteAsync(BitConverter.GetBytes(version), Ct);
            }
        }

        var e = await Assert.ThrowsAsync<InvalidDataException>(async () => await OpenAsync(path, null));

        Assert.Contains(expected, e.Message, StringComparison.Ordinal);
        Assert.Contains($"this build reads version {FileHeader.FormatVersion}", e.Message, StringComparison.Ordinal);
    }

    /// <summary>Escribe los archivos de referencia. Sólo con <c>--filter-method *Write_the_golden_files</c> y a propósito.</summary>
    [Fact(Explicit = true)]
    public async Task Write_the_golden_files()
    {
        foreach (var (file, password) in All)
        {
            var path = Source(file);
            File.Delete(path);
            await using var db = await OpenAsync(path, password);
            await using var tx = await db.BeginWriteAsync(Ct);
            for (var i = 0; i < Rows; i++)
            {
                await db.Table<GoldenRow>().InsertAsync(tx, GoldenRow.Make(i), Ct);
            }

            await tx.CommitAsync(Ct);
        }
    }

    private static void AssertSame(GoldenRow expected, GoldenRow actual)
    {
        Assert.Equal(
            (expected.Id, expected.Code, expected.Note, expected.Flag, expected.Small, expected.Short, expected.Number, expected.Big, expected.Unsigned),
            (actual.Id, actual.Code, actual.Note, actual.Flag, actual.Small, actual.Short, actual.Number, actual.Big, actual.Unsigned));
        Assert.Equal(
            (expected.Single, expected.Double, expected.Amount, expected.Letter, expected.Moment, expected.When, expected.Span, expected.Day, expected.Time, expected.Kind, expected.Maybe),
            (actual.Single, actual.Double, actual.Amount, actual.Letter, actual.Moment, actual.When, actual.Span, actual.Day, actual.Time, actual.Kind, actual.Maybe));
        Assert.Equal(expected.When.Offset, actual.When.Offset);
        Assert.Equal(expected.Moment.Kind, actual.Moment.Kind);
        Assert.Equal(expected.Bytes, actual.Bytes);
        Assert.Equal(expected.Doc.ToBinary().ToString(), actual.Doc.ToString()); // jsonb: claves ordenadas
        Assert.Equal(expected.Text.ToString(), actual.Text.ToString());
    }

    private static ValueTask<TekiumDb> OpenAsync(string path, string? password) =>
        TekiumDb.OpenAsync(new DbOptions { Path = path, Password = password.AsMemory() }, Ct);

    private static async ValueTask<TekiumDb> OpenCopyAsync(string file, string? password) => await OpenAsync(Copy(file), password);

    private static string Copy(string file)
    {
        var path = Path.Combine(Path.GetTempPath(), $"tekium-golden-{Guid.NewGuid():N}.tkdb");
        File.Copy(Golden(file), path);
        return path;
    }

    /// <summary>La copia junto a las pruebas: con un build determinista (CI) la ruta del código fuente es <c>/_/</c>.</summary>
    private static string Golden(string file) => Path.Combine(AppContext.BaseDirectory, "Format", "Golden", file);

    /// <summary>El archivo en el código fuente, que sólo escribe <see cref="Write_the_golden_files"/> en una máquina de desarrollo.</summary>
    private static string Source(string file, [CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "Golden", file);
}
