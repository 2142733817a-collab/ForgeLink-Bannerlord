namespace ForgeLink.Editor
{
    // The common ledger can account for different inverse-plan types without
    // depending on their engine-specific implementation.
    internal interface IAiUndoRecord { int Samples { get; } }
}
