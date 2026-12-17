using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Api.Controllers;

internal static class CaptureUatBridge
{
    internal static readonly Guid AgentId = Guid.Parse("564ad531-8fc7-4d33-a276-765d5af77412");

    // The existing fixture forwards ordinary HTTP to TestServer. A WebSocket
    // upgrade needs the network listener and the composed API's relay instance.
    public static void Map(WebApplication fixture, IServiceProvider api)
    {
        fixture.UseWebSockets();
        fixture.MapGet("/api/marketing/capture-bridge/{workstationCompany:guid}",
            async (Guid workstationCompany, HttpContext context, CancellationToken ct) =>
            {
                var controller = new CaptureWorkstationController(api.GetRequiredService<CaptureBridgeRelay>())
                { ControllerContext = new ControllerContext { HttpContext = context } };
                var result = await controller.Connect(workstationCompany, ct);
                if (result is StatusCodeResult status) context.Response.StatusCode = status.StatusCode;
            });
    }
}
