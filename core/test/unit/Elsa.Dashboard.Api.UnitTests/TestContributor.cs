using Elsa.Authorization;
using Elsa.Dashboard.Abstractions.Contracts;
using Elsa.Dashboard.Abstractions.Models;
using Elsa.Dashboard.Api.Permissions;
using Elsa.Diagnostics.ConsoleLogs.Permissions;
using Elsa.Diagnostics.StructuredLogs.Permissions;
using Elsa.Workflows.Api.Permissions;

namespace Elsa.Dashboard.Api.UnitTests;

internal sealed class TestContributor(string id, int order) : IDashboardContributor
{
    public static readonly DashboardPermission WholeOverview = new(DashboardResourcePermissions.Dashboard, CoreVerbs.View);
    public static readonly DashboardPermission RuntimeView = new(WorkflowPermissions.Runtime, CoreVerbs.View);
    public static readonly DashboardPermission InstancesView = new(WorkflowPermissions.Instances, CoreVerbs.View);
    public static readonly DashboardPermission StructuredLogsView = new(StructuredLogsResourcePermissions.StructuredLogs, CoreVerbs.View);
    public static readonly DashboardPermission ConsoleLogsView = new(ConsoleLogsResourcePermissions.ConsoleLogs, CoreVerbs.View);

    public const string InstancesMetric = "instances";
    public const string InstancesPanel = "instances-panel";
    public const string InstancesFinding = "instances-finding";
    public const string LogsPanel = "logs-panel";

    /// <summary>A contributor supplying every section, each guarded by the permission of its data.</summary>
    public static TestContributor Declared() => new("declared", 1)
    {
        Overview = SectionData() with
        {
            Metrics =
            [
                new() { Id = InstancesMetric, Label = "Instances", Permission = InstancesView },
                new() { Id = "runtime", Label = "Runtime", Permission = RuntimeView },
                new() { Id = "both", Label = "Both", Permission = WholeOverview }
            ],
            Panels =
            [
                new() { Id = InstancesPanel, Title = "Instances", Permission = InstancesView },
                new() { Id = LogsPanel, Title = "Logs", Permission = StructuredLogsView },
                new() { Id = "both", Title = "Both", Permission = WholeOverview }
            ]
        },
        OverviewPermissions = new()
        {
            Runtime = RuntimeView,
            WorkflowInstances = InstancesView,
            StructuredLogs = StructuredLogsView,
            ConsoleLogs = ConsoleLogsView
        },
        Findings =
        [
            new() { Id = InstancesFinding, Message = "Instances", Permission = InstancesView },
            new() { Id = "logs-finding", Message = "Logs", Permission = StructuredLogsView }
        ],
        Trend = new() { Buckets = [new() { CreatedOrStarted = 1 }], Permission = InstancesView },
        RecentActivity = new() { Items = [new() { InstanceId = "instance", DefinitionId = "definition", Status = "Finished", SubStatus = "Finished" }], Permission = InstancesView },
        Hotspots = new() { Items = [new() { DefinitionId = "definition", Value = 1 }], Permission = InstancesView }
    };

    /// <summary>A contributor supplying every section, as a third party would before declaring any permission.</summary>
    public static TestContributor Undeclared() => new("undeclared", 2)
    {
        Overview = SectionData() with { Metrics = [new() { Id = "undeclared", Label = "Undeclared" }] },
        Findings = [new() { Id = "undeclared", Message = "Undeclared" }],
        Trend = new() { Buckets = [new() { CreatedOrStarted = 10 }] },
        RecentActivity = new() { Items = [new() { InstanceId = "undeclared", DefinitionId = "undeclared", Status = "Finished", SubStatus = "Finished" }] },
        Hotspots = new() { Items = [new() { DefinitionId = "undeclared", Value = 10 }] }
    };

    /// <summary>Starts a contributor that states only the sections and permissions the test cares about.</summary>
    public static Builder Configure(string id, int order)
    {
        return new(id, order);
    }

    internal sealed class Builder(string id, int order)
    {
        private DashboardOverviewContribution _overview = new();
        private bool _hasOverview;
        private DashboardOverviewPermissions? _permissions;

