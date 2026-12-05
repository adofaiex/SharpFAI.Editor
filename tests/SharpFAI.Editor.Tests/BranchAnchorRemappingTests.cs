using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SharpFAI.Editor.Chart.Branches;

namespace SharpFAI.Editor.Tests;

[TestFixture]
public sealed class BranchAnchorRemappingTests
{
    [Test]
    public void InsertionAndDeletionUseTheSameBoundaryRulesAsEditorEvents()
    {
        JObject root = new()
        {
            [BranchWorkspaceData.RootKey] = new JObject
            {
                ["formatVersion"] = 1,
                ["kind"] = BranchWorkspaceData.Kind,
                ["main"] = new JObject(),
                ["branches"] = new JArray(
                    Branch("before", 1, true),
                    Branch("after", 3, true),
                    Branch("inside", 5, true),
                    Branch("tail", 6, true)),
            },
        };

        BranchAnchorRemapper.Insert(root, 2, 4);
        JArray branches = root[BranchWorkspaceData.RootKey]!["branches"]! as JArray ?? [];
        Assert.Multiple(() =>
        {
            Assert.That(branches[0]!.Value<int>("anchorFloor"), Is.EqualTo(1));
            Assert.That(branches[1]!.Value<int>("anchorFloor"), Is.EqualTo(7));
            Assert.That(branches[2]!.Value<int>("anchorFloor"), Is.EqualTo(9));
            Assert.That(branches[3]!.Value<int>("anchorFloor"), Is.EqualTo(10));
        });

        BranchAnchorRemapper.Delete(root, 7, 8);
        Assert.Multiple(() =>
        {
            Assert.That(branches[1]!.Value<int>("anchorFloor"), Is.EqualTo(6));
            Assert.That(branches[1]!.Value<bool>("anchorValid"), Is.False);
            Assert.That(branches[2]!.Value<int>("anchorFloor"), Is.EqualTo(7));
            Assert.That(branches[2]!.Value<bool>("anchorValid"), Is.True);
            Assert.That(branches[3]!.Value<int>("anchorFloor"), Is.EqualTo(8));
        });

        BranchAnchorRemapper.Delete(root, 5, 6);
        Assert.Multiple(() =>
        {
            Assert.That(branches[1]!.Value<bool>("anchorValid"), Is.False);
            Assert.That(branches[2]!.Value<int>("anchorFloor"), Is.EqualTo(5));
            Assert.That(branches[2]!.Value<bool>("anchorValid"), Is.True);
            Assert.That(branches[3]!.Value<int>("anchorFloor"), Is.EqualTo(6));
        });
    }

    private static JObject Branch(string id, int anchor, bool valid) => new()
    {
        ["id"] = id,
        ["anchorFloor"] = anchor,
        ["anchorValid"] = valid,
    };
}
