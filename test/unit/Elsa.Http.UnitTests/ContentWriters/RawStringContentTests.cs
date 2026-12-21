using System.Text;
using Elsa.Http.ContentWriters;
using Xunit;

namespace Elsa.Http.UnitTests.ContentWriters;

/// <summary>
/// Tests for the <see cref="RawStringContent"/> class.
/// </summary>
public class RawStringContentTests
{
    /// <summary>
    /// Tests that the content type is set exactly as provided without appending charset information.
    /// </summary>
    [Fact]
    public void ContentType_ShouldNotAppendCharset()
    {
        // Arrange
        const string contentType = "text/xml";
        const string content = "<root>test</root>";
        
        // Act
        var rawContent = new RawStringContent(content, Encoding.UTF8, contentType);
        
        // Assert
        Assert.Equal(contentType, rawContent.Headers.ContentType?.MediaType);
        Assert.Null(rawContent.Headers.ContentType?.CharSet);
    }

    [Fact]
    public async Task ContentType_WithoutCharset_ShouldEncodeWithProvidedEncoding()
    {
        // Act
        var rawContent = new RawStringContent("ü", Encoding.UTF8, "text/xml");
        var bytes = await rawContent.ReadAsByteArrayAsync();

        // Assert
        Assert.Equal("text/xml", rawContent.Headers.ContentType?.ToString());
        Assert.Equal(new byte[] { 0xC3, 0xBC }, bytes);
    }

    [Fact]
    public async Task ContentType_WithUtf8Charset_ShouldKeepCharsetAndEncodeAsUtf8()
    {
        // Arrange
        const string contentType = "text/xml; charset=utf-8";

        // Act
        var rawContent = new RawStringContent("ü", Encoding.UTF8, contentType);
        var bytes = await rawContent.ReadAsByteArrayAsync();

        // Assert
        Assert.Equal(contentType, rawContent.Headers.ContentType?.ToString());
        Assert.Equal(new byte[] { 0xC3, 0xBC }, bytes);
    }

    [Fact]
    public async Task ContentType_WithLatin1Charset_ShouldEncodeAsLatin1()
    {
        // Arrange
        const string contentType = "text/xml; charset=iso-8859-1";

        // Act
        var rawContent = new RawStringContent("ü", Encoding.UTF8, contentType);
        var bytes = await rawContent.ReadAsByteArrayAsync();

        // Assert
        Assert.Equal(contentType, rawContent.Headers.ContentType?.ToString());
        Assert.Equal(new byte[] { 0xFC }, bytes);
    }

    [Fact]
    public async Task ContentType_WithQuotedCharset_ShouldEncodeWithUnquotedCharset()
    {
        // Arrange
        const string contentType = "text/xml; charset=\"utf-8\"";

        // Act
        var rawContent = new RawStringContent("ü", Encoding.UTF8, contentType);
        var bytes = await rawContent.ReadAsByteArrayAsync();

        // Assert
        Assert.Equal(contentType, rawContent.Headers.ContentType?.ToString());
        Assert.Equal(new byte[] { 0xC3, 0xBC }, bytes);
    }

    [Fact]
    public async Task ContentType_JsonWithUtf8Charset_ShouldKeepCharset()
    {
        // Arrange
        const string contentType = "application/json; charset=utf-8";

        // Act
        var rawContent = new RawStringContent("ü", Encoding.UTF8, contentType);
        var bytes = await rawContent.ReadAsByteArrayAsync();

        // Assert
        Assert.Equal(contentType, rawContent.Headers.ContentType?.ToString());
        Assert.Equal(new byte[] { 0xC3, 0xBC }, bytes);
    }

    [Fact]
    public async Task ContentType_TextPlainWithUtf8Charset_ShouldKeepCharset()
    {
        // Arrange
        const string contentType = "text/plain; charset=utf-8";

        // Act
        var rawContent = new RawStringContent("ü", Encoding.UTF8, contentType);
        var bytes = await rawContent.ReadAsByteArrayAsync();

        // Assert
        Assert.Equal(contentType, rawContent.Headers.ContentType?.ToString());
        Assert.Equal(new byte[] { 0xC3, 0xBC }, bytes);
    }

    [Fact]
    public void ContentType_Malformed_ShouldThrowArgumentException()
    {
        var exception = Assert.Throws<ArgumentException>(() => new RawStringContent("ü", Encoding.UTF8, "not a media type"));

        Assert.Equal("mediaType", exception.ParamName);
        Assert.Contains("not a media type", exception.Message);
    }

    [Fact]
    public void ContentType_WithUnknownCharset_ShouldThrowArgumentException()
    {
        var exception = Assert.Throws<ArgumentException>(() => new RawStringContent("ü", Encoding.UTF8, "text/xml; charset=not-a-charset"));

        Assert.Equal("mediaType", exception.ParamName);
        Assert.Contains("not-a-charset", exception.Message);
    }
}
