using HostDeck.Core.Model;
using HostDeck.Presentation.Services;
using HostDeck.Presentation.ViewModels;
using HostDeck.Protocols.Ssh;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Security;

/// <summary>HD-07: Während der Sperre erscheinen keine bedienbaren Dialoge – Rückfragen enden mit der sicheren Antwort.</summary>
public sealed class M2LockTests
{
    private static (MainViewModel Vm, FakeDialogs Inner, LockAwareDialogService Gate) Locked()
    {
        var inner = new FakeDialogs { ConfirmAnswer = true, HostKeyAnswer = HostKeyDecision.AcceptAndSave };
        MainViewModel? owner = null;
        var gate = new LockAwareDialogService(inner, () => owner?.IsLocked == true);
        var vm = owner = new MainViewModel(gate, new MemorySettings(), new NoTheme(), new MemoryStore());
        vm.Initialize();
        vm.Unlocked += gate.FlushDeferred;
        return (vm, inner, gate);
    }

    [Fact]
    public void HD07_prompts_while_locked_return_the_safe_answer_without_showing_anything()
    {
        var (vm, inner, gate) = Locked();
        vm.IsLocked = true;
        Assert.True(AppLockState.IsLocked);

        Assert.False(gate.Confirm("Update", "Restart now?"));
        Assert.Equal(HostKeyDecision.Reject, gate.AskHostKey(new HostKeyInfo("192.0.2.1", 22, "ssh-ed25519", "SHA256:synthetic", null)));
        Assert.Null(gate.Prompt("192.0.2.1", "Username:"));
        Assert.Null(gate.AskMasterPassword("team", false, 1, 3));
        Assert.Null(gate.OpenFile("x", "*.*"));
        Assert.Equal(0, inner.ConfirmCalls);
        Assert.Empty(inner.HostKeyPrompts);
        Assert.True(gate.SuppressedCount >= 5);
        vm.IsLocked = false;
    }

    [Fact]
    public void HD07_messages_are_deferred_until_unlock()
    {
        var (vm, inner, gate) = Locked();
        vm.IsLocked = true;
        gate.ShowError("Library", "sync failed");
        Assert.Empty(inner.Errors);

        vm.IsLocked = false;
        Assert.False(AppLockState.IsLocked);
        Assert.Single(inner.Errors);
    }

    [Fact]
    public void HD07_import_security_question_is_not_answerable_while_locked()
    {
        var (vm, inner, _) = Locked();
        var existing = new ConnectionNode("keep") { Hostname = "192.0.2.9" };
        vm.SessionTree.Add(existing);
        vm.IsLocked = true;
        Assert.True(vm.TryImport(Fixture.PathOf("confCons_v2_6.xml")));
        Assert.Equal(0, inner.ConfirmCalls);
        vm.IsLocked = false;
    }

    [Fact]
    public void HD07_unlocked_dialogs_pass_through()
    {
        var (_, inner, gate) = Locked();
        Assert.True(gate.Confirm("t", "m"));
        Assert.Equal(1, inner.ConfirmCalls);
        Assert.Equal(0, gate.SuppressedCount);
    }
}
