namespace BulkSharp.Core.Constants;

/// <summary>
/// Maximum lengths of the text fields BulkSharp persists.
/// </summary>
/// <remarks>
/// These are the column sizes of the SQL Server schema created by
/// <c>BulkSharp.Data.EntityFramework</c>. API validation, the operation service and the
/// domain model all read them from here, so a value that passes validation always fits
/// its column. Free-text fields that BulkSharp produces itself (error messages, event
/// messages) are truncated to the limit instead of being rejected, so a long exception
/// message can no longer make the final status write fail.
/// </remarks>
public static class BulkSharpLimits
{
    /// <summary>Operation name on an operation (<c>BulkOperations.OperationName</c>).</summary>
    public const int OperationNameMaxLength = 100;

    /// <summary>User who created an operation (<c>BulkOperations.CreatedBy</c>).</summary>
    public const int CreatedByMaxLength = 100;

    /// <summary>Uploaded file name recorded on an operation (<c>BulkOperations.FileName</c>).</summary>
    public const int FileNameMaxLength = 200;

    /// <summary>Service that owns an operation, from <c>BulkSharpOptions.ServiceName</c> (<c>BulkOperations.Source</c>).</summary>
    public const int SourceMaxLength = 200;

    /// <summary>
    /// Error message on an operation or a row record (<c>BulkOperations.ErrorMessage</c>,
    /// <c>BulkRowRecords.ErrorMessage</c>). Longer messages are truncated.
    /// </summary>
    public const int ErrorMessageMaxLength = 2000;

    /// <summary>Original file name of a stored file (<c>BulkFiles.OriginalFileName</c>).</summary>
    public const int OriginalFileNameMaxLength = 500;

    /// <summary>Storage provider name of a stored file (<c>BulkFiles.StorageProvider</c>).</summary>
    public const int StorageProviderMaxLength = 50;

    /// <summary>Content type of a stored file (<c>BulkFiles.ContentType</c>).</summary>
    public const int ContentTypeMaxLength = 100;

    /// <summary>User who uploaded a stored file (<c>BulkFiles.UploadedBy</c>).</summary>
    public const int UploadedByMaxLength = 100;

    /// <summary>Row identifier on a row record (<c>BulkRowRecords.RowId</c>).</summary>
    public const int RowIdMaxLength = 200;

    /// <summary>Step name on a row record (<c>BulkRowRecords.StepName</c>).</summary>
    public const int StepNameMaxLength = 200;

    /// <summary>Signal key on a row record (<c>BulkRowRecords.SignalKey</c>).</summary>
    public const int SignalKeyMaxLength = 500;

    /// <summary>Operation name on a stored event (<c>BulkOperationEvents.OperationName</c>).</summary>
    public const int EventOperationNameMaxLength = 200;

    /// <summary>Event type on a stored event (<c>BulkOperationEvents.Type</c>).</summary>
    public const int EventTypeMaxLength = 50;

    /// <summary>Message on a stored event (<c>BulkOperationEvents.Message</c>). Longer messages are truncated.</summary>
    public const int EventMessageMaxLength = 2000;

    /// <summary>Marks the end of a value that was cut to fit its column.</summary>
    internal const char TruncationMarker = '…';

    /// <summary>
    /// Shortens <paramref name="value"/> to at most <paramref name="maxLength"/> characters,
    /// ending it with <see cref="TruncationMarker"/> when anything was cut. Never splits a
    /// surrogate pair.
    /// </summary>
    internal static string Truncate(string value, int maxLength)
    {
        if (value.Length <= maxLength)
            return value;

        var keep = maxLength - 1;
        if (keep > 0 && char.IsHighSurrogate(value[keep - 1]))
            keep--;

        return string.Concat(value.AsSpan(0, keep), TruncationMarker.ToString());
    }

    /// <inheritdoc cref="Truncate(string, int)"/>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(value))]
    internal static string? TruncateOrNull(string? value, int maxLength)
        => value is null ? null : Truncate(value, maxLength);
}
