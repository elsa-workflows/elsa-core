using Elsa.Workflows.Runtime.Options;

namespace Elsa.Workflows.Runtime;

public class NewBookmarkQueueItem
{
    /// <summary>
    /// The workflow instance ID owning the bookmark to resume.
    /// </summary>
    public string? WorkflowInstanceId { get; set; } = default!;

    /// <summary>
    /// The bookmark ID to resume.
    /// </summary>
    public string? BookmarkId { get; set; } = default!;

    /// <summary>
    /// A bookmark payload hash of the bookmark to resume.
    /// </summary>
    public string? StimulusHash { get; set; }

    /// <summary>
    /// The ID of the activity instance associated with the bookmark.
    /// </summary>
    public string? ActivityInstanceId { get; set; }

    /// <summary>
    /// The correlation ID that is associated with the bookmark if any.
    /// </summary>
    public string? CorrelationId { get; set; }

    /// <summary>
    /// The type name of the activity associated with the bookmark.
    /// </summary>
    public string? ActivityTypeName { get; set; }

    /// <summary>
    /// Any options to apply when resuming the bookmark.
    /// </summary>
    public ResumeBookmarkOptions? Options { get; set; }

    /// <summary>
    /// The tenant owning the bookmark. When set, it takes precedence over the ambient tenant,
    /// allowing host-level producers to enqueue into the correct tenant's queue.
    /// </summary>
    public string? TenantId { get; set; }
}