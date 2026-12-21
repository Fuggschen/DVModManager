using DVModManager.Helpers;
using DVModManager.Models;
using Xunit;

namespace DVModManager.Tests.Helpers;

public class ModRequirementsTests
{
    private static ModInfo Mod(string id, string version = "1.0.0", string[]? requirements = null) =>
        new() { Id = id, Version = version, Requirements = requirements ?? [] };

    [Theory]
    [InlineData("ModA", "ModA", null)]
    [InlineData("ModA-1.2.0", "ModA", "1.2.0")]
    [InlineData("Mod-Name-2.0.1", "Mod-Name", "2.0.1")]
    [InlineData("Mod-Name", "Mod-Name", null)]
    [InlineData("ModA-1.2.0-beta", "ModA", "1.2.0")]
    [InlineData("Mod-Name-2.0", "Mod-Name-2.0", null)]
    [InlineData("FPD-4", "FPD-4", null)]
    [InlineData("DE4-750", "DE4-750", null)]
    [InlineData("S484-841", "S484-841", null)]
    public void ParseRequirement_SplitsIdAndVersion(string requirement, string expectedId, string? expectedVersion)
    {
        ModRequirements.ParseRequirement(requirement, out var id, out var version);

        Assert.Equal(expectedId, id);
        Assert.Equal(expectedVersion, version);
    }

    [Theory]
    [InlineData("1.2.0", "1.2.0", true)]
    [InlineData("1.3", "1.2.0", true)]
    [InlineData("1.1.9", "1.2.0", false)]
    [InlineData("0.93.0-beta.4", "1.0.0", true)]
    public void MeetsMinVersion_ComparesAndIsPermissiveWhenUnparseable(string installed, string required, bool expected)
    {
        Assert.Equal(expected, ModRequirements.MeetsMinVersion(installed, required));
    }

    [Fact]
    public void FindDependents_MatchesIdsCaseInsensitivelyAndIgnoresTheVersion()
    {
        var lib = Mod("CoreLib");
        var plain = Mod("Plain", requirements: ["corelib"]);
        var versioned = Mod("Versioned", requirements: ["CoreLib-2.0.0"]);
        var unrelated = Mod("Unrelated", requirements: ["OtherLib"]);

        var dependents = ModRequirements.FindDependents("CoreLib", [lib, plain, versioned, unrelated]);

        Assert.Equal([plain, versioned], dependents);
    }

    [Fact]
    public void FindDependents_SkipsPlaceholders()
    {
        var placeholder = Mod("Placeholder", requirements: ["CoreLib"]);
        placeholder.IsPlaceholder = true;

        Assert.Empty(ModRequirements.FindDependents("CoreLib", [placeholder]));
    }

    [Fact]
    public void FindDependentsRecursive_FollowsDependentsOfDependents()
    {
        var lib = Mod("CoreLib");
        var framework = Mod("Framework", requirements: ["CoreLib"]);
        var addon = Mod("Addon", requirements: ["Framework"]);
        var other = Mod("Other");

        var dependents = ModRequirements.FindDependentsRecursive([lib], [lib, framework, addon, other]);

        Assert.Equal([framework, addon], dependents);
    }

    [Fact]
    public void FindDependentsRecursive_LeavesOutModsDeactivatedInTheSameAction()
    {
        var lib = Mod("CoreLib");
        var framework = Mod("Framework", requirements: ["CoreLib"]);

        Assert.Empty(ModRequirements.FindDependentsRecursive([lib, framework], [lib, framework]));
    }

    [Fact]
    public void FindDependentsRecursive_StopsOnACycle()
    {
        var a = Mod("A", requirements: ["B"]);
        var b = Mod("B", requirements: ["A"]);
        var c = Mod("C", requirements: ["A"]);

        var dependents = ModRequirements.FindDependentsRecursive([a], [a, b, c]);

        Assert.Equal(2, dependents.Count);
        Assert.Contains(b, dependents);
        Assert.Contains(c, dependents);
    }

    [Fact]
    public void FindRequirementsRecursive_FollowsRequirementsOfRequirements()
    {
        var lib = Mod("CoreLib");
        var framework = Mod("Framework", requirements: ["corelib-1.0.0"]);
        var addon = Mod("Addon", requirements: ["Framework", "NotInstalled"]);
        var other = Mod("Other");

        var required = ModRequirements.FindRequirementsRecursive(addon, [lib, framework, addon, other]);

        Assert.Equal([framework, lib], required);
    }

