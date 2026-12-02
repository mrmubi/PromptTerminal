using PromptTerminal.Core.Terminal;

namespace PromptTerminal.Core.Models;

public static class WorkspaceDefaults
{
    public static ApplicationDocument Create()
    {
        var document = new ApplicationDocument();
        var profile = new LaunchProfile { Executable = ShellLauncher.FindDefaultShell() };
        document.Profiles.Add(profile);
        var tab = WorkspaceLayout.AddTab(document.Workspace, "My workspace");
        WorkspaceLayout.AddPane(tab, new PaneDefinition
        {
            Name = "PowerShell",
            Profile = WorkspaceJson.Clone(profile)
        });
        document.Snippets.AddRange([
            new PromptSnippet { Name = "Review changes", Text = "Review the current changes for correctness and regressions. Run the relevant tests and summarize the findings." },
            new PromptSnippet { Name = "Implement and verify", Text = "Implement the requested change, preserve existing behavior, and run focused tests. Report any remaining limitations." },
            new PromptSnippet { Name = "Summarize progress", Text = "Summarize completed work, changed files, test results, and remaining blockers." }
        ]);
        var team = new WorkspaceTab { Name = "Agent team" };
        foreach (var name in new[] { "Planner", "Implementer", "Reviewer", "Tests" })
        {
            var agent = WorkspaceJson.Clone(profile);
            agent.Id = Guid.NewGuid();
            agent.Name = name;
            if (name == "Tests") agent.StartupScript = "dotnet test";
            WorkspaceLayout.AddPane(team, new PaneDefinition { Name = name, Profile = agent },
                axis: name == "Reviewer" ? SplitAxis.Vertical : SplitAxis.Horizontal);
        }
        document.Templates.Add(new TabTemplate { Name = "Agent team", Tab = team });
        return document;
    }

    public static ApplicationDocument CreateFirstRun()
    {
        var document = Create();
        var profile = document.Profiles[0];
        var manager = WorkspaceLayout.AddTab(document.Workspace, "Manager View");
        var panes = new[]
        {
            (
                "Urgent Work",
                "Review my email and Teams chats. Identify urgent requests, blockers, decisions needed today, and deadlines for the next 2-3 hours. Prioritize the items, cite the source, and recommend a concrete next action."
            ),
            (
                "Pending Responses",
                "List my email and Teams messages where I am mentioned or directly asked a question and I have not responded. Rank them by urgency and age, summarize the expected response, and suggest a concise reply."
            ),
            (
                "Meetings & Decisions",
                "Review my upcoming meetings and related recent email and Teams conversations. Identify preparation gaps, decisions expected, commitments I owe, and follow-up items. Put today's actions first."
            ),
            (
                "Projects & Deliverables",
                "Summarize my active projects, deliverables, and dependencies from the Microsoft work tools available to you. Highlight missed or upcoming milestones, unclear owners, blocked work, and actions needed from me."
            ),
            (
                "Incidents & Operational Risk",
                "Summarize active incidents and operational risks assigned to me or my direct reports. Exclude mitigated or closed items. Highlight missing updates, long-running items, customer impact, and pending responses."
            ),
            (
                "Executive Daily Brief",
                "Create a concise manager daily brief from my email, Teams, meetings, projects, and incidents. Include the top priorities, important responses owed, key risks, decisions needed, wins, and recommended next actions."
            )
        };
        foreach (var (name, prompt) in panes)
        {
            var agent = WorkspaceJson.Clone(profile);
            agent.Id = Guid.NewGuid();
            agent.Name = name;
            agent.StartupScript = $"agency copilot -p \"{prompt}\"";
            WorkspaceLayout.AddPane(manager, new PaneDefinition
            {
                Name = name,
                Profile = agent,
                Plan = new LaunchPlan
                {
                    Recurrence = new RecurringSchedule
                    {
                        Frequency = ScheduleFrequency.Hourly
                    }
                }
            }, floating: true);
        }
        document.Workspace.ActiveTabId = manager.Id;
        document.Templates.Add(new TabTemplate { Name = "Manager View", Tab = WorkspaceLayout.Duplicate(manager) });
        return document;
    }
}
