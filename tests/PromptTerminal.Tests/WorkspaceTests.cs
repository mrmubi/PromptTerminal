using System.Text.Json;
using PromptTerminal.Core.Models;
using PromptTerminal.Core.Persistence;

namespace PromptTerminal.Tests;

public sealed class WorkspaceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "PromptTerminal-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void HybridLayoutMaintainsExactlyOnePlacementDuringMoves()
    {
        var workspace = WorkspaceDefaults.Create().Workspace;
        var first = workspace.Tabs[0];
        var id = first.Panes[0].Id;
        var secondPane = new PaneDefinition();
        WorkspaceLayout.AddPane(first, secondPane, id, SplitAxis.Vertical);
        WorkspaceLayout.ToggleFloating(first, id);
        Assert.Single(first.Floating);
        WorkspaceValidator.Validate(workspace);
        WorkspaceLayout.Dock(first, id, secondPane.Id, SplitAxis.Horizontal, true);
        Assert.Empty(first.Floating);
        var other = WorkspaceLayout.AddTab(workspace, "Other");
        WorkspaceLayout.MovePane(first, other, id);
        WorkspaceValidator.Validate(workspace);
        Assert.Equal(id, other.Panes[0].Id);
        Assert.Single(first.Panes);
    }

    [Fact]
    public void FirstRunCreatesAReusableSixPaneManagerViewWithAgencyCopilotCommands()
    {
        var document = WorkspaceDefaults.CreateFirstRun();
        var manager = Assert.Single(document.Workspace.Tabs, tab => tab.Name == "Manager View");
        Assert.Equal(manager.Id, document.Workspace.ActiveTabId);
        Assert.Equal(6, manager.Panes.Count);
        Assert.Equal(manager.Panes.Select(pane => pane.Id), manager.Floating.Select(pane => pane.PaneId));
        Assert.All(manager.Panes, pane => Assert.StartsWith("agency copilot -p \"", pane.Profile.StartupScript));
        Assert.All(manager.Panes, pane => Assert.EndsWith("\"", pane.Profile.StartupScript));
        Assert.All(manager.Panes, pane => Assert.Equal(ScheduleFrequency.Hourly, pane.Plan.Recurrence?.Frequency));
        Assert.Equal(["Urgent Work", "Pending Responses", "Meetings & Decisions", "Projects & Deliverables",
            "Incidents & Operational Risk", "Executive Daily Brief"], manager.Panes.Select(pane => pane.Name));
        var template = Assert.Single(document.Templates, item => item.Name == "Manager View");
        Assert.Equal(6, template.Tab.Panes.Count);
        Assert.DoesNotContain(template.Tab.Panes[0].Id, manager.Panes.Select(pane => pane.Id));
        WorkspaceValidator.Validate(document);
    }

    [Fact]
    public void DuplicateCreatesNewPaneAndLayoutIdsAndRemapsDependencies()
    {
        var document = WorkspaceDefaults.Create();
        var tab = document.Templates[0].Tab;
        tab.Panes[1].Plan.AfterPaneId = tab.Panes[0].Id;
        WorkspaceLayout.ToggleFloating(tab, tab.Panes[3].Id);
        var copy = WorkspaceLayout.Duplicate(tab);
        document.Workspace.Tabs.Add(copy);
        WorkspaceValidator.Validate(document);
        Assert.DoesNotContain(copy.Panes[0].Id, tab.Panes.Select(p => p.Id));
        Assert.Equal(copy.Panes[0].Id, copy.Panes[1].Plan.AfterPaneId);
        Assert.Equal(copy.Panes[3].Id, copy.Floating[0].PaneId);
    }

    [Fact]
    public void ValidationRejectsDuplicatePlacementAndDependencyCycles()
    {
        var workspace = WorkspaceDefaults.Create().Workspace;
        var tab = workspace.Tabs[0];
        var pane = tab.Panes[0];
        tab.Floating.Add(new FloatingPane { PaneId = pane.Id });
        Assert.Throws<InvalidDataException>(() => WorkspaceValidator.Validate(workspace));
        tab.Floating.Clear();
        pane.Plan.AfterPaneId = pane.Id;
        Assert.Throws<InvalidDataException>(() => WorkspaceValidator.Validate(workspace));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-1)]
    public void InvalidFloatingGeometryIsRejected(double x)
    {
        var workspace = WorkspaceDefaults.Create().Workspace;
        var tab = workspace.Tabs[0];
        WorkspaceLayout.ToggleFloating(tab, tab.Panes[0].Id);
        tab.Floating[0].X = x;
        Assert.Throws<InvalidDataException>(() => WorkspaceValidator.Validate(workspace));
    }

    [Theory]
    [InlineData(ThemePreference.Dark)]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.System)]
    public async Task ThemeAndWorkspaceRoundTripWithoutRuntimeState(ThemePreference theme)
    {
        var document = WorkspaceDefaults.Create();
        document.Settings.Theme = theme;
        document.Settings.ScreenReaderMode = true;
        document.Settings.PreventSleep = true;
        document.Settings.AutoStartAndArmOnStartup = false;
        document.Settings.DefaultStartupScript = "copilot --resume";
        document.MainWindow = new() { Width = 1200, Height = 760, Maximized = true };
        document.Workspace.Tabs[0].Panes[0].Plan.Recurrence = new()
        {
            Frequency = ScheduleFrequency.Weekly, Time = new(14, 30), Day = DayOfWeek.Friday
        };
        var store = new WorkspaceStore(Path.Combine(_directory, "state.json"));
        await store.SaveAsync(document);
        var restored = await store.LoadAsync();
        Assert.NotNull(restored);
        Assert.Equal(theme, restored.Settings.Theme);
        Assert.True(restored.Settings.ScreenReaderMode);
        Assert.True(restored.Settings.PreventSleep);
        Assert.False(restored.Settings.AutoStartAndArmOnStartup);
        Assert.Equal("copilot --resume", restored.Settings.DefaultStartupScript);
        Assert.Equal(1200, restored.MainWindow.Width);
        Assert.Equal(760, restored.MainWindow.Height);
        Assert.True(restored.MainWindow.Maximized);
        Assert.Equal(ScheduleFrequency.Weekly, restored.Workspace.Tabs[0].Panes[0].Plan.Recurrence!.Frequency);
        Assert.Equal(new TimeOnly(14, 30), restored.Workspace.Tabs[0].Panes[0].Plan.Recurrence!.Time);
        Assert.Equal(document.Workspace.Tabs[0].Panes[0].Id, restored.Workspace.Tabs[0].Panes[0].Id);
        var json = await File.ReadAllTextAsync(store.Path);
        Assert.DoesNotContain("processId", json);
        Assert.DoesNotContain("generation", json);
        Assert.DoesNotContain("nextRun", json);
        Assert.DoesNotContain("Armed", json);
    }

    [Fact]
    public async Task AtomicSaveRetainsLastValidBackupAndDoesNotReplaceOnValidationFailure()
    {
        var store = new WorkspaceStore(Path.Combine(_directory, "state.json"));
        var document = WorkspaceDefaults.Create();
        await store.SaveAsync(document);
        document.Settings.Theme = ThemePreference.Light;
        await store.SaveAsync(document);
        var backup = await WorkspaceStore.ReadAsync<ApplicationDocument>(store.BackupPath);
        Assert.Equal(ThemePreference.System, backup.Settings.Theme);
        document.Workspace.SchemaVersion = 2;
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(document));
        Assert.Equal(ThemePreference.Light, (await store.LoadAsync())!.Settings.Theme);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public async Task CorruptConfigurationIsNotSilentlyReplaced()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "state.json");
        await File.WriteAllTextAsync(path, "{\"schemaVersion\":999}");
        await Assert.ThrowsAsync<JsonException>(() => new WorkspaceStore(path).LoadAsync());
        Assert.Equal("{\"schemaVersion\":999}", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public void ExportCanOmitExecutableScriptsAndEnvironmentValues()
    {
        var workspace = WorkspaceDefaults.Create().Workspace;
        var profile = workspace.Tabs[0].Panes[0].Profile;
        profile.StartupScript = "sensitive startup";
        profile.ResumeScript = "sensitive resume";
        profile.Environment["TOKEN"] = "sensitive";
        var exported = WorkspaceStore.Export(workspace, false);
        Assert.Empty(exported.Tabs[0].Panes[0].Profile.StartupScript);
        Assert.Empty(exported.Tabs[0].Panes[0].Profile.ResumeScript);
        Assert.Empty(exported.Tabs[0].Panes[0].Profile.Environment);
        Assert.Equal("sensitive startup", profile.StartupScript);
    }

    [Theory]
    [InlineData(double.NaN, 900)]
    [InlineData(1450, double.PositiveInfinity)]
    [InlineData(0, 900)]
    [InlineData(1450, 100)]
    public void InvalidRememberedWindowSizesAreRejected(double width, double height)
    {
        var document = WorkspaceDefaults.Create();
        document.MainWindow.Width = width;
        document.MainWindow.Height = height;
        Assert.Throws<InvalidDataException>(() => WorkspaceValidator.Validate(document));
    }

    [Fact]
    public void OlderDocumentsGetCurrentStartupPowerWindowAndRecurrenceDefaults()
    {
        var json = JsonSerializer.SerializeToNode(WorkspaceDefaults.Create(), WorkspaceJson.Options)!;
        json.AsObject().Remove("mainWindow");
        json["settings"]!.AsObject().Remove("preventSleep");
        json["settings"]!.AsObject().Remove("autoStartAndArmOnStartup");
        json["settings"]!.AsObject().Remove("defaultStartupScript");
        json["settings"]!.AsObject().Remove("defaultShellExecutable");
        json["settings"]!.AsObject().Remove("defaultWorkingDirectory");
        json["settings"]!.AsObject().Remove("confirmManualStarts");
        json["settings"]!.AsObject().Remove("terminalCursorBlink");
        json["settings"]!.AsObject().Remove("terminalZoomPercent");
        json["settings"]!.AsObject().Remove("backupRetentionCount");
        foreach (var tab in json["workspace"]!["tabs"]!.AsArray())
            tab!.AsObject().Remove("defaults");
        foreach (var pane in json["workspace"]!["tabs"]![0]!["panes"]!.AsArray())
            pane!["plan"]!.AsObject().Remove("recurrence");
        var restored = json.Deserialize<ApplicationDocument>(WorkspaceJson.Options)!;
        WorkspaceValidator.Validate(restored);
        Assert.False(restored.Settings.PreventSleep);
        Assert.True(restored.Settings.AutoStartAndArmOnStartup);
        Assert.Empty(restored.Settings.DefaultStartupScript);
        Assert.Empty(restored.Settings.DefaultShellExecutable);
        Assert.Empty(restored.Settings.DefaultWorkingDirectory);
        Assert.True(restored.Settings.ConfirmManualStarts);
        Assert.True(restored.Settings.ConfirmCloseWithRunningPanes);
        Assert.True(restored.Settings.TerminalCursorBlink);
        Assert.Equal(100, restored.Settings.TerminalZoomPercent);
        Assert.Equal(1, restored.Settings.BackupRetentionCount);
        Assert.NotNull(restored.Workspace.Tabs[0].Defaults);
        Assert.Equal(1450, restored.MainWindow.Width);
        Assert.Null(restored.Workspace.Tabs[0].Panes[0].Plan.Recurrence);
    }

    [Fact]
    public void AutomaticStartupIsEnabledForNewSettingsAndCanBePersistedExplicitly()
    {
        Assert.True(new AppSettings().AutoStartAndArmOnStartup);
        var document = WorkspaceDefaults.Create();
        Assert.True(document.Settings.AutoStartAndArmOnStartup);
        var restored = WorkspaceJson.Clone(document);
        Assert.True(restored.Settings.AutoStartAndArmOnStartup);
        document.Settings.AutoStartAndArmOnStartup = false;
        Assert.False(WorkspaceJson.Clone(document).Settings.AutoStartAndArmOnStartup);
    }

    [Fact]
    public void EffectivePaneDefaultsApplyFromAppAndWorkspaceOverrides()
    {
        var document = WorkspaceDefaults.Create();
        var profile = document.Profiles[0];
        profile.Executable = "custom-pwsh.exe";
        profile.WorkingDirectory = @"C:\Current";
        profile.KeepShellOpen = true;
        profile.EnableIntegration = false;
        document.Settings.DefaultKeepShellOpen = false;
        document.Settings.DefaultEnableIntegration = true;
        document.Settings.DefaultPaneAccentColor = "#123456";
        document.Settings.DefaultEnvironment["TEAM"] = "Manager";
        var tab = document.Workspace.Tabs[0];
        tab.Defaults = new WorkspaceDefaultsOverride
        {
            ShellExecutable = "workspace-pwsh.exe",
            WorkingDirectory = @"D:\Workspace",
            Floating = false,
            RecurrenceEnabled = false
        };

        var effective = WorkspaceCommands.EffectiveDefaults(document, tab);
        Assert.Equal("workspace-pwsh.exe", effective.ShellExecutable);
        Assert.Equal(@"D:\Workspace", effective.WorkingDirectory);
        Assert.False(effective.Floating);
        Assert.False(effective.KeepShellOpen);
        Assert.True(effective.EnableIntegration);
        Assert.Equal("#123456", effective.PaneAccentColor);
        Assert.Equal("Manager", effective.Environment["TEAM"]);
        Assert.Null(effective.Recurrence);
    }

    [Fact]
    public async Task HourlyDefinitionAndEarliestLaunchPersistWithoutArmingTheSchedule()
    {
        var document = WorkspaceDefaults.Create();
        var pane = document.Workspace.Tabs[0].Panes[0];
        pane.Plan.Recurrence = new() { Frequency = ScheduleFrequency.Hourly };
        pane.Plan.NotBefore = DateTimeOffset.Parse("2026-12-05T13:15:00Z");
        var store = new WorkspaceStore(Path.Combine(_directory, "hourly.json"));
        await store.SaveAsync(document);
        var restored = (await store.LoadAsync())!;
        var plan = restored.Workspace.Tabs[0].Panes[0].Plan;
        Assert.Equal(ScheduleFrequency.Hourly, plan.Recurrence!.Frequency);
        Assert.Equal(pane.Plan.NotBefore, plan.NotBefore);
        var json = await File.ReadAllTextAsync(store.Path);
        Assert.Contains("\"frequency\": \"hourly\"", json);
        Assert.DoesNotContain("nextRun", json);
        Assert.DoesNotContain("Armed", json);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }
}
