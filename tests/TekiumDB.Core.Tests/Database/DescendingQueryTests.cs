// Copyright (c) Tekium. Licensed under the MIT License.

namespace TekiumDB.Tests.Database;

/// <summary>
/// <see cref="TkOrder.Descending"/> (Fase 22): las mismas filas que en orden ascendente, al revés, llegue la consulta
/// por la llave, por un índice, por un zone map o recorriendo la tabla; también dentro de una transacción de escritura.
/// </summary>
public sealed class DescendingQueryTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Through_an_index_the_rows_come_in_the_reverse_order_of_the_index()
    {
        await using var database = await TekiumDb.OpenAsync(new DbOptions { InMemory = true }, Ct);
        var table = database.Table<Listed>();
        await InsertListedAsync(database, 3000);

        var filter = Listed.Fields.Owner.EqualTo(2).And(Listed.Fields.At.Between(Epoch.AddMinutes(100), Epoch.AddMinutes(2500)));
        Assert.Equal(new TkPlan(TkAccess.IndexScan, "by_owner_at"), await table.ExplainAsync(filter, Ct));

        var ascending = await ToListAsync(table.QueryAsync(filter, Ct));
        var descending = await ToListAsync(table.QueryAsync(filter, TkOrder.Descending, Ct));

        Assert.NotEmpty(ascending);
        Assert.Equal(ascending.AsEnumerable().Reverse().Select(r => r.Id), descending.Select(r => r.Id));
        Assert.Equal(descending.OrderByDescending(r => r.At).Select(r => r.At), descending.Select(r => r.At));
        Assert.All(descending, r => Assert.Equal(2, r.Owner));
    }

    [Fact]
    public async Task By_key_and_scanning_the_table_the_rows_come_in_reverse_key_order()
    {
        await using var database = await TekiumDb.OpenAsync(new DbOptions { InMemory = true }, Ct);
        var readings = database.Table<Reading>();
        await using (var writer = await database.BeginWriteAsync(Ct))
        {
            for (var i = 0; i < 2000; i++)
            {
                await readings.InsertAsync(writer, new Reading { Id = i, At = Epoch.AddMinutes(i), Value = i % 7 }, Ct);
            }

            await writer.CommitAsync(Ct);
        }

        var byKey = Reading.Fields.Id.Between(150, 1700);
        var scan = Reading.Fields.Value.EqualTo(3);
        Assert.Equal(TkAccess.KeyRange, (await readings.ExplainAsync(byKey, Ct)).Access);
        Assert.Equal(TkAccess.TableScan, (await readings.ExplainAsync(scan, Ct)).Access);

        Assert.Equal(Enumerable.Range(150, 1551).Reverse().Select(i => (long)i), (await ToListAsync(readings.QueryAsync(byKey, TkOrder.Descending, Ct))).Select(r => r.Id));
        Assert.Equal(
            (await ToListAsync(readings.QueryAsync(scan, Ct))).AsEnumerable().Reverse().Select(r => r.Id),
            (await ToListAsync(readings.QueryAsync(scan, TkOrder.Descending, Ct))).Select(r => r.Id));
    }

    [Fact]
    public async Task Through_a_zone_map_the_rows_come_in_reverse_key_order()
    {
        await using var database = await TekiumDb.OpenAsync(new DbOptions { InMemory = true }, Ct);
        var readings = database.Table<Reading>();
        await using (var writer = await database.BeginWriteAsync(Ct))
        {
            // Las llaves no siguen la fecha: el zone map junta tramos separados de la tabla.
            for (var i = 0; i < 3000; i++)
            {
                await readings.InsertAsync(writer, new Reading { Id = (i * 7919L) % 3000, At = Epoch.AddMinutes(i) }, Ct);
            }

            await writer.CommitAsync(Ct);
        }

        var range = Reading.Fields.At.Between(Epoch.AddMinutes(400), Epoch.AddMinutes(900));
        Assert.Equal(TkAccess.ZoneScan, (await readings.ExplainAsync(range, Ct)).Access);

        var ascending = await ToListAsync(readings.QueryAsync(range, Ct));
        var descending = await ToListAsync(readings.QueryAsync(range, TkOrder.Descending, Ct));

        Assert.Equal(501, descending.Count);
        Assert.Equal(ascending.AsEnumerable().Reverse().Select(r => r.Id), descending.Select(r => r.Id));
    }

    [Fact]
    public async Task Inside_a_write_transaction_its_own_rows_are_in_the_descending_order_too()
    {
        await using var database = await TekiumDb.OpenAsync(new DbOptions { InMemory = true }, Ct);
        var table = database.Table<Listed>();
        await InsertListedAsync(database, 500);

        await using var writer = await database.BeginWriteAsync(Ct);
        var nuevo = new Listed { Id = Guid.CreateVersion7(), Owner = 1, At = Epoch.AddDays(30), Number = -1 };
        await table.InsertAsync(writer, nuevo, Ct);

        var first = await FirstAsync(table.QueryAsync(writer, Listed.Fields.Owner.EqualTo(1), TkOrder.Descending, Ct));

        Assert.Equal(nuevo.Id, first.Id);
    }

    [Fact]
    public async Task Ascending_is_the_order_without_saying_any()
    {
        await using var database = await TekiumDb.OpenAsync(new DbOptions { InMemory = true }, Ct);
        var table = database.Table<Listed>();
        await InsertListedAsync(database, 300);
        var filter = Listed.Fields.Owner.EqualTo(0);

        Assert.Equal(
            (await ToListAsync(table.QueryAsync(filter, Ct))).Select(r => r.Id),
            (await ToListAsync(table.QueryAsync(filter, TkOrder.Ascending, Ct))).Select(r => r.Id));
    }

    private static async Task InsertListedAsync(TekiumDb database, int count)
    {
        var table = database.Table<Listed>();
        var random = new Random(5);
        await using var writer = await database.BeginWriteAsync(Ct);
        for (var i = 0; i < count; i++)
        {
            await table.InsertAsync(writer, new Listed { Id = Guid.CreateVersion7(), Owner = i % 3, At = Epoch.AddMinutes(random.Next(0, 3000)), Number = i }, Ct);
        }

        await writer.CommitAsync(Ct);
    }

    private static async Task<List<T>> ToListAsync<T>(IAsyncEnumerable<T> rows)
    {
        var list = new List<T>();
        await foreach (var row in rows)
        {
            list.Add(row);
        }

        return list;
    }

    private static async Task<T> FirstAsync<T>(IAsyncEnumerable<T> rows)
    {
        await foreach (var row in rows)
        {
            return row;
        }

        throw new InvalidOperationException("No rows.");
    }
}
