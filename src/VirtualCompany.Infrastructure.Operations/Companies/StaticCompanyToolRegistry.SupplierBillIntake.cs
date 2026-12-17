using System.Text.Json.Nodes;
using VirtualCompany.Application.Finance;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class StaticCompanyToolRegistry
{
    private static JsonObject SupplierBillIntakeInputSchema(string tool)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        void AddRequired(string name, JsonObject schema)
        {
            properties[name] = schema;
            required.Add(name);
        }

        switch (tool)
        {
            case SupplierBillIntakeAgentTools.ListInbox:
                properties["limit"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 25 };
                break;
            case SupplierBillIntakeAgentTools.ScanMailbox:
                AddRequired("connectionId", new() { ["type"] = "string", ["format"] = "uuid" });
                break;
            case SupplierBillIntakeAgentTools.ReadInboxItem:
            case SupplierBillIntakeAgentTools.ApplyBusinessReview:
            case SupplierBillIntakeAgentTools.RequestFortnoxRegistration:
                AddRequired("inboxItemId", new() { ["type"] = "string", ["format"] = "uuid" });
                if (tool != SupplierBillIntakeAgentTools.ReadInboxItem)
                {
                    AddRequired("expectedReviewHash", ReviewHashSchema());
                    AddRequired("rationale", new() { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 1000 });
                }
                if (tool == SupplierBillIntakeAgentTools.ApplyBusinessReview)
                    AddRequired("action", new() { ["type"] = "string", ["enum"] = new JsonArray(SupplierBillIntakeAgentTools.Approve,
                        SupplierBillIntakeAgentTools.Reject, SupplierBillIntakeAgentTools.RequestClarification) });
                break;
            case SupplierBillIntakeAgentTools.LinkSourcePdf:
                AddRequired("inboxItemId", new() { ["type"] = "string", ["format"] = "uuid" });
                AddRequired("attachmentSnapshotId", new() { ["type"] = "string", ["format"] = "uuid" });
                AddRequired("expectedSourceSha256", ReviewHashSchema());
                AddRequired("expectedReviewHash", ReviewHashSchema());
                break;
            case SupplierBillIntakeAgentTools.ApplyFortnoxDraftAction:
                AddRequired("billId", new() { ["type"] = "string", ["format"] = "uuid" });
                AddRequired("action", new() { ["type"] = "string", ["enum"] = new JsonArray(SupplierBillIntakeAgentTools.AttachSource,
                    SupplierBillIntakeAgentTools.UpdateDraft, SupplierBillIntakeAgentTools.Bookkeep) });
                AddRequired("expectedProviderReviewHash", ReviewHashSchema());
                break;
        }

        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = required,
            ["additionalProperties"] = false
        };
    }

    private static JsonObject ReviewHashSchema() =>
        new() { ["type"] = "string", ["minLength"] = 64, ["maxLength"] = 64 };
}