    [Fact]
    public void FindRequirementsRecursive_StopsOnACycleAndLeavesOutTheModItself()
    {
        var a = Mod("A", requirements: ["B"]);
        var b = Mod("B", requirements: ["A"]);

        Assert.Equal([b], ModRequirements.FindRequirementsRecursive(a, [a, b]));
    }

    [Fact]
    public void FindUnmet_ReportsEachReason()
    {
        var oldLib = Mod("OldLib", "1.0.0");
        var idleLib = Mod("IdleLib");
        var user = Mod("User", requirements: ["MissingLib", "IdleLib", "OldLib-2.0.0"]);

        var unmet = ModRequirements.FindUnmet([user, oldLib], [idleLib]);

        Assert.Equal(3, unmet.Count);
        Assert.All(unmet, u => Assert.Same(user, u.Mod));
        Assert.Equal(UnmetReason.NotInstalled, unmet[0].Reason);
        Assert.Null(unmet[0].Installed);
        Assert.Equal(UnmetReason.Inactive, unmet[1].Reason);
        Assert.Same(idleLib, unmet[1].Installed);
        Assert.Equal(UnmetReason.VersionTooOld, unmet[2].Reason);
        Assert.Equal("2.0.0", unmet[2].MinVersion);
        Assert.Same(oldLib, unmet[2].Installed);
    }

    [Fact]
    public void FindUnmet_IgnoresRequirementsOfInactiveMods()
    {
        var idle = Mod("Idle", requirements: ["MissingLib"]);

        Assert.Empty(ModRequirements.FindUnmet([], [idle]));
    }

    [Fact]
    public void FindUnmet_AcceptsSatisfiedAndUnparseableVersions()
    {
        var lib = Mod("CoreLib", "2.1.0");
        var beta = Mod("BetaLib", "0.9.0-beta");
        var user = Mod("User", requirements: ["corelib-2.0.0", "BetaLib-1.0.0"]);

        Assert.Empty(ModRequirements.FindUnmet([user, lib, beta], []));
    }

    [Fact]
    public void FindUnmet_ActiveCopyWinsOverAnInactiveDuplicate()
    {
        var activeLib = Mod("CoreLib");
        var inactiveLib = Mod("CoreLib");
        var user = Mod("User", requirements: ["CoreLib"]);

        Assert.Empty(ModRequirements.FindUnmet([user, activeLib], [inactiveLib]));
    }

    [Fact]
    public void FindUnmet_InactiveCopyThatIsAlsoTooOldIsReportedAsInactive()
    {
        var idleLib = Mod("CoreLib", "1.0.0");
        var user = Mod("User", requirements: ["CoreLib-2.0.0"]);

        var unmet = Assert.Single(ModRequirements.FindUnmet([user], [idleLib]));
        Assert.Equal(UnmetReason.Inactive, unmet.Reason);
    }

    [Fact]
    public void FindUnmet_PlaceholderDoesNotSatisfyARequirement()
    {
        var placeholder = Mod("CoreLib");
        placeholder.IsPlaceholder = true;
        var user = Mod("User", requirements: ["CoreLib"]);

        var unmet = Assert.Single(ModRequirements.FindUnmet([user], [placeholder]));
        Assert.Equal(UnmetReason.NotInstalled, unmet.Reason);
    }

    [Fact]
    public void Check_ReportsEveryRequirementInOrderWithItsState()
    {
        var mod = Mod("Main", requirements: ["Met", "Old-2.0.0", "Off", "Gone-1.0.0", ""]);
        var met = Mod("Met");
        var old = Mod("Old", "1.5.0");
        var off = Mod("Off");

        var result = ModRequirements.Check(mod, [mod, met, old], [off]);

        Assert.Equal(["Met", "Old", "Off", "Gone"], result.Select(r => r.RequiredId));
        Assert.Null(result[0].Reason);
        Assert.Same(met, result[0].Installed);
        Assert.Equal(UnmetReason.VersionTooOld, result[1].Reason);
        Assert.Equal("2.0.0", result[1].MinVersion);
        Assert.Same(old, result[1].Installed);
        Assert.Equal(UnmetReason.Inactive, result[2].Reason);
        Assert.Same(off, result[2].Installed);
        Assert.Equal(UnmetReason.NotInstalled, result[3].Reason);
        Assert.Null(result[3].Installed);
    }

    [Fact]
    public void Check_WorksForAnInactiveModAndIgnoresPlaceholders()
    {
        var mod = Mod("Main", requirements: ["Dep"]);
        var placeholder = new ModInfo { Id = "Dep", IsPlaceholder = true };

        var result = ModRequirements.Check(mod, [placeholder], [mod]);

        Assert.Equal(UnmetReason.NotInstalled, Assert.Single(result).Reason);
    }
}