        public Builder Runtime(DashboardRuntimeStatus runtime, DashboardPermission? permission = null)
        {
            return WithOverview(_overview with { Runtime = runtime }, permissions => permissions with { Runtime = permission }, permission);
        }

        public Builder WorkflowInstances(DashboardWorkflowInstanceMetrics metrics, DashboardPermission? permission = null)
        {
            return WithOverview(_overview with { WorkflowInstances = metrics }, permissions => permissions with { WorkflowInstances = permission }, permission);
        }

        public Builder StructuredLogs(DashboardStructuredLogSummary summary, DashboardPermission? permission = null)
        {
            var diagnostics = _overview.Diagnostics ?? new();
            return WithOverview(
                _overview with { Diagnostics = diagnostics with { StructuredLogs = summary } },
                permissions => permissions with { StructuredLogs = permission },
                permission);
        }

        public Builder ConsoleLogs(DashboardConsoleLogSummary summary, DashboardPermission? permission = null)
        {
            var diagnostics = _overview.Diagnostics ?? new();
            return WithOverview(
                _overview with { Diagnostics = diagnostics with { ConsoleLogs = summary } },
                permissions => permissions with { ConsoleLogs = permission },
                permission);
        }

        public Builder Metrics(IReadOnlyCollection<DashboardMetricCard> metrics)
        {
            _hasOverview = true;
            _overview = _overview with { Metrics = metrics };
            return this;
        }

        public Builder Permissions(DashboardOverviewPermissions permissions)
        {
            _permissions = permissions;
            return this;
        }

        public TestContributor Build()
        {
            return new(id, order)
            {
                Overview = _hasOverview ? _overview : null,
                OverviewPermissions = _permissions
            };
        }

        private Builder WithOverview(
            DashboardOverviewContribution overview,
            Func<DashboardOverviewPermissions, DashboardOverviewPermissions> declare,
            DashboardPermission? permission)
        {
            _hasOverview = true;
            _overview = overview;
            if (permission is not null)
            {
                _permissions = declare(_permissions ?? new());
            }

            return this;
        }
    }

    private static DashboardOverviewContribution SectionData() => new()
    {
        Runtime = new() { Status = DashboardRuntimeStatusKeys.AcceptingWork },
        WorkflowInstances = new() { Running = 3 },
        Diagnostics = new()
        {
            StructuredLogs = new() { Capability = DashboardCapabilityStatus.Available, SourceCount = 2 },
            ConsoleLogs = new() { Capability = DashboardCapabilityStatus.Available, SourceCount = 4 }
        }
    };

    public string Id { get; } = id;

    public int Order { get; } = order;

    public DashboardOverviewPermissions? OverviewPermissions { get; init; }

    /// <summary>How many times the dashboard invoked this contributor.</summary>
    public int Invocations { get; private set; }

    public DashboardOverviewContribution? Overview { get; init; }

    public IReadOnlyCollection<DashboardFinding> Findings { get; init; } = [];

    public DashboardTrendResponse? Trend { get; init; }

    public DashboardRecentActivityResponse? RecentActivity { get; init; }

    public DashboardWorkflowHotspotsResponse? Hotspots { get; init; }

    public ValueTask<DashboardOverviewContribution?> GetOverviewAsync(DashboardContext context) => Invoked(Overview);

    public ValueTask<IReadOnlyCollection<DashboardFinding>> GetFindingsAsync(DashboardContext context) => Invoked(Findings);

    public ValueTask<DashboardTrendResponse?> GetWorkflowTrendsAsync(DashboardTrendContext context) => Invoked(Trend);

    public ValueTask<DashboardRecentActivityResponse?> GetRecentActivityAsync(DashboardListContext context) => Invoked(RecentActivity);

    public ValueTask<DashboardWorkflowHotspotsResponse?> GetWorkflowHotspotsAsync(DashboardHotspotsContext context) => Invoked(Hotspots);

    private ValueTask<T> Invoked<T>(T result)
    {
        Invocations++;
        return ValueTask.FromResult(result);
    }
}
