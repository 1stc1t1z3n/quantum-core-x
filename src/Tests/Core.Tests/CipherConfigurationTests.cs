using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using QuantumCore;
using Xunit;

namespace Core.Tests;

/// <summary>ADR-005: the cipher of auth and game from the real configuration, the way both servers (and Single) read it</summary>
public class CipherConfigurationTests
{
    private static HostingOptions Read(string mode, params (string Key, string? Value)[] values)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(x => new KeyValuePair<string, string?>(x.Key, x.Value))).Build();
        var services = new ServiceCollection().AddSingleton<IConfiguration>(configuration);
        // what AddAuthServices and AddGameServices do for the options of their server
        services.AddOptions<HostingOptions>(mode).BindConfiguration("Hosting").ConfigureCipher(mode);
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptionsMonitor<HostingOptions>>().Get(mode);
    }

    [Theory]
    [InlineData(HostingOptions.MODE_AUTH)]
    [InlineData(HostingOptions.MODE_GAME)]
    public void TheBase_ReachesBothServers(string mode)
    {
        var options = Read(mode, ("Hosting:Cipher:Mode", "Optional"), ("Hosting:Cipher:Realm", "r"),
            ("Hosting:Cipher:KeyFile", "k.pem"));

        options.Cipher.Mode.Should().Be(CipherPolicy.Optional);
        options.Cipher.KeyFile.Should().Be("k.pem");
    }

    [Fact]
    public void AuthAndGame_HaveTheirOwnKeyAndMode_OverTheBase()
    {
        (string, string?)[] config =
        [
            ("Hosting:Cipher:Mode", "Optional"), ("Hosting:Cipher:Realm", "r"), ("Hosting:Cipher:KeyFile", "base.pem"),
            ("Hosting:game:Cipher:Mode", "Required"), ("Hosting:game:Cipher:KeyFile", "game.pem"),
            ("Hosting:AUTH:cipher:keyfile", "auth.pem"), // the names do not depend on the case
        ];

        var auth = Read(HostingOptions.MODE_AUTH, config).Cipher;
        var game = Read(HostingOptions.MODE_GAME, config).Cipher;

        auth.Mode.Should().Be(CipherPolicy.Optional);
        auth.KeyFile.Should().Be("auth.pem");
        game.Mode.Should().Be(CipherPolicy.Required);
        game.KeyFile.Should().Be("game.pem");
        game.Realm.Should().Be("r", "what the section of the server does not say comes from the base");
    }

    [Fact]
    public void WithoutASection_TheCipherIsOff()
    {
        Read(HostingOptions.MODE_GAME, ("Hosting:Port", "1")).Cipher.Mode.Should().Be(CipherPolicy.Off);
    }

    [Theory]
    [InlineData("Hosting:Cipher:Mode", "Requred")]
    [InlineData("Hosting:Cipher:Mode", "1")]
    [InlineData("Hosting:Cipher:Mode", "7")]
    [InlineData("Hosting:Cipher:Mode", "-1")]
    [InlineData("Hosting:Cipher:Mode", "")]
    [InlineData("Hosting:Cipher:Mode", "Optional,Required")] // two names parse as one flags value
    [InlineData("Hosting:game:Cipher:Mode", "Off, Required")]
    [InlineData("Hosting:game:Cipher:Mode", "2")]
    [InlineData("Hosting:game:Cipher:KeyFil", "x")] // a name that is not an option
    [InlineData("Hosting:Cipher:Moed", "Required")]
    [InlineData("Hosting:Game2:Cipher:Mode", "Required")] // a section that no server reads
    [InlineData("Hosting:Auth:Cipher:Moed", "Required")]
    [InlineData("Cipher:Mode", "Required")] // outside Hosting
    public void WhatWouldNotBeRead_FailsTheStart_AndDoesNotLeaveTheCipherOff(string key, string value)
    {
        foreach (var mode in new[] { HostingOptions.MODE_AUTH, HostingOptions.MODE_GAME })
        {
            var read = () => Read(mode, (key, value), ("Hosting:Cipher:Realm", "r"), ("Hosting:Cipher:KeyFile", "k"));
            read.Should().Throw<Exception>($"{key}={value} in the {mode} server");
        }
    }

    [Fact]
    public void OptionalOrRequired_WithoutAKeyOrARealm_FailsTheStart()
    {
        var read = () => Read(HostingOptions.MODE_AUTH, ("Hosting:Cipher:Mode", "Required"));
        read.Should().Throw<OptionsValidationException>().WithMessage("*KeyFile*");
    }
}
