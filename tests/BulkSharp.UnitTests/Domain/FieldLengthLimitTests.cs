using BulkSharp.Core.Abstractions.Events;
using BulkSharp.Core.Configuration;
using BulkSharp.Core.Contracts;
using BulkSharp.Core.Domain.Events;
using BulkSharp.Data.EntityFramework;
using BulkSharp.Processing.Processors;
using BulkSharp.Processing.Services;
using BulkSharp.UnitTests.Processors;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BulkSharp.UnitTests.Domain;

/// <summary>
/// R-005: every persisted text field has one limit in <see cref="BulkSharpLimits"/>. Input is
/// rejected above it; messages BulkSharp writes itself are truncated to it, so a long exception
/// message cannot make the final status write fail and leave an operation stuck.
/// </summary>
[Trait("Category", "Unit")]
public class FieldLengthLimitTests
{
    private const int Limit = BulkSharpLimits.ErrorMessageMaxLength;

    [Fact]
    public void Truncate_ShortValue_IsUnchanged()
    {
        BulkSharpLimits.Truncate("boom", Limit).Should().Be("boom");
    }

    [Fact]
    public void Truncate_ValueAtLimit_IsUnchanged()
    {
        var value = new string('x', Limit);

        BulkSharpLimits.Truncate(value, Limit).Should().BeSameAs(value);
    }

    [Fact]
    public void Truncate_LongValue_FitsLimitAndEndsWithMarker()
    {
        var value = "start-" + new string('x', 3000);

        var result = BulkSharpLimits.Truncate(value, Limit);

        result.Should().HaveLength(Limit);
        result.Should().StartWith("start-");
        result[^1].Should().Be(BulkSharpLimits.TruncationMarker);
    }

    [Fact]
    public void Truncate_DoesNotSplitSurrogatePair()
    {
        // The cut would land between the two halves of the emoji.
        var value = new string('x', 8) + "😀" + new string('y', 10);

        var result = BulkSharpLimits.Truncate(value, 10);

        result.Should().Be(new string('x', 8) + BulkSharpLimits.TruncationMarker);
        result.Any(char.IsHighSurrogate).Should().BeFalse();
    }

    [Fact]
    public void BulkOperation_MarkFailed_TruncatesLongMessage()
    {
        var operation = new BulkOperation { Status = BulkOperationStatus.Validating };

        operation.MarkFailed(new string('e', 3000));

        operation.Status.Should().Be(BulkOperationStatus.Failed);
        operation.ErrorMessage.Should().HaveLength(Limit);
    }

    [Fact]
    public void BulkOperation_ErrorMessageSetter_TruncatesAndKeepsNull()
    {
        var operation = new BulkOperation { ErrorMessage = new string('e', 2500) };
        operation.ErrorMessage.Should().HaveLength(Limit);

        operation.ErrorMessage = null;
        operation.ErrorMessage.Should().BeNull();
    }

    [Fact]
    public void BulkOperation_FailedEvent_CarriesTruncatedMessage()
    {
        var operation = new BulkOperation { Status = BulkOperationStatus.Running };
        operation.MarkFailed(new string('e', 3000));

        var failed = operation.ToTerminalEvent().Should().BeOfType<BulkOperationFailedEvent>().Subject;

        failed.ErrorMessage.Should().HaveLength(Limit);
    }

    [Fact]
    public void BulkRowRecord_MarkFailed_TruncatesLongMessage()
    {
        var record = BulkRowRecord.CreateStep(Guid.NewGuid(), 1, "row-1", "step", 0);

        record.MarkFailed(new string('e', 5000), BulkErrorType.Processing);

        record.State.Should().Be(RowRecordState.Failed);
        record.ErrorMessage.Should().HaveLength(Limit);
    }

    [Fact]
    public void EventRecord_FromDto_TruncatesLongMessage()
    {
        // The store builds "Row 7: <error message>", which is longer than the error message limit.
        var dto = new OperationEventDto(0, Guid.NewGuid(), "op", "RowFailed",
            OperationEventSeverity.Error, "Row 7: " + new string('e', Limit), DateTime.UtcNow);

        var record = BulkOperationEventRecord.FromDto(dto);

        record.Message.Should().HaveLength(BulkSharpLimits.EventMessageMaxLength);
        record.Message.Should().StartWith("Row 7: ");
    }

