using BulkSharp.Core.Abstractions.Events;
using BulkSharp.Core.Abstractions.Operations;
using BulkSharp.Core.Abstractions.Storage;
using BulkSharp.Core.Abstractions.DataFormats;
using BulkSharp.Core.Domain.Operations;
using BulkSharp.Processing.Processors;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using BulkSharp.UnitTests.Processors;

namespace BulkSharp.UnitTests;

[Trait("Category", "Unit")]
public class BulkOperationProcessorTests
{
    private readonly Mock<IBulkOperationRepository> _operationRepositoryMock;
    private readonly Mock<IBulkOperationDiscovery> _operationDiscoveryMock;
    private readonly Mock<IBulkOperationEventDispatcher> _eventDispatcherMock;
    private readonly Mock<ILogger<BulkOperationProcessor>> _loggerMock;
    private readonly Mock<IServiceProvider> _serviceProviderMock;
    private readonly BulkOperationProcessor _processor;

    public BulkOperationProcessorTests()
    {
        _operationRepositoryMock = new Mock<IBulkOperationRepository>();
        _operationDiscoveryMock = new Mock<IBulkOperationDiscovery>();
        _eventDispatcherMock = new Mock<IBulkOperationEventDispatcher>();
        _loggerMock = new Mock<ILogger<BulkOperationProcessor>>();
        _loggerMock.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        _serviceProviderMock = new Mock<IServiceProvider>();

        // Default: this instance wins the claim, which moves the stored operation to the new status.
        _operationRepositoryMock.SetupClaimFromStoredOperation();

        _processor = new BulkOperationProcessor(
            _operationRepositoryMock.Object,
            _operationDiscoveryMock.Object,
            _eventDispatcherMock.Object,
            _loggerMock.Object,
            _serviceProviderMock.Object);
    }

