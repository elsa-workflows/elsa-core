using Elsa.Nats.Options;

namespace Elsa.Nats.UnitTests.Options;

public class NatsConnectionOptionsTests
{
    [Fact]
    public void GenerateNatsOpts_UsesDefaultUrl_WhenUrlNotSpecified()
    {
        var result = new NatsConnectionOptions().GenerateNatsOpts();

        Assert.Equal("nats://localhost:4222", result.Url);
    }

    [Fact]
    public void GenerateNatsOpts_UsesProvidedUrlAndName()
    {
        var result = new NatsConnectionOptions { Url = "nats://broker.example.org:4222", Name = "elsa-test" }.GenerateNatsOpts();

        Assert.Equal("nats://broker.example.org:4222", result.Url);
        Assert.Equal("elsa-test", result.Name);
    }

    [Fact]
    public void GenerateNatsOpts_SetsAuthOptions_WhenCredentialsProvided()
    {
        var result = new NatsConnectionOptions { Username = "user", Password = "secret", Token = "tok" }.GenerateNatsOpts();

        Assert.Equal("user", result.AuthOpts.Username);
        Assert.Equal("secret", result.AuthOpts.Password);
        Assert.Equal("tok", result.AuthOpts.Token);
    }

    [Fact]
    public void GenerateNatsOpts_SetsTlsVerifySkipped_WhenAllowUntrustedCertificatesIsTrue()
    {
        var result = new NatsConnectionOptions { AllowUntrustedCertificates = true }.GenerateNatsOpts();

        Assert.True(result.TlsOpts.InsecureSkipVerify);
    }

    [Fact]
    public void GenerateNatsOpts_DoesNotSkipTlsVerification_ByDefault()
    {
        var result = new NatsConnectionOptions().GenerateNatsOpts();

        Assert.False(result.TlsOpts.InsecureSkipVerify);
    }

    [Fact]
    public void GenerateNatsOpts_AppliesTimeoutsAndRetrySettings_WhenProvided()
    {
        var result = new NatsConnectionOptions
        {
            RequestTimeout = TimeSpan.FromSeconds(9),
            ConnectTimeout = TimeSpan.FromSeconds(3),
            MaxReconnectRetry = 7,
            RetryOnInitialConnect = true,
        }.GenerateNatsOpts();

        Assert.Equal(TimeSpan.FromSeconds(9), result.RequestTimeout);
        Assert.Equal(TimeSpan.FromSeconds(3), result.ConnectTimeout);
        Assert.Equal(7, result.MaxReconnectRetry);
        Assert.True(result.RetryOnInitialConnect);
    }

    [Fact]
    public void GenerateNatsOpts_UsesClientDefaults_WhenOptionalSettingsNotProvided()
    {
        var result = new NatsConnectionOptions().GenerateNatsOpts();

        Assert.Equal(TimeSpan.FromSeconds(5), result.RequestTimeout);
        Assert.Equal(-1, result.MaxReconnectRetry);
        Assert.False(result.RetryOnInitialConnect);
    }
}
