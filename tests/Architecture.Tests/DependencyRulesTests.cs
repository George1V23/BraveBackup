using BraveBackup.Application.Restore;
using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Core.Portable;
using BraveBackup.Platform.Host;
using Xunit;

namespace BraveBackup.Architecture.Tests;

/// <summary>Assembly-level dependency rules from AGENTS.md; they inspect compiled references, not source text.</summary>
public sealed class DependencyRulesTests
{
    [Fact]
    public void Assemblies_KeepCorePortableAndBrowserServicesOutsideUi()
    {
        var core = typeof(BackupModel).Assembly;
        var backup = typeof(BraveBookmarksExporter).Assembly;
        var platform = typeof(HostEnvironment).Assembly;
        Assert.Equal("Core", core.GetName().Name);
        Assert.Equal("Backup", backup.GetName().Name);
        Assert.Equal("Platform", platform.GetName().Name);
        Assert.DoesNotContain(core.GetReferencedAssemblies(), reference => reference.Name is "Backup" or "Platform" or "UI");
        Assert.DoesNotContain(backup.GetReferencedAssemblies(), reference => reference.Name is "UI" or "Avalonia");
        // Platform implements Core's restore ports, so it may reference Core, but never Brave logic or UI.
        Assert.DoesNotContain(platform.GetReferencedAssemblies(), reference => reference.Name is "Backup" or "UI" or "Avalonia");
        Assert.All(core.GetExportedTypes(), type => Assert.DoesNotContain("BraveProfile", type.Name));
    }

    [Fact]
    public void Application_CoordinatesBackupWithoutReferencingUserInterfaceFrameworks()
    {
        var application = typeof(RestoreOperation).Assembly;
        Assert.Equal("Application", application.GetName().Name);
        Assert.Contains(application.GetReferencedAssemblies(), reference => reference.Name == "Backup");
        Assert.DoesNotContain(application.GetReferencedAssemblies(),
            reference => reference.Name is "UI" or "CLI" || reference.Name!.StartsWith("Avalonia", StringComparison.Ordinal) ||
                         reference.Name.StartsWith("CommunityToolkit", StringComparison.Ordinal));
        // Lower layers never depend on Application.
        foreach (var lower in new[] { typeof(BackupModel).Assembly, typeof(BraveBookmarksExporter).Assembly, typeof(HostEnvironment).Assembly })
            Assert.DoesNotContain(lower.GetReferencedAssemblies(), reference => reference.Name == "Application");
    }
}
