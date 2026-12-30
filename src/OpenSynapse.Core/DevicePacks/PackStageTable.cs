using System.Collections.Immutable;

namespace OpenSynapse.Core.DevicePacks;

public readonly record struct PackDpiStage(byte Number, int X, int Y, int Z = 0);

/// <summary>One connection's immutable, one-based rows. A duplicate sensitivity does not identify a stage.</summary>
public sealed record PackStageTable(byte ActiveStage, ImmutableArray<PackDpiStage> Stages)
{
    // Observed indicators, not part of the DPI settings saved to a profile.
    public ImmutableArray<(byte R, byte G, byte B)> Colors { get; init; } = [];

    public bool Fits(PackDpiRange range) => Fits(range, preserveMetadata: false);

    internal bool Fits(PackDpiRange range, bool preserveMetadata)
    {
        if (Stages.IsDefaultOrEmpty || Stages.Length < range.MinCount || Stages.Length > range.MaxCount ||
            ActiveStage < 1 || ActiveStage > Stages.Length) return false;
        for (int i = 0; i < Stages.Length; i++)
        {
            var row = Stages[i];
            if (row.Number != i + 1 || (preserveMetadata ? (uint)row.Z > ushort.MaxValue : row.Z != 0) || !range.Accepts(row.X, row.Y)) return false;
        }
        return true;
    }

    public bool Matches(PackStageTable? other) => other?.ActiveStage == ActiveStage && Stages.SequenceEqual(other.Stages);
}
