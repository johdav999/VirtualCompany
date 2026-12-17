using System.Text.Json.Nodes;
using static VirtualCompany.Application.Finance.CustomerInvoiceWorkflowAgentTools;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class StaticCompanyToolRegistry
{
    private static JsonObject? CustomerReceivablesInputSchema(string tool)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        void Add(string name, JsonObject shape, bool optional = false)
        {
            properties[name] = shape;
            if (!optional) required.Add(name);
        }

        static JsonObject Id(string? recordType = null)
        {
            var value = new JsonObject { ["type"] = "string", ["format"] = "uuid" };
            if (recordType is not null) value["x-chat-record-type"] = recordType;
            return value;
        }

        static JsonObject Text(int maximum) => new() { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = maximum };
        static JsonObject EnumOf(params string[] values) => new()
        {
            ["type"] = "string", ["enum"] = new JsonArray(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray())
        };
        static JsonObject Date(string format = "date") => new() { ["type"] = "string", ["format"] = format };
        static JsonObject Version(int minimum = 1) => new() { ["type"] = "integer", ["minimum"] = minimum };
        static JsonObject Hash() => new() { ["type"] = "string", ["pattern"] = "^[a-fA-F0-9]{64}$", ["minLength"] = 64, ["maxLength"] = 64 };
        static JsonObject Amount() => new() { ["type"] = "number", ["exclusiveMinimum"] = 0 };

        switch (tool)
        {
            case ListSchedules:
                Add("customerId", Id("customer"), true);
                Add("status", Text(32), true);
                break;
            case ReadSchedule:
            case ManageSchedule:
                Add("scheduleId", Id("customer_invoice_schedule"));
                if (tool == ManageSchedule)
                {
                    Add("expectedVersion", Version());
                    Add("action", EnumOf("submit", "activate", "pause", "resume", "end"));
                }
                break;
            case PrepareSchedule:
                Add("schedule", JsonNode.Parse(CustomerScheduleDraftSchema)!.AsObject());
                Add("scheduleId", Id("customer_invoice_schedule"), true);
                Add("expectedVersion", Version(), true);
                break;
            case ReadCollectionCase:
            case UpdateCollectionCase:
                Add("invoiceId", Id("invoice"));
                if (tool == UpdateCollectionCase)
                {
                    Add("expectedVersion", Version(0));
                    Add("caseId", Id("customer_collection_case"), true);
                    Add("action", EnumOf("record_dispute", "resolve_dispute", "record_promise", "resolve_promise", "record_response"));
                    Add("amount", Amount(), true);
                    Add("dueDate", Date(), true);
                    Add("reason", Text(1000), true);
                    Add("ownerUserId", Id("finance_collection_owner"), true);
                    Add("followUpDueUtc", Date("date-time"), true);
                    Add("kept", new() { ["type"] = "boolean" }, true);
                    Add("responseType", new() { ["type"] = "string", ["pattern"] = "^[a-zA-Z0-9_-]{1,40}$" }, true);
                }
                break;
            case ReadReminder:
            case SendReminder:
                Add("invoiceId", Id("invoice"));
                Add("reminderDraftId", Id("customer_reminder_draft"), tool == ReadReminder);
                if (tool == SendReminder)
                {
                    Add("expectedVersion", Version());
                    Add("expectedSourceHash", Hash());
                }
                break;
            case ReadCorrection:
            case ExecuteCorrection:
                Add("correctionId", Id("customer_invoice_correction"));
                if (tool == ExecuteCorrection)
                {
                    Add("expectedVersion", Version());
                    Add("expectedSourceHash", Hash());
                    Add("seriesId", Id("statutory_document_series"), true);
                    Add("fiscalPeriodId", Id("fiscal_period"), true);
                    Add("accountingDate", Date(), true);
                    Add("voucherSeriesCode", Text(30), true);
                    Add("expenseAccountId", Id("account"), true);
                }
                break;
            case ReadAllocation:
                Add("allocationId", Id("customer_payment_allocation"));
                break;
            case ApplyAllocation:
                Add("invoiceId", Id("invoice"));
                Add("paymentId", Id("payment"));
                Add("amount", Amount());
                Add("expectedSourceHash", Hash());
                break;
            default:
                return null;
        }

        return new() { ["type"] = "object", ["additionalProperties"] = false, ["properties"] = properties, ["required"] = required };
    }

    private const string CustomerScheduleDraftSchema = """
        {"type":"object","additionalProperties":false,
         "required":["customerId","name","startDate","cadence","billingDay","timeZoneId","businessDayConvention",
           "prorationRule","dueDateOffsetDays","documentType","currency","paymentTermKind","paymentTermDays","deliveryIntent",
           "lines","evidenceDocumentIds"],
         "properties":{
           "customerId":{"type":"string","format":"uuid"},"name":{"type":"string","minLength":1,"maxLength":160},
           "startDate":{"type":"string","format":"date"},"endDate":{"type":"string","format":"date"},
           "cadence":{"type":"string","maxLength":30},"billingDay":{"type":"integer","minimum":1,"maximum":31},
           "timeZoneId":{"type":"string","minLength":1,"maxLength":100},
           "businessDayConvention":{"type":"string","maxLength":50},"prorationRule":{"type":"string","maxLength":50},
           "dueDateOffsetDays":{"type":"integer","minimum":0,"maximum":365},
           "documentType":{"type":"string","maxLength":40},"currency":{"type":"string","pattern":"^[A-Z]{3}$"},
           "paymentTermKind":{"type":"string","maxLength":40},"paymentTermDays":{"type":"integer","minimum":0,"maximum":365},
           "buyerReference":{"type":"string","maxLength":160},"sellerReference":{"type":"string","maxLength":160},
           "notes":{"type":"string","maxLength":1000},"deliveryIntent":{"type":"string","maxLength":40},
           "evidenceDocumentIds":{"type":"array","maxItems":20,"items":{"type":"string","format":"uuid"}},
           "lines":{"type":"array","minItems":1,"maxItems":25,"items":{
             "type":"object","additionalProperties":false,
             "required":["sequence","description","quantity","unit","unitPrice","discountPercent","taxRuleKey","taxClassification","taxEvidence"],
             "properties":{
               "sequence":{"type":"integer","minimum":1,"maximum":25},"description":{"type":"string","minLength":1,"maxLength":250},
               "quantity":{"type":"number","exclusiveMinimum":0},"unit":{"type":"string","maxLength":30},
               "unitPrice":{"type":"number","minimum":0},"discountPercent":{"type":"number","minimum":0,"maximum":100},
               "taxRuleKey":{"type":"string","maxLength":80},"taxClassification":{"type":"string","maxLength":80},
               "taxEvidence":{"type":"array","maxItems":20,"items":{"type":"object","additionalProperties":false,
                 "required":["classification"],"properties":{
                 "classification":{"type":"string","minLength":1,"maxLength":100},"sourceReference":{"type":"string","maxLength":250}}}},
               "dimensionFacts":{"type":"object","maxProperties":20,"additionalProperties":{"type":"string","maxLength":160}},
               "revenueAccountRoleKey":{"type":"string","maxLength":80},
               "sourceReference":{"type":"string","maxLength":160},"orderReference":{"type":"string","maxLength":160}
             }
           }}
         }}
        """;
}
