using HostDeck.Core.Model;
using HostDeck.Core.Sync;

namespace HostDeck.Tests.Team;

public sealed class TeamFolderConflictTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Folder_deletion_and_changes_below_it_remain_one_conflict(bool deleteLocally, bool add)
    {
        var folder = new FolderNode("Network");
        var inner = folder.Add(new FolderNode("Floor"));
        var device = inner.Add(new ConnectionNode("switch"));
        folder.Add(new ConnectionNode("unchanged"));
        var baseline = TreeMerge.Snapshot([folder]);
        if (add) inner.Add(new ConnectionNode("new"));
        else device.Hostname = "192.0.2.77";
        TreeNode[] mine = deleteLocally ? [] : [folder];
        TreeNode[] theirs = deleteLocally ? [folder] : [];

        var pull = TreeMerge.Merge(baseline, mine, theirs);
        Assert.Equal(folder.Id, Assert.Single(pull.Conflicts).Id);
        Assert.Equivalent(baseline, pull.NewBase);
        Assert.Equivalent(TreeMerge.Snapshot(mine), TreeMerge.Snapshot(pull.Children));
        var repeated = TreeMerge.Merge(pull.NewBase, pull.Children, theirs);
        Assert.Single(repeated.Conflicts);
        Assert.Equivalent(TreeMerge.Snapshot(mine), TreeMerge.Snapshot(repeated.Children));

        var take = TreeMerge.Merge(repeated.NewBase, repeated.Children, theirs, MergeConflictResolution.TakeTheirs);
        Assert.Equivalent(TreeMerge.Snapshot(theirs), TreeMerge.Snapshot(take.Children));
        Assert.Equal(0, take.LocalChanges);
        Assert.Empty(TreeMerge.Merge(take.NewBase, take.Children, theirs).Conflicts);
    }

    [Fact]
    public void Keeping_a_folder_preserves_an_independent_move_out_of_it()
    {
        var folder = new FolderNode("Network");
        var device = folder.Add(new ConnectionNode("switch"));
        var baseline = TreeMerge.Snapshot([folder]);
        folder.Add(new ConnectionNode("new"));
        var moved = new ConnectionNode(device.Name, device.Id) { Hostname = "192.0.2.55" };
        var first = TreeMerge.Merge(baseline, [folder], [moved]);
        var keep = TreeMerge.Merge(first.NewBase, first.Children, [moved]);
        Assert.Single(keep.Conflicts);
        Assert.Equal(moved.Hostname, Assert.Single(keep.Children.OfType<ConnectionNode>()).Hostname);
        Assert.Equal("new", Assert.Single(Assert.Single(keep.Children.OfType<FolderNode>()).Children).Name);
    }

    [Fact]
    public void Moving_into_a_deleted_folder_can_be_declined_without_losing_the_device()
    {
        var folder = new FolderNode("Network");
        var device = new ConnectionNode("switch");
        var baseline = TreeMerge.Snapshot([folder, device]);
        var remote = TreeMerge.CopyWithIds(device, includePersonal: false);
        folder.Add(device);
        var pull = TreeMerge.Merge(baseline, [folder], [remote]);
        Assert.Single(pull.Conflicts);
        var take = TreeMerge.Merge(pull.NewBase, pull.Children, [remote], MergeConflictResolution.TakeTheirs);
        Assert.Equal(device.Id, Assert.Single(take.Children).Id);
        Assert.Equal(0, take.LocalChanges);
    }

    [Fact]
    public void Deleting_an_unchanged_folder_needs_no_decision()
    {
        var folder = new FolderNode("Network");
        folder.Add(new ConnectionNode("switch"));
        var merge = TreeMerge.Merge(TreeMerge.Snapshot([folder]), [folder], []);
        Assert.Empty(merge.Conflicts);
        Assert.Empty(merge.Children);
    }
}