    [Fact]
    public async Task ProcessOperationAsync_WithNonExistentOperation_ShouldLogError()
    {
        // Arrange
        var operationId = Guid.NewGuid();
        _operationRepositoryMock.Setup(x => x.GetByIdAsync(operationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((BulkOperation?)null);

        // Act
        await _processor.ProcessOperationAsync(operationId);

        // Assert
        _loggerMock.Verify(
            x => x.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v != null && v.ToString()!.Contains("not found")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task ProcessOperationAsync_WithUnregisteredOperation_ShouldUpdateStatusToFailed()
    {
        // Arrange
        var operation = new BulkOperation
        {
            Id = Guid.NewGuid(),
            OperationName = "TestOperation",
            Status = BulkOperationStatus.Pending
        };

        _operationRepositoryMock.Setup(x => x.GetByIdAsync(operation.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(operation);

        // Discovery mock returns null — operation type is not registered
        _operationDiscoveryMock.Setup(x => x.GetOperation("TestOperation"))
            .Returns((BulkSharp.Core.Domain.Discovery.BulkOperationInfo?)null);

        // Act
        await _processor.ProcessOperationAsync(operation.Id);

        // Assert — processor should catch the error and mark the operation as Failed
        operation.Status.Should().Be(BulkOperationStatus.Failed);
        operation.ErrorMessage.Should().Contain("not found");
        _operationRepositoryMock.Verify(
            x => x.UpdateAsync(
                It.Is<BulkOperation>(op => op.Status == BulkOperationStatus.Failed),
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
    }

    [Fact]
    public async Task ProcessOperationAsync_AlreadyCompleted_DoesNotReprocess()
    {
        // Arrange
        var operation = new BulkOperation
        {
            Id = Guid.NewGuid(),
            OperationName = "TestOperation",
            Status = BulkOperationStatus.Completed
        };

        _operationRepositoryMock.Setup(x => x.GetByIdAsync(operation.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(operation);

        // Act
        await _processor.ProcessOperationAsync(operation.Id);

        // Assert — should not attempt any state transitions or updates
        _operationRepositoryMock.Verify(
            x => x.UpdateAsync(It.IsAny<BulkOperation>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _operationDiscoveryMock.Verify(
            x => x.GetOperation(It.IsAny<string>()),
            Times.Never);
    }

    [Fact]
    public async Task ProcessOperationAsync_AlreadyRunning_DoesNotReprocess()
    {
        // Arrange
        var operation = new BulkOperation
        {
            Id = Guid.NewGuid(),
            OperationName = "TestOperation",
            Status = BulkOperationStatus.Running
        };

        _operationRepositoryMock.Setup(x => x.GetByIdAsync(operation.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(operation);

        // Act
        await _processor.ProcessOperationAsync(operation.Id);

        // Assert
        _operationRepositoryMock.Verify(
            x => x.UpdateAsync(It.IsAny<BulkOperation>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ProcessOperationAsync_WhenCancelled_TransitionsToCancelled()
    {
        // Arrange
        var operation = new BulkOperation
        {
            Id = Guid.NewGuid(),
            OperationName = "TestOperation",
            Status = BulkOperationStatus.Pending
        };

        _operationRepositoryMock.Setup(x => x.GetByIdAsync(operation.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(operation);

        _operationDiscoveryMock.Setup(x => x.GetOperation("TestOperation"))
            .Returns(new BulkSharp.Core.Domain.Discovery.BulkOperationInfo
            {
                Name = "TestOperation",
                OperationType = typeof(TestOperation),
                MetadataType = typeof(TestMetadata),
                RowType = typeof(TestRow)
            });

        // Resolve the operation type but throw cancellation when transitioning
        _serviceProviderMock.Setup(x => x.GetService(typeof(TestOperation)))
            .Throws(new OperationCanceledException());

        // Act
        await _processor.ProcessOperationAsync(operation.Id);

        // Assert
        operation.Status.Should().Be(BulkOperationStatus.Cancelled);
        _operationRepositoryMock.Verify(
            x => x.UpdateAsync(
                It.Is<BulkOperation>(op => op.Status == BulkOperationStatus.Cancelled),
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
    }

    [Fact]
    public async Task ProcessOperationAsync_WhenProcessorThrows_TransitionsToFailed()
    {
        // Arrange
        var operation = new BulkOperation
        {
            Id = Guid.NewGuid(),
            OperationName = "TestOperation",
            Status = BulkOperationStatus.Pending
        };

        _operationRepositoryMock.Setup(x => x.GetByIdAsync(operation.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(operation);

        _operationDiscoveryMock.Setup(x => x.GetOperation("TestOperation"))
            .Returns(new BulkSharp.Core.Domain.Discovery.BulkOperationInfo
            {
                Name = "TestOperation",
                OperationType = typeof(TestOperation),
                MetadataType = typeof(TestMetadata),
                RowType = typeof(TestRow)
            });

        _serviceProviderMock.Setup(x => x.GetService(typeof(TestOperation)))
            .Throws(new InvalidOperationException("Test failure"));

        // Act
        await _processor.ProcessOperationAsync(operation.Id);

        // Assert
        operation.Status.Should().Be(BulkOperationStatus.Failed);
        operation.ErrorMessage.Should().Contain("Test failure");
    }

    [Fact]
    public async Task ProcessOperationAsync_WhenEventDispatchFails_StillPersistsTerminalState()
    {
        // Arrange
        var operation = new BulkOperation
        {
            Id = Guid.NewGuid(),
            OperationName = "TestOperation",
            Status = BulkOperationStatus.Pending
        };

        _operationRepositoryMock.Setup(x => x.GetByIdAsync(operation.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(operation);

        _operationDiscoveryMock.Setup(x => x.GetOperation("TestOperation"))
            .Returns((BulkSharp.Core.Domain.Discovery.BulkOperationInfo?)null);

        // Event dispatcher throws — should not prevent state persistence
        _eventDispatcherMock
            .Setup(x => x.DispatchAsync(It.IsAny<BulkSharp.Core.Domain.Events.BulkOperationEvent>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Event dispatch failed"));

        // Act
        await _processor.ProcessOperationAsync(operation.Id);

        // Assert — operation should still be marked as Failed (from the missing operation info)
        operation.Status.Should().Be(BulkOperationStatus.Failed);
        _operationRepositoryMock.Verify(
            x => x.UpdateAsync(
                It.Is<BulkOperation>(op => op.Status == BulkOperationStatus.Failed),
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
    }

    [Fact]
    public async Task ProcessOperationAsync_WhenClaimIsLost_DoesNotProcessOrWrite()
    {
        var operation = new BulkOperation
        {
            Id = Guid.NewGuid(),
            OperationName = "TestOperation",
            Status = BulkOperationStatus.Pending
        };

        _operationRepositoryMock.Setup(x => x.GetByIdAsync(operation.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(operation);
        _operationRepositoryMock
            .Setup(x => x.TryClaimAsync(operation.Id, BulkOperationStatus.Pending, BulkOperationStatus.Validating, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        await _processor.ProcessOperationAsync(operation.Id);

        _operationDiscoveryMock.Verify(x => x.GetOperation(It.IsAny<string>()), Times.Never);
        _operationRepositoryMock.Verify(
            x => x.UpdateAsync(It.IsAny<BulkOperation>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _eventDispatcherMock.Verify(
            x => x.DispatchAsync(It.IsAny<BulkSharp.Core.Domain.Events.BulkOperationEvent>(), It.IsAny<CancellationToken>()),
            Times.Never);
        operation.Status.Should().Be(BulkOperationStatus.Pending);
    }

    [Fact]
    public async Task ProcessOperationAsync_ClaimsPendingOperationAsValidating()
    {
        var operation = new BulkOperation
        {
            Id = Guid.NewGuid(),
            OperationName = "TestOperation",
            Status = BulkOperationStatus.Pending
        };

        _operationRepositoryMock.Setup(x => x.GetByIdAsync(operation.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(operation);
        _operationDiscoveryMock.Setup(x => x.GetOperation("TestOperation"))
            .Returns((BulkSharp.Core.Domain.Discovery.BulkOperationInfo?)null);

        await _processor.ProcessOperationAsync(operation.Id);

        _operationRepositoryMock.Verify(
            x => x.TryClaimAsync(operation.Id, BulkOperationStatus.Pending, BulkOperationStatus.Validating, It.IsAny<CancellationToken>()),
            Times.Once);
        operation.StartedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task ProcessOperationAsync_WhenAnotherWriterChangesStatus_KeepsTheirStatus()
    {
        var operationId = Guid.NewGuid();
        var stored = new BulkOperation
        {
            Id = operationId,
            OperationName = "TestOperation",
            Status = BulkOperationStatus.Cancelled,
            ProcessedRows = 10,
            SuccessfulRows = 10
        };

        // The processor reads the operation (a retry here), claims it, re-reads it as Running, then a write
        // conflicts with a cancel.
        var reads = 0;
        _operationRepositoryMock.Setup(x => x.GetByIdAsync(operationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => reads++ switch
            {
                0 => new BulkOperation { Id = operationId, OperationName = "TestOperation", Status = BulkOperationStatus.Retrying },
                1 => new BulkOperation { Id = operationId, OperationName = "TestOperation", Status = BulkOperationStatus.Running },
                _ => stored
            });
        _operationRepositoryMock.Setup(x => x.TryClaimAsync(operationId, BulkOperationStatus.Retrying, BulkOperationStatus.Running, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _operationDiscoveryMock.Setup(x => x.GetOperation("TestOperation"))
            .Returns(new BulkSharp.Core.Domain.Discovery.BulkOperationInfo
            {
                Name = "TestOperation",
                OperationType = typeof(TestOperation),
                MetadataType = typeof(TestMetadata),
                RowType = typeof(TestRow)
            });
        _serviceProviderMock.Setup(x => x.GetService(typeof(TestOperation)))
            .Throws(new BulkSharp.Core.Exceptions.BulkOperationConflictException(operationId, BulkOperationStatus.Running, BulkOperationStatus.Cancelled));

        BulkOperation? saved = null;
        _operationRepositoryMock.Setup(x => x.UpdateAsync(It.IsAny<BulkOperation>(), It.IsAny<CancellationToken>()))
            .Callback((BulkOperation op, CancellationToken _) => saved = op)
            .ReturnsAsync((BulkOperation op, CancellationToken _) => op);

        await _processor.ProcessOperationAsync(operationId);

        saved.Should().BeSameAs(stored, "only the stored row may be written back, with counters merged");
        saved!.Status.Should().Be(BulkOperationStatus.Cancelled);
        _eventDispatcherMock.Verify(
            x => x.DispatchAsync(It.IsAny<BulkSharp.Core.Domain.Events.BulkOperationFailedEvent>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _eventDispatcherMock.Verify(
            x => x.DispatchAsync(It.IsAny<BulkSharp.Core.Domain.Events.BulkOperationCompletedEvent>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ProcessOperationAsync_Retrying_ClaimsTheRetryBeforeRunningIt()
    {
        var operation = new BulkOperation { Id = Guid.NewGuid(), OperationName = "TestOperation", Status = BulkOperationStatus.Retrying };
        _operationRepositoryMock.Setup(x => x.GetByIdAsync(operation.Id, It.IsAny<CancellationToken>())).ReturnsAsync(operation);

        await _processor.ProcessOperationAsync(operation.Id);

        _operationRepositoryMock.Verify(
            x => x.TryClaimAsync(operation.Id, BulkOperationStatus.Retrying, BulkOperationStatus.Running, It.IsAny<CancellationToken>()),
            Times.Once);
        _operationDiscoveryMock.Verify(x => x.GetOperation("TestOperation"), Times.Once);
    }

    [Fact]
    public async Task ProcessOperationAsync_RetryClaimedElsewhere_DoesNotRunOrSave()
    {
        var operation = new BulkOperation { Id = Guid.NewGuid(), OperationName = "TestOperation", Status = BulkOperationStatus.Retrying };
        _operationRepositoryMock.Setup(x => x.GetByIdAsync(operation.Id, It.IsAny<CancellationToken>())).ReturnsAsync(operation);
        _operationRepositoryMock.Setup(x => x.TryClaimAsync(operation.Id, BulkOperationStatus.Retrying, BulkOperationStatus.Running, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        await _processor.ProcessOperationAsync(operation.Id);

        _operationDiscoveryMock.Verify(x => x.GetOperation(It.IsAny<string>()), Times.Never);
        _operationRepositoryMock.Verify(x => x.UpdateAsync(It.IsAny<BulkOperation>(), It.IsAny<CancellationToken>()), Times.Never);
        operation.Status.Should().Be(BulkOperationStatus.Retrying);
    }

    [Fact]
    public async Task ProcessOperationAsync_StatusChangingWhileDeciding_NeverProcessesWithoutWinningTheClaim()
    {
        // The in-memory store hands every worker the same live BulkOperation, so another worker's claim can change
        // its status while this worker is still deciding what to do. Here a background thread keeps flipping the
        // status between Pending and Validating (as racing claims would) and every claim is lost. Whatever status
        // the processor sees, it must either stop or claim; it must never go on to process. The processor used to
        // read the status three times, so it could see Pending at the "already running?" guard, Validating at the
        // "is it Pending?" check, skip the claim and process anyway. Against that code this test failed within a
        // second on net8.0 every time; the net10.0 JIT happens to merge the three reads, so it passed there.
        var operation = new BulkOperation { Id = Guid.NewGuid(), OperationName = "TestOperation", Status = BulkOperationStatus.Pending };
        var repository = new Mock<IBulkOperationRepository>();
        repository.Setup(x => x.GetByIdAsync(operation.Id, It.IsAny<CancellationToken>())).ReturnsAsync(operation);
        repository.Setup(x => x.TryClaimAsync(operation.Id, It.IsAny<BulkOperationStatus>(), It.IsAny<BulkOperationStatus>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var processedWithoutClaim = 0;
        var discovery = new Mock<IBulkOperationDiscovery>();
        discovery.Setup(x => x.GetOperation(It.IsAny<string>()))
            .Callback(() => Interlocked.Increment(ref processedWithoutClaim))
            .Returns((BulkSharp.Core.Domain.Discovery.BulkOperationInfo?)null);

        var processor = new BulkOperationProcessor(
            repository.Object, discovery.Object, _eventDispatcherMock.Object,
            new Mock<ILogger<BulkOperationProcessor>>().Object, _serviceProviderMock.Object);

        using var stop = new CancellationTokenSource();
        var flipper = Task.Factory.StartNew(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                operation.Status = BulkOperationStatus.Validating;
                operation.Status = BulkOperationStatus.Pending;
            }
        }, TaskCreationOptions.LongRunning);

        try
        {
            var budget = System.Diagnostics.Stopwatch.StartNew();
            while (budget.Elapsed < TimeSpan.FromSeconds(2) && Volatile.Read(ref processedWithoutClaim) == 0)
                await processor.ProcessOperationAsync(operation.Id);
        }
        finally
        {
            stop.Cancel();
            await flipper;
        }

        processedWithoutClaim.Should().Be(0, "a worker that did not win the claim must not process the operation");
    }

    // Test types for processor dispatch
    public class TestMetadata : IBulkMetadata
    {
        public Guid OperationId { get; set; }
    }

    public class TestRow : IBulkRow
    {
        public int RowNumber { get; set; }
        public string? RowId { get; set; }
    }

    [BulkOperation("TestOperation")]
    public class TestOperation : IBulkRowOperation<TestMetadata, TestRow>
    {
        public Task ValidateMetadataAsync(TestMetadata metadata, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task ValidateRowAsync(TestRow row, TestMetadata metadata, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task ProcessRowAsync(TestRow row, TestMetadata metadata, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}
