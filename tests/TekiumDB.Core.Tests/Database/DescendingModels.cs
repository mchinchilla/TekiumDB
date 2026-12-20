// Copyright (c) Tekium. Licensed under the MIT License.

namespace TekiumDB.Tests.Database;

/// <summary>Documentos de varios dueños, listados por dueño y fecha: el caso del Edge de Tekium FE (Fase 22).</summary>
[TkTable("listed")]
[TkIndex(nameof(Owner), nameof(At), Name = "by_owner_at")]
public sealed partial record Listed
{
    [TkKey]
    public Guid Id { get; set; }

    public int Owner { get; set; }

    public DateTimeOffset At { get; set; }

    public long Number { get; set; }
}
