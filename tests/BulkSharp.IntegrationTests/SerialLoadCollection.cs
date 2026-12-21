namespace BulkSharp.IntegrationTests;

/// <summary>
/// Load-heavy tests (many workers racing, long row runs) join this collection so they run on their own, after the
/// parallel collections. Running them alongside the timing-based cancel tests could starve those tests' polling
/// on small CI runners.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SerialLoadCollection
{
    public const string Name = "Serial load tests";
}
