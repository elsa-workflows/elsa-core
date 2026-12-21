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
    public async Task BareMediaType_EncodesWithProvidedEncoding()
    {
        // Act
        var rawContent = new RawStringContent("ü", Encoding.UTF8, "text/xml");

        // Assert
        Assert.Equal("text/xml", rawContent.Headers.ContentType?.ToString());
        Assert.Equal(new byte[] { 0xC3, 0xBC }, await rawContent.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData("text/xml; charset=utf-8", "text/xml", "utf-8")]
    [InlineData("text/xml; charset=\"utf-8\"", "text/xml", "\"utf-8\"")]
    [InlineData("application/json; charset=utf-8", "application/json", "utf-8")]
    [InlineData("text/plain; charset=utf-8", "text/plain", "utf-8")]
    public async Task Utf8Charset_IsKeptInHeaderAndUsedForBody(string contentType, string expectedMediaType, string expectedCharSet)
    {
        // Act
        var rawContent = new RawStringContent("ü", Encoding.UTF8, contentType);

        // Assert
        Assert.Equal(expectedMediaType, rawContent.Headers.ContentType?.MediaType);
        Assert.Equal(expectedCharSet, rawContent.Headers.ContentType?.CharSet);
        Assert.Equal(new byte[] { 0xC3, 0xBC }, await rawContent.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Iso88591Charset_EncodesBodyWithDeclaredCharset()
    {
        // Act
        var rawContent = new RawStringContent("ü", Encoding.UTF8, "text/xml; charset=iso-8859-1");

        // Assert
        Assert.Equal("iso-8859-1", rawContent.Headers.ContentType?.CharSet);
        Assert.Equal(new byte[] { 0xFC }, await rawContent.ReadAsByteArrayAsync());
    }

    [Fact]
    public void MalformedMediaType_Throws()
    {
        var exception = Assert.Throws<ArgumentException>(() => new RawStringContent("ü", Encoding.UTF8, "not a media type"));

        Assert.Equal("mediaType", exception.ParamName);
        Assert.Contains("not a media type", exception.Message);
    }

    [Fact]
    public void UnknownCharset_Throws()
    {
        var exception = Assert.Throws<ArgumentException>(() => new RawStringContent("ü", Encoding.UTF8, "text/xml; charset=no-such-charset"));

        Assert.Equal("mediaType", exception.ParamName);
        Assert.Contains("no-such-charset", exception.Message);
    }
}
