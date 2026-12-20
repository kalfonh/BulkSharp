using BulkSharp.Core.Domain.Operations;
using FluentAssertions;

namespace BulkSharp.UnitTests.Domain;

[Trait("Category", "Unit")]
public class BulkOperationTransitionTests
{
    public static TheoryData<BulkOperationStatus, BulkOperationStatus> AllPairs()
    {
        var data = new TheoryData<BulkOperationStatus, BulkOperationStatus>();
        foreach (var from in Enum.GetValues<BulkOperationStatus>())
            foreach (var to in Enum.GetValues<BulkOperationStatus>())
                data.Add(from, to);
        return data;
    }

    [Theory]
    [MemberData(nameof(AllPairs))]
    public void CanTransition_MatchesTheMarkMethods(BulkOperationStatus from, BulkOperationStatus to)
    {
        var expected = MarkMethodMovesTo(from, to);

        BulkOperation.CanTransition(from, to).Should().Be(expected,
            $"CanTransition({from}, {to}) must agree with what the MarkXxx() methods allow");
    }

    [Fact]
    public void CanTransition_NeverAllowsAStatusToItself()
    {
        foreach (var status in Enum.GetValues<BulkOperationStatus>())
            BulkOperation.CanTransition(status, status).Should().BeFalse();
    }

    /// <summary>Runs the MarkXxx() method that leads to <paramref name="to"/> and reports whether the status changed to it.</summary>
    private static bool MarkMethodMovesTo(BulkOperationStatus from, BulkOperationStatus to)
    {
        if (from == to)
            return false;

        var operation = new BulkOperation { Status = from };
        if (to == BulkOperationStatus.CompletedWithErrors)
            operation.FailedRows = 1;

        try
        {
            switch (to)
            {
                case BulkOperationStatus.Validating: operation.MarkValidating(); break;
                case BulkOperationStatus.Running: operation.MarkRunning(); break;
                case BulkOperationStatus.Completed:
                case BulkOperationStatus.CompletedWithErrors: operation.MarkCompleted(); break;
                case BulkOperationStatus.Failed: operation.MarkFailed("x"); break;
                case BulkOperationStatus.Cancelled: operation.MarkCancelled(); break;
                case BulkOperationStatus.Retrying: operation.MarkRetrying(); break;
                case BulkOperationStatus.Pending: return false; // nothing moves an operation back to Pending
            }
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        return operation.Status == to;
    }
}
