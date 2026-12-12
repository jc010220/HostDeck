using HostDeck.Protocols.Ssh;
using Renci.SshNet.Common;

namespace HostDeck.Tests.Security;

/// <summary>HD-15: Keyboard-Interactive/MFA – die erste verdeckte Frage ist nicht automatisch das Passwort.</summary>
public sealed class M2SshMfaTests
{
    private const string Stored = "synthetic-stored-pw";

    private static (List<string> asked, string?[] answers) Run(params (bool echo, string request)[] prompts)
    {
        var asked = new List<string>();
        var responder = new KeyboardInteractiveResponder(Stored, (request, _) => { asked.Add(request); return "user-typed"; });
        var list = prompts.Select((p, i) => new AuthenticationPrompt(i, p.echo, p.request)).ToList();
        responder.Respond(list);
        return (asked, list.Select(p => p.Response).ToArray());
    }

    [Fact]
    public void HD15_otp_before_password_does_not_receive_the_stored_password()
    {
        var (asked, answers) = Run((false, "Verification code: "), (false, "Password: "));
        Assert.Equal(["user-typed", Stored], answers);
        Assert.Equal(["Verification code: "], asked);
    }

    [Fact]
    public void HD15_unlabelled_hidden_prompt_is_asked_not_answered_with_the_password()
    {
        var (asked, answers) = Run((false, ""), (false, "Enter PIN for token:"));
        Assert.DoesNotContain(Stored, answers);
        Assert.Equal(2, asked.Count);
    }

    [Fact]
    public void HD15_one_time_password_wording_is_not_a_password_prompt()
    {
        var (_, answers) = Run((false, "One-time password (OATH) for `alice':"));
        Assert.Equal(["user-typed"], answers);
    }

    [Fact]
    public void HD15_password_change_prompts_are_left_to_the_user()
    {
        var (_, answers) = Run((false, "Password: "), (false, "New password: "), (false, "Retype new password: "));
        Assert.Equal([Stored, "user-typed", "user-typed"], answers);
    }

    [Fact]
    public void HD15_stored_password_is_sent_only_once()
    {
        var asked = new List<string>();
        var responder = new KeyboardInteractiveResponder(Stored, (r, _) => { asked.Add(r); return "second"; });
        var first = new AuthenticationPrompt(0, false, "Password:");
        var retry = new AuthenticationPrompt(0, false, "Password:");
        responder.Respond([first]);
        responder.Respond([retry]);
        Assert.Equal(Stored, first.Response);
        Assert.Equal("second", retry.Response);
    }

    [Theory]
    [InlineData("Password:", KeyboardInteractivePromptKind.Password)]
    [InlineData("(alice@host) Password: ", KeyboardInteractivePromptKind.Password)]
    [InlineData("Passwort:", KeyboardInteractivePromptKind.Password)]
    [InlineData("Mot de passe :", KeyboardInteractivePromptKind.Password)]
    [InlineData("Verification code:", KeyboardInteractivePromptKind.OneTimeCode)]
    [InlineData("Passcode or option (1-3): ", KeyboardInteractivePromptKind.OneTimeCode)]
    [InlineData("Duo two-factor login for alice", KeyboardInteractivePromptKind.OneTimeCode)]
    [InlineData("Enter your authenticator token:", KeyboardInteractivePromptKind.OneTimeCode)]
    [InlineData("Bestätigungscode:", KeyboardInteractivePromptKind.OneTimeCode)]
    [InlineData("New password:", KeyboardInteractivePromptKind.Other)]
    [InlineData("", KeyboardInteractivePromptKind.Other)]
    [InlineData("Response:", KeyboardInteractivePromptKind.OneTimeCode)]
    public void HD15_prompts_are_classified(string request, KeyboardInteractivePromptKind expected) =>
        Assert.Equal(expected, KeyboardInteractiveResponder.Classify(request, echoed: false));
}
