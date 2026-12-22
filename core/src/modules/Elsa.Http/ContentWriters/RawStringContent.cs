using System.Net.Http.Headers;
using System.Text;

namespace Elsa.Http.ContentWriters;

/// <summary>
/// HTTP content based on a string that preserves the provided media type as-is (no automatic charset parameter).
/// When the media type declares a charset (e.g. <c>text/xml; charset=utf-8</c>), the body is encoded with that charset so the bytes match the header.
/// Uses a pre-encoded byte array to guarantee Content-Length == bytes written.
/// </summary>
public sealed class RawStringContent : ByteArrayContent
{
    public RawStringContent(string content, Encoding encoding, string mediaType)
        : this(content, encoding, ParseMediaType(mediaType))
    {
    }

    private RawStringContent(string content, Encoding encoding, MediaTypeHeaderValue mediaType)
        : base(GetBytes(content, GetDeclaredEncoding(mediaType) ?? encoding))
    {
        // Set media type exactly as provided: a charset parameter is only present when the caller declared one.
        Headers.ContentType = mediaType;
    }

    private static MediaTypeHeaderValue ParseMediaType(string mediaType)
    {
        if (!MediaTypeHeaderValue.TryParse(mediaType, out var parsed))
            throw new ArgumentException($"Invalid media type '{mediaType}'.", nameof(mediaType));

        return parsed;
    }

    private static Encoding? GetDeclaredEncoding(MediaTypeHeaderValue mediaType)
    {
        var charset = mediaType.CharSet?.Trim('"');

        if (string.IsNullOrEmpty(charset))
            return null;

        try
        {
            return Encoding.GetEncoding(charset);
        }
        catch (ArgumentException e)
        {
            throw new ArgumentException($"Unknown charset '{charset}' in media type '{mediaType}'.", nameof(mediaType), e);
        }
    }

    private static byte[] GetBytes(string content, Encoding encoding)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(encoding);

        // Encoding.GetBytes never includes a BOM/preamble (only GetPreamble() returns it), so this is safe.
        return encoding.GetBytes(content);
    }
}
