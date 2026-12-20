// Copyright (c) Tekium. Licensed under the MIT License.

using System.Buffers.Binary;
using TekiumDB.Indexing;
using TekiumDB.Storage;
using TekiumDB.Tests.Storage;

namespace TekiumDB.Tests.Indexing;

/// <summary>
/// El recorrido descendente de un rango (Fase 22): las mismas entradas que el ascendente, de la última a la primera.
/// Se compara con un <see cref="SortedDictionary{TKey,TValue}"/> invertido, en árboles de varios niveles.
/// </summary>
public sealed class BTreeDescendingTests
{
    private static readonly Comparer<byte[]> ByteOrder =
        Comparer<byte[]>.Create(static (a, b) => a.AsSpan().SequenceCompareTo(b));

    // Páginas de 4 KiB y caché chica: árboles de varios niveles y desalojo durante el recorrido.
    private static readonly PagerOptions SmallPages = new() { PageSize = PageSize.FromBytes(4096), CachePages = 64 };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task A_descending_range_is_the_model_reversed(int seed)
    {
        var random = new Random(seed);
        var model = new SortedDictionary<byte[], byte[]>(ByteOrder);
        await using var pager = await Pager.CreateAsync(TestDevice.Memory(), SmallPages, Ct);
        var tree = new BTree(pager);
        for (var batch = 0; batch < 12; batch++)
        {
            await using var tx = await pager.BeginWriteAsync(Ct);
            for (var i = 0; i < 400; i++)
            {
                var key = new byte[random.Next(1, 30)];
                random.NextBytes(key);
                key[0] = (byte)random.Next(0, 6);

                // Uno de cada veinte valores no cabe en la hoja: se lee de sus propias páginas.
                var value = new byte[random.Next(20) == 0 ? random.Next(5000, 9000) : random.Next(0, 200)];
                random.NextBytes(value);
                await tree.PutAsync(tx, key, value, Ct);
                model[key] = value;
            }

            // Dentro de la transacción, con sus escrituras sin confirmar.
            await AssertRangesAsync(tx, tx.Root, model, random);
            await tx.CommitAsync(Ct);
        }

        await AssertRangesAsync(pager, pager.Current.Root, model, random);
    }

    [Fact]
    public async Task A_descending_range_is_inclusive_at_the_start_and_exclusive_at_the_end()
    {
        await using var pager = await Pager.CreateAsync(TestDevice.Memory(), SmallPages, Ct);
        var tree = new BTree(pager);
        await using (var tx = await pager.BeginWriteAsync(Ct))
        {
            for (var i = 0; i < 5000; i++)
            {
                await tree.PutAsync(tx, Key(i * 3), Key(i), Ct);
            }

            await tx.CommitAsync(Ct);
        }

        var random = new Random(7);
        for (var round = 0; round < 50; round++)
        {
            var from = random.Next(-10, 15_010);
            var to = from + random.Next(0, 2000);
            var expected = Enumerable.Range(0, 5000).Select(i => i * 3).Where(k => k >= from && k < to).Reverse().ToList();

            var actual = await KeysAsync(BTree.RangeAsync(pager, pager.Current.Root, Key(from), Key(to), descending: true, Ct));

            Assert.Equal(expected, actual);
        }

        Assert.Equal(Enumerable.Range(0, 5000).Select(i => i * 3).Reverse(), await KeysAsync(BTree.RangeAsync(pager, pager.Current.Root, default, default, descending: true, Ct)));
        Assert.Equal(3000 * 3 - 3, (await KeysAsync(BTree.RangeAsync(pager, pager.Current.Root, default, Key(3000 * 3), descending: true, Ct)))[0]);
        Assert.Equal(14_997, (await KeysAsync(BTree.RangeAsync(pager, pager.Current.Root, Key(12_000), default, descending: true, Ct)))[0]);
    }

    [Fact]
    public async Task An_empty_tree_and_an_empty_range_give_nothing()
    {
        await using var pager = await Pager.CreateAsync(TestDevice.Memory(), SmallPages, Ct);
        Assert.Empty(await KeysAsync(BTree.RangeAsync(pager, pager.Current.Root, default, default, descending: true, Ct)));

        var tree = new BTree(pager);
        await using (var tx = await pager.BeginWriteAsync(Ct))
        {
            await tree.PutAsync(tx, Key(10), Key(1), Ct);
            await tx.CommitAsync(Ct);
        }

        Assert.Empty(await KeysAsync(BTree.RangeAsync(pager, pager.Current.Root, Key(11), Key(20), descending: true, Ct)));
        Assert.Empty(await KeysAsync(BTree.RangeAsync(pager, pager.Current.Root, Key(0), Key(10), descending: true, Ct)));
        Assert.Equal([10], await KeysAsync(BTree.RangeAsync(pager, pager.Current.Root, Key(10), Key(11), descending: true, Ct)));
    }

