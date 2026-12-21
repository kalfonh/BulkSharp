namespace BulkSharp.UnitTests.Processors;

internal static class OperationRepositoryMockExtensions
{
    /// <summary>
    /// Moq does not run default interface members, so a bare mock would lose every claim.
    /// This makes TryClaimAsync behave like a real repository over whatever GetByIdAsync returns.
    /// </summary>
    public static Mock<IBulkOperationRepository> SetupClaimFromStoredOperation(this Mock<IBulkOperationRepository> mock)
    {
        mock.Setup(x => x.TryClaimAsync(It.IsAny<Guid>(), It.IsAny<BulkOperationStatus>(), It.IsAny<BulkOperationStatus>(), It.IsAny<CancellationToken>()))
            .Returns(async (Guid id, BulkOperationStatus expected, BulkOperationStatus next, CancellationToken ct) =>
            {
                var stored = await mock.Object.GetByIdAsync(id, ct);
                if (stored is null || stored.Status != expected)
                    return false;
                stored.Status = next;
                stored.StartedAt ??= DateTime.UtcNow;
                return true;
            });
        return mock;
    }
}
