using System.Text.Json.Serialization;
using Elsa.Workflows.Exceptions;

// ReSharper disable NotAccessedPositionalProperty.Global

namespace Elsa.Workflows.State;

/// <summary>
/// A simplified, serializable model representing an exception.
/// </summary>
public record ExceptionState(
    Type Type,
    string Message,
    string? StackTrace,
    ExceptionState? InnerException)
{
    /// <summary>
    /// Gets privacy-safe structured exception metadata.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Metadata { get; init; }

    /// <summary>
    /// Constructor
    /// </summary>
    [JsonConstructor]
    public ExceptionState() : this(default!, default!, default, default)
    {
        
    }
    
    /// <summary>
    /// Creates a new <see cref="ExceptionState"/> from the specified exception. 
    /// </summary>
    public static ExceptionState? FromException(Exception? ex)
    {
        if (ex == null)
            return null;

        if (ex is BackgroundActivityException backgroundActivityException)
        {
            return backgroundActivityException.ExceptionState;
        }

        if (ex is ReconstructedFaultException reconstructedFaultException)
        {
            return reconstructedFaultException.ExceptionState;
        }

        var metadataProvider = ex as ISafeExceptionMetadataProvider;
        var metadata = metadataProvider?.GetSafeMetadata();
        var innerException = metadataProvider == null ? FromException(ex.InnerException) : null;

        return new ExceptionState(ex.GetType(), ex.Message, ex.StackTrace, innerException)
        {
            Metadata = metadata
        };
    }
}