    [Fact]
    public async Task Taking_the_last_few_reads_a_few_pages_not_the_whole_range()
    {
        await using var pager = await Pager.CreateAsync(TestDevice.Memory(), SmallPages, Ct);
        var tree = new BTree(pager);
        await using (var tx = await pager.BeginWriteAsync(Ct))
        {
            for (var i = 0; i < 50_000; i++)
            {
                await tree.PutAsync(tx, Key(i), new byte[40], Ct);
            }

            await tx.CommitAsync(Ct);
        }

        var source = new CountingSource(pager);
        var taken = new List<int>();
        await foreach (var entry in BTree.RangeAsync(source, pager.Current.Root, default, default, descending: true, Ct))
        {
            taken.Add(BinaryPrimitives.ReadInt32BigEndian(entry.Key.Span) ^ int.MinValue);
            if (taken.Count == 10)
            {
                break;
            }
        }

        Assert.Equal(Enumerable.Range(49_990, 10).Reverse(), taken);
        Assert.True(source.Pins < 10, $"Took 10 entries pinning {source.Pins} pages.");
    }

    private static async Task AssertRangesAsync(IPageSource source, PageNumber root, SortedDictionary<byte[], byte[]> model, Random random)
    {
        var keys = model.Keys.ToArray();
        for (var round = 0; round < 25; round++)
        {
            // Límites que existen y que no, y a veces sin límite de un lado.
            byte[] from = round % 5 == 0 ? [] : Bound(keys, random);
            byte[] to = round % 7 == 0 ? [] : Bound(keys, random);
            if (from.Length > 0 && to.Length > 0 && ByteOrder.Compare(from, to) > 0)
            {
                (from, to) = (to, from);
            }

            var expected = model
                .Where(e => (from.Length == 0 || ByteOrder.Compare(e.Key, from) >= 0) && (to.Length == 0 || ByteOrder.Compare(e.Key, to) < 0))
                .Reverse()
                .ToList();

            var actual = new List<(byte[] Key, byte[] Value)>();
            await foreach (var entry in BTree.RangeAsync(source, root, from, to, descending: true, Ct))
            {
                actual.Add((entry.Key.ToArray(), entry.Value.ToArray()));
            }

            Assert.Equal(expected.Count, actual.Count);
            for (var i = 0; i < expected.Count; i++)
            {
                Assert.True(expected[i].Key.AsSpan().SequenceEqual(actual[i].Key), $"Entry {i} has another key.");
                Assert.True(expected[i].Value.AsSpan().SequenceEqual(actual[i].Value), $"Entry {i} has another value.");
            }
        }
    }

    private static byte[] Bound(byte[][] keys, Random random)
    {
        if (keys.Length > 0 && random.Next(2) == 0)
        {
            return keys[random.Next(keys.Length)];
        }

        var bound = new byte[random.Next(1, 30)];
        random.NextBytes(bound);
        bound[0] = (byte)random.Next(0, 7);
        return bound;
    }

    private static byte[] Key(int value)
    {
        var key = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(key, value ^ int.MinValue);
        return key;
    }

    private static async Task<List<int>> KeysAsync(IAsyncEnumerable<BTreeEntry> entries)
    {
        var keys = new List<int>();
        await foreach (var entry in entries)
        {
            keys.Add(BinaryPrimitives.ReadInt32BigEndian(entry.Key.Span) ^ int.MinValue);
        }

        return keys;
    }

    /// <summary>Cuenta las páginas que se piden, por cualquiera de los dos caminos.</summary>
    private sealed class CountingSource(IPageSource inner) : IPageSource
    {
        public int Pins { get; private set; }

        public bool TryPin(PageNumber number, out PageLease lease)
        {
            Pins++;
            return inner.TryPin(number, out lease);
        }

        public ValueTask<PageLease> PinAsync(PageNumber number, CancellationToken cancellationToken)
        {
            Pins++;
            return inner.PinAsync(number, cancellationToken);
        }
    }
}
