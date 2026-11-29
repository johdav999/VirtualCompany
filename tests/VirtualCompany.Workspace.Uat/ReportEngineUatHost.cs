using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using VirtualCompany.Api.Tests;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Operations.Reporting;

internal static class ReportEngineUatHost
{
    public static async Task RunAsync(string[] args)
    {
        using var factory = new ReportingUatFactory();
        await factory.SeedAsync(db =>
        {
            db.Users.Add(new User(Guid.NewGuid(), "p01-owner@example.com", "Reporting UAT owner", "dev-header", "p01-owner"));
            return Task.CompletedTask;
        });
        await AccountingFixture.InitializeAsync(factory);
        await factory.SeedAsync(db =>
        {
            var customer = new FinanceCounterparty(Guid.NewGuid(), AccountingFixture.CompanyId, "Chart UAT customer", "customer");
            db.FinanceCounterparties.Add(customer);
            foreach (var (number, due, amount) in new[]
            {
                ("CHART-001", new DateTime(2026, 9, 25, 0, 0, 0, DateTimeKind.Utc), 3500m),
                ("CHART-002", new DateTime(2026, 8, 20, 0, 0, 0, DateTimeKind.Utc), 1800m),
                ("CHART-003", new DateTime(2026, 7, 15, 0, 0, 0, DateTimeKind.Utc), 4200m)
            }) db.FinanceInvoices.Add(new FinanceInvoice(Guid.NewGuid(), AccountingFixture.CompanyId, customer.Id,
                number, due.AddDays(-30), due, amount, "SEK", "approved", settlementStatus: "unpaid"));
            return Task.CompletedTask;
        });
        using var api = factory.CreateClient(new() { AllowAutoRedirect = false });
        var builder = WebApplication.CreateBuilder(args);
        builder.Logging.ClearProviders();
        var app = builder.Build();
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(Path.GetFullPath("assets/charting")),
            RequestPath = "/_uat/charting"
        });
        app.Run(async context =>
        {
            if (context.Request.Path == "/_uat/charts")
            {
                context.Response.ContentType = "text/html; charset=utf-8";
                await context.Response.WriteAsync(await File.ReadAllTextAsync("tests/VirtualCompany.Workspace.Uat/ChartGallery.html", context.RequestAborted));
                return;
            }
            if (context.Request.Path == "/_uat/health")
            {
                await Results.Ok(new { companyId = AccountingFixture.CompanyId, periodId = AccountingFixture.September,
                    subject = "p01-owner", fixture = "Report engine composed API" }).ExecuteAsync(context);
                return;
            }
            if (context.Request.Path == "/_uat/reports/dispatch" && context.Request.Method == "POST")
            {
                await factory.ExecuteScopeAsync(async scope =>
                {
                    var worker = ActivatorUtilities.CreateInstance<ReportingBackgroundService>(scope.ServiceProvider);
                    await worker.PollAsync(context.RequestAborted);
                });
                context.Response.StatusCode = 204;
                return;
            }
            using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), context.Request.Path + context.Request.QueryString);
            if (context.Request.ContentLength > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding")) request.Content = new StreamContent(context.Request.Body);
            foreach (var header in context.Request.Headers.Where(x => !string.Equals(x.Key, "Host", StringComparison.OrdinalIgnoreCase)))
                if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray()) && request.Content is not null)
                    request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
            using var response = await api.SendAsync(request, context.RequestAborted);
            context.Response.StatusCode = (int)response.StatusCode;
            foreach (var header in response.Headers.Concat(response.Content.Headers)) context.Response.Headers[header.Key] = header.Value.ToArray();
            context.Response.Headers.Remove("transfer-encoding");
            await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
        });
        await app.RunAsync();
    }

    private sealed class ReportingUatFactory : ExecutionControlNativeFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseContentRoot(Path.GetFullPath("src/VirtualCompany.Api"));
        }
    }
}
