using VirtualCompany.Application.Agents;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class StaticCompanyToolRegistry
{
    private static ToolDefinitionManifest CatalogDefinition(string tool) =>
        SalesDefinition(tool, ToolActionType.Read,
            """
            {"type":"object","additionalProperties":false,"properties":{"query":{"type":"string","maxLength":160},"revisionId":{"type":"string","format":"uuid"},"market":{"type":"string","maxLength":80},"channel":{"type":"string","maxLength":80}}}
            """, "offerings") with
        {
            SelectionMetadata = new ToolSelectionMetadata(
                "Look up approved company products, available offerings, prices and limitations. Provide a revision ID to read exact historical terms.",
                "read", ["offering"], "Read only.", [], 0, "none", "not_required",
                "Approved catalog evidence, revision availability and direct record links.",
                ["What products can we promote?", "What price can I quote?", "Vilka produkter och priser är godkända?"],
                ["product", "offering", "pricing", "catalog"])
        };
}
