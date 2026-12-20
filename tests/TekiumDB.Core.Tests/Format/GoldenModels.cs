// Copyright (c) Tekium. Licensed under the MIT License.

namespace TekiumDB.Tests.Format;

public enum GoldenKind : short
{
    First = 1,
    Second = 2,
    Third = 3,
}

/// <summary>
/// La fila de los archivos de referencia: un poco de cada tipo de columna, un índice único, uno compuesto,
/// uno sobre una ruta JSON y una restricción CHECK. No se cambia: los archivos de referencia se escribieron con ella.
/// </summary>
[TkTable("golden")]
[TkIndex(nameof(Kind), nameof(When))]
public sealed partial class GoldenRow
{
    [TkKey] public Guid Id { get; set; }

    [TkIndex(Unique = true)] public string Code { get; set; } = "";

    public string? Note { get; set; }
    public bool Flag { get; set; }
    public byte Small { get; set; }
    public short Short { get; set; }
    public int Number { get; set; }
    public long Big { get; set; }
    public ulong Unsigned { get; set; }
    public float Single { get; set; }
    public double Double { get; set; }
    public decimal Amount { get; set; }
    public char Letter { get; set; }
    public byte[] Bytes { get; set; } = [];
    public DateTime Moment { get; set; }
    public DateTimeOffset When { get; set; }
    public TimeSpan Span { get; set; }
    public DateOnly Day { get; set; }
    public TimeOnly Time { get; set; }
    public GoldenKind Kind { get; set; }
    public int? Maybe { get; set; }

    [TkJsonIndex("$.sku", Name = "by_sku")]
    public TkJson Doc { get; set; }

    [TkJsonText] public TkJson Text { get; set; }

    [TkCheck] public bool AmountIsNotNegative => Amount >= 0;

    /// <summary>La fila número <paramref name="i"/>: se calcula, así que el archivo y la prueba no pueden discrepar sobre qué se escribió.</summary>
    public static GoldenRow Make(int i)
    {
        var instant = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.FromHours(-6)).AddMinutes(i * 37);
        return new GoldenRow
        {
            Id = new Guid($"0193b6a0-0000-7000-8000-{i:D12}"),
            Code = $"G-{i:D4}",
            Note = i % 3 == 0 ? null : $"nota {i} — ñandú",
            Flag = i % 2 == 0,
            Small = (byte)(i % 256),
            Short = (short)(-i * 7),
            Number = i * 1_000,
            Big = (long)i * 10_000_000_000,
            Unsigned = ulong.MaxValue - (ulong)i,
            Single = i / 4f,
            Double = i / 3d,
            Amount = (i * 123.4567m) - 0.0001m + 0.0001m,
            Letter = (char)('a' + (i % 26)),
            Bytes = [.. Enumerable.Range(0, i % 17).Select(static b => (byte)(b * 13))],
            Moment = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(i),
            When = instant,
            Span = TimeSpan.FromSeconds(i * 61),
            Day = DateOnly.FromDateTime(instant.Date),
            Time = TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(i % 1440)),
            Kind = (GoldenKind)((i % 3) + 1),
            Maybe = i % 4 == 0 ? null : i,
            Doc = TkJson.Parse($$"""{"sku":"S{{i:D3}}","qty":{{i}},"tags":["a","b"]}"""),
            Text = TkJson.Parse($$"""{ "z": {{i}}, "a": "texto" }"""),
        };
    }
}
