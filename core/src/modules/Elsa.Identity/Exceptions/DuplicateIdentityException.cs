namespace Elsa.Identity.Exceptions;

/// <summary>
/// Thrown when creating or saving an identity entity (user, application, or role) collides with an
/// existing entity's unique identifier or name.
/// </summary>
public class DuplicateIdentityException : InvalidOperationException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DuplicateIdentityException"/> class.
    /// </summary>
    public DuplicateIdentityException(string message) : base(message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DuplicateIdentityException"/> class with an inner exception.
    /// </summary>
    public DuplicateIdentityException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
