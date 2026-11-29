using System.Globalization;
using System.Resources;
using VirtualCompany.Web.Localization.Operations;

namespace VirtualCompany.Web.Tests;

public sealed class CompanyOperationSurfaceTests
{
    [Fact]
    public void Operation_workspace_exposes_authoritative_controls_and_background_visibility()
    {
        var source = Read("src", "VirtualCompany.Web", "Pages", "CompanyOperation.razor");

        var resources = new ResourceManager(typeof(OperationsResources));
        var labels = new (string Key, string English, string Swedish)[]
        {
            ("Pause", "Pause automatic work", "Pausa automatiskt arbete"),
            ("EmergencyStop", "Emergency stop", "Nödstopp"),
            ("AutomaticReviews", "Automatic review activity", "Automatiska granskningar"),
            ("WorkDelivery", "Agent work delivery", "Agenternas arbete"),
            ("CompanyObservations", "Company observations", "Observationer om företaget"),
            ("Usage", "Today's operating usage", "Dagens resursanvändning"),
            ("ModelCalls", "Model calls", "Modellanrop"),
            ("AutomaticReviewsHelp", "Scheduled and event-led company reviews continue while you are signed out.",
                "Schemalagda och händelsestyrda företagsgranskningar fortsätter när du är utloggad.")
        };
        foreach (var (key, english, swedish) in labels)
        {
            var resourceKey = "CompanyOperation" + key;
            Assert.Contains($"OpsText[\"{resourceKey}\"]", source, StringComparison.Ordinal);
            Assert.Equal(english, resources.GetString(resourceKey, CultureInfo.GetCultureInfo("en-GB")));
            Assert.Equal(swedish, resources.GetString(resourceKey, CultureInfo.GetCultureInfo("sv-SE")));
        }
    }

    [Fact]
    public void Operation_client_uses_company_scoped_diagnostics_and_control_routes()
    {
        var source = Read("src", "VirtualCompany.Web", "Services", "CompanyOperationApiClient.cs");

        Assert.Contains("operating/dispatches?take=20", source, StringComparison.Ordinal);
        Assert.Contains("operating/events?take=20", source, StringComparison.Ordinal);
        Assert.Contains("operating/cycle-requests?take=20", source, StringComparison.Ordinal);
        Assert.Contains("operating/snapshots?take=10", source, StringComparison.Ordinal);
        Assert.Contains("operating/emergency-stop", source, StringComparison.Ordinal);
    }

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine([RepositoryRoot(), .. parts]));
    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "src"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root was not found.");
    }
}
