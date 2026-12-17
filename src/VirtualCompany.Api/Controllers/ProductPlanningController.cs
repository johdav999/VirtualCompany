using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtualCompany.Application.Authorization;
using VirtualCompany.Application.Products;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Api.Controllers;

[ApiController]
[Route("api/companies/{companyId:guid}/products/planning")]
[Authorize(Policy = CompanyPolicies.CompanyMember)]
[RequireCompanyContext]
public sealed class ProductPlanningController(IProductPlanningService planning, IProductFeedbackSourceService feedbackSources) : ControllerBase
{
    [HttpGet]
    public Task<IActionResult> Workspace(Guid companyId, CancellationToken ct) =>
        Execute(async () => Ok(await planning.GetAsync(companyId, ct)));

    [HttpGet("feedback-sources/{kind}/{sourceId:guid}")]
    public Task<IActionResult> FeedbackSource(Guid companyId, ProductFeedbackSourceKind kind, Guid sourceId, CancellationToken ct) =>
        Execute(async () => await feedbackSources.GetAsync(companyId, kind, sourceId, ct) is { } source ? Ok(source) : NotFound());

    [HttpPut("feedback-sources/{kind}/{sourceId:guid}")]
    public Task<IActionResult> SetFeedbackSource(Guid companyId, ProductFeedbackSourceKind kind, Guid sourceId,
        SetProductFeedbackLinkRequest request, CancellationToken ct) =>
        Execute(async () => await feedbackSources.SetAsync(companyId, kind, sourceId, request, ct) ? NoContent() : NotFound(), feedbackLink: true);

    [HttpPost("feedback")]
    [Authorize(Policy = CompanyPolicies.CompanyOwnerOrAdmin)]
    public Task<IActionResult> AddFeedback(Guid companyId, AddProductFeedbackRequest request, CancellationToken ct) =>
        Execute(async () => Ok(await planning.AddFeedbackAsync(companyId, request, ct)));

    [HttpDelete("feedback/{id:guid}")]
    [Authorize(Policy = CompanyPolicies.CompanyOwnerOrAdmin)]
    public Task<IActionResult> RemoveFeedback(Guid companyId, Guid id, CancellationToken ct) =>
        Execute(async () => await planning.RemoveFeedbackAsync(companyId, id, ct) ? NoContent() : NotFound());

    [HttpPost("items")]
    [Authorize(Policy = CompanyPolicies.CompanyOwnerOrAdmin)]
    public Task<IActionResult> SaveItem(Guid companyId, SaveProductRoadmapItemRequest request, CancellationToken ct) =>
        Execute(async () => await planning.SaveItemAsync(companyId, request, ct) is { } saved ? Ok(saved) : NotFound());

    private async Task<IActionResult> Execute(Func<Task<IActionResult>> action, bool feedbackLink = false)
    {
        var language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        try
        {
            return await action();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (ArgumentException)
        {
            if (feedbackLink) return Problem(statusCode: 400, title: language switch
            {
                "sv" => "Välj en produkt som du har tillgång till.",
                "es" => "Selecciona un producto al que tengas acceso.",
                "fr" => "Sélectionnez un produit auquel vous avez accès.",
                _ => "Choose a product you can access."
            });
            return Problem(statusCode: 400, title: language switch
            {
                "sv" => "Kontrollera produkt, ansvarig, obligatoriska uppgifter och HTTPS-länk.",
                "es" => "Revisa el producto, la persona responsable, los campos obligatorios y el enlace HTTPS.",
                "fr" => "Vérifiez le produit, le responsable, les champs obligatoires et le lien HTTPS.",
                _ => "Check the product, owner, required details and HTTPS link."
            });
        }
        catch (ProductPlanningConflictException)
        {
            if (feedbackLink) return Problem(statusCode: 409, title: language switch
            {
                "sv" => "Produktlänken har ändrats. Läs in den igen innan du sparar.",
                "es" => "El enlace al producto ha cambiado. Vuelve a cargarlo antes de guardar.",
                "fr" => "Le lien vers le produit a changé. Rechargez-le avant d’enregistrer.",
                _ => "The product link has changed. Reload it before saving."
            });
            return Problem(statusCode: 409, title: language switch
            {
                "sv" => "Planposten har ändrats. Läs in den igen innan du sparar.",
                "es" => "La acción ha cambiado. Vuelve a cargarla antes de guardar.",
                "fr" => "L’action a changé. Rechargez-la avant d’enregistrer.",
                _ => "The roadmap item has changed. Reload it before saving."
            });
        }
    }
}
