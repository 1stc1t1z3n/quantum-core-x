using AwesomeAssertions;
using QuantumCore.API.Packets;
using QuantumCore.Auth.Packets;
using Xunit;

namespace HeadlessClient.Tests;

public class PacketLogTests
{
    [Fact]
    public void Redact_LeavesOutPasswordTokenAndXteaKey()
    {
        var login = (LoginRequest)QuantumCore.HeadlessClient.HeadlessClient.Redact(new LoginRequest
        {
            Username = "admin", Password = "secret", EncryptKey = [1, 2, 3, 4]
        });
        var success = (LoginSuccess)QuantumCore.HeadlessClient.HeadlessClient.Redact(
            new LoginSuccess { Key = 0xC0FFEE, Result = 1 });
        var tokenLogin = (TokenLogin)QuantumCore.HeadlessClient.HeadlessClient.Redact(new TokenLogin
        {
            Username = "admin", Key = 0xC0FFEE, Xteakeys = [1, 2, 3, 4]
        });

        login.Username.Should().Be("admin");
        login.Password.Should().Be("***");
        login.EncryptKey.Should().OnlyContain(x => x == 0);
        success.Key.Should().Be(0);
        success.Result.Should().Be(1);
        tokenLogin.Username.Should().Be("admin");
        tokenLogin.Key.Should().Be(0);
        tokenLogin.Xteakeys.Should().OnlyContain(x => x == 0);
    }

    [Fact]
    public void Redact_KeepsOtherPacketsAsTheyAre()
    {
        var select = new SelectCharacter { Slot = 2 };

        QuantumCore.HeadlessClient.HeadlessClient.Redact(select).Should().BeSameAs(select);
    }
}