    [Fact]
    public void EntityFrameworkModel_UsesTheSharedLimits()
    {
        using var context = new BulkSharpDbContext(new DbContextOptionsBuilder<BulkSharpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

        int? MaxLength<T>(string property) =>
            context.Model.FindEntityType(typeof(T))!.FindProperty(property)!.GetMaxLength();

        MaxLength<BulkOperation>(nameof(BulkOperation.OperationName)).Should().Be(BulkSharpLimits.OperationNameMaxLength);
        MaxLength<BulkOperation>(nameof(BulkOperation.CreatedBy)).Should().Be(BulkSharpLimits.CreatedByMaxLength);
        MaxLength<BulkOperation>(nameof(BulkOperation.FileName)).Should().Be(BulkSharpLimits.FileNameMaxLength);
        MaxLength<BulkOperation>(nameof(BulkOperation.Source)).Should().Be(BulkSharpLimits.SourceMaxLength);
        MaxLength<BulkOperation>(nameof(BulkOperation.ErrorMessage)).Should().Be(BulkSharpLimits.ErrorMessageMaxLength);
        MaxLength<BulkRowRecord>(nameof(BulkRowRecord.ErrorMessage)).Should().Be(BulkSharpLimits.ErrorMessageMaxLength);
        MaxLength<BulkRowRecord>(nameof(BulkRowRecord.RowId)).Should().Be(BulkSharpLimits.RowIdMaxLength);
        MaxLength<BulkRowRecord>(nameof(BulkRowRecord.StepName)).Should().Be(BulkSharpLimits.StepNameMaxLength);
        MaxLength<BulkRowRecord>(nameof(BulkRowRecord.SignalKey)).Should().Be(BulkSharpLimits.SignalKeyMaxLength);
        MaxLength<BulkOperationEventRecord>(nameof(BulkOperationEventRecord.Message)).Should().Be(BulkSharpLimits.EventMessageMaxLength);
    }

    /// <summary>
    /// R7b: a failure whose message is longer than the column used to make the final write fail,
    /// leaving the operation in its previous state. The repository here rejects over-long
    /// messages the way SQL Server does.
    /// </summary>
    [Fact]
    public async Task Processor_LongFailureMessage_StillPersistsFailedStatus()
    {
        var operation = new BulkOperation
        {
            Id = Guid.NewGuid(),
            // Discovery does not know this name, so the processor fails with a message that embeds it.
            OperationName = new string('n', 3000),
            Status = BulkOperationStatus.Pending
        };

        BulkOperationStatus? persistedStatus = null;
        var repository = new Mock<IBulkOperationRepository>();
        repository.Setup(r => r.GetByIdAsync(operation.Id, It.IsAny<CancellationToken>())).ReturnsAsync(operation);
        repository.SetupClaimFromStoredOperation();
        repository
            .Setup(r => r.UpdateAsync(It.IsAny<BulkOperation>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((BulkOperation op, CancellationToken _) =>
            {
                if (op.ErrorMessage?.Length > BulkSharpLimits.ErrorMessageMaxLength)
                    throw new InvalidOperationException("String or binary data would be truncated in column 'ErrorMessage'.");
                persistedStatus = op.Status;
                return op;
            });

        var discovery = new Mock<IBulkOperationDiscovery>();
        discovery.Setup(d => d.GetOperation(It.IsAny<string>())).Returns((BulkSharp.Core.Domain.Discovery.BulkOperationInfo?)null);

        var processor = new BulkOperationProcessor(
            repository.Object,
            discovery.Object,
            new Mock<IBulkOperationEventDispatcher>().Object,
            NullLogger<BulkOperationProcessor>.Instance,
            new Mock<IServiceProvider>().Object);

        await processor.ProcessOperationAsync(operation.Id);

        persistedStatus.Should().Be(BulkOperationStatus.Failed);
        operation.ErrorMessage.Should().HaveLength(BulkSharpLimits.ErrorMessageMaxLength);
    }

    [Theory]
    [InlineData("operationName")]
    [InlineData("createdBy")]
    [InlineData("fileName")]
    public async Task Service_Create_RejectsValuesLongerThanTheColumn(string field)
    {
        var repository = new Mock<IBulkOperationRepository>();
        var service = new BulkOperationService(
            repository.Object,
            new Mock<IBulkRowRecordRepository>().Object,
            new Mock<IManagedStorageProvider>().Object,
            new Mock<IBulkScheduler>().Object,
            new Mock<IBulkOperationDiscovery>().Object,
            new Mock<IServiceProvider>().Object,
            Options.Create(new BulkSharpOptions()),
            new Mock<IBulkRetryService>().Object,
            new Mock<IBulkExportService>().Object,
            new Mock<IBulkRowRetryHistoryRepository>().Object,
            NullLogger<BulkOperationService>.Instance);

        var operationName = field == "operationName" ? new string('o', BulkSharpLimits.OperationNameMaxLength + 1) : "op";
        var createdBy = field == "createdBy" ? new string('u', BulkSharpLimits.CreatedByMaxLength + 1) : "user";
        var fileName = field == "fileName" ? new string('f', BulkSharpLimits.FileNameMaxLength - 3) + ".csv" + "x" : "rows.csv";

        using var stream = new MemoryStream([1]);
        var act = () => service.CreateBulkOperationAsync(operationName, stream, fileName, "{}", createdBy);

        (await act.Should().ThrowAsync<ArgumentException>()).Which.ParamName.Should().Be(field);
        repository.Verify(r => r.CreateAsync(It.IsAny<BulkOperation>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
