using HostDeck.Protocols.Ssh;
using Renci.SshNet.Common;

namespace HostDeck.Tests.Ssh;

public sealed class KeyboardInteractivePromptTests
{
    [Theory]
    [InlineData(true, "Password:")]
    [InlineData(true, "Passwort:")]
    [InlineData(false, "Password + TOTP:")]
    [InlineData(false, "Password and security phrase:")]
    [InlineData(false, "Password concatenated with a second value:")]
    [InlineData(false, "Passwordless verification:")]
    [InlineData(false, "Enter your password then press #")]
    [InlineData(false, "Password for HOTP:")]
    public void Visible_and_ambiguous_prompts_are_left_to_the_user(bool echo, string request)
    {
        var userPrompt = new AuthenticationPrompt(0, echo, request);
        var passwordPrompt = new AuthenticationPrompt(1, false, "Password:");
        var responder = new KeyboardInteractiveResponder("synthetic", (_, _) => "typed");
        responder.Respond([userPrompt, passwordPrompt]);
        Assert.Equal("typed", userPrompt.Response);
        Assert.Equal("synthetic", passwordPrompt.Response);
    }

    [Theory]
    [InlineData("admin@host's password: ")]
    [InlineData("(admin@host) Password:")]
    [InlineData("Password for admin@host:")]
    [InlineData("Kennwort für admin:")]
    [InlineData("Enter your password:")]
    public void Known_hidden_password_prompts_are_supported(string request)
    {
        var prompt = new AuthenticationPrompt(0, false, request);
        new KeyboardInteractiveResponder("synthetic", null).Respond([prompt]);
        Assert.Equal("synthetic", prompt.Response);
    }
}
