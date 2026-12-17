using System.Resources;

namespace VirtualCompany.Api.Controllers;

internal static class ReportProblemText
{
    private static readonly ResourceManager Resources = new(typeof(ReportProblemText));

    // Known report validation messages are owned by this endpoint. Provider-specific details pass through.
    internal static string For(string message) => Resources.GetString(message) ?? message;
}
