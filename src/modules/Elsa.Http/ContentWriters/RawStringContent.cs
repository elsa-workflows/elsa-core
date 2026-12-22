using System.Net.Http.Headers;
using System.Text;

namespace Elsa.Http.ContentWriters;

/// <summary>
/// HTTP content based on a string that preserves the provided media type as-is (no automatic charset parameter).
/// When the media type declares a charset, the body is encoded with that charset so the bytes match the header.
/// Uses a pre-encoded byte array to guarantee Content-Length == bytes written.
/// </summary>
public sealed class RawStringContent : ByteArrayContent
{
    public RawStringContent(string content, Encoding encoding, string mediaType)
        : this(content, encoding, ParseMediaType(mediaType))
    {
    }

    private RawStringContent(string content, Encoding encoding, MediaTypeHeaderValue contentType)
        : base(GetBytes(content, ResolveEncoding(contentType, encoding)))
    {
        // Set media type exactly as provided; a charset parameter is only present when the caller specified one.
        Headers.ContentType = contentType;
    }

    private static MediaTypeHeaderValue ParseMediaType(string mediaType)
    {
        if (!MediaTypeHeaderValue.TryParse(mediaType, out var contentType))
            throw new ArgumentException($"The media type '{mediaType}' is not a valid Content-Type value.", nameof(mediaType));

        return contentType;
    }

    private static Encoding ResolveEncoding(MediaTypeHeaderValue contentType, Encoding encoding)
    {
        ArgumentNullException.ThrowIfNull(encoding);

        var charset = contentType.CharSet?.Trim('"');

        if (string.IsNullOrEmpty(charset))
            return encoding;

        try
        {
            return Encoding.GetEncoding(charset);
        }
        catch (ArgumentException e)
        {
            throw new ArgumentException($"The charset '{charset}' in media type '{contentType}' is not supported.", "mediaType", e);
        }
    }

    private static byte[] GetBytes(string content, Encoding encoding)
    {
        ArgumentNullException.ThrowIfNull(content);

        // GetBytes never includes a BOM/preamble (only GetPreamble() returns it), so this is safe for BOM-producing encodings.
        return encoding.GetBytes(content);
    }
}
