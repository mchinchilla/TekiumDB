// Copyright (c) Tekium. Licensed under the MIT License.

namespace TekiumDB;

/// <summary>The order a query returns its rows in, relative to whatever finds them: the index, or else the key.</summary>
public enum TkOrder
{
    /// <summary>In the order of the index or the key.</summary>
    Ascending = 0,

    /// <summary>
    /// The same rows from the last to the first. Stopping the enumeration reads nothing more, so the first few of a
    /// large range cost about as much as those few.
    /// </summary>
    Descending = 1,
}
