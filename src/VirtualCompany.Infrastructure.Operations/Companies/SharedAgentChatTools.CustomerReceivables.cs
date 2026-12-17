using System.Globalization;
using System.Text.Json.Nodes;
using static VirtualCompany.Application.Finance.CustomerInvoiceWorkflowAgentTools;

namespace VirtualCompany.Infrastructure.Companies;

internal sealed partial class SharedAgentChatTools
{
    private static string? RenderCustomerReceivablesWorkflow(string tool, JsonObject result, bool swedish)
    {
        string Text(string en, string sv) => swedish ? sv : en;
        var culture = CultureInfo.GetCultureInfo(swedish ? "sv-SE" : "en-US");
        static string? Read(JsonNode? value) => SharedAgentChatTurn.ReadText(value);
        static string Label(JsonNode? item, string property) => Read(item?[property])?
            .ReplaceLineEndings(" ").Replace("[", "").Replace("]", "").Replace("*", "").Trim() ?? "";
        string Amount(JsonNode? value, JsonNode? currency) =>
            value is JsonValue json && json.TryGetValue<decimal>(out var amount) && Read(currency) is { Length: 3 } code
                ? $"{amount.ToString("N2", culture)} {code}" : Text("Amount unavailable", "Belopp saknas");
        string Date(JsonNode? value) => DateOnly.TryParseExact(Read(value), "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date) ? date.ToString("d MMM yyyy", culture) : Text("No date recorded", "Inget datum registrerat");
        string Status(JsonNode? value) => Read(value) switch
        {
            "draft" or "draft_created" or "prepared" => Text("Draft", "Utkast"),
            "awaiting_approval" or "pending_approval" => Text("Awaiting approval", "Väntar på godkännande"),
            "approved" => Text("Approved", "Godkänd"),
            "active" => Text("Active", "Aktivt"),
            "paused" => Text("Paused", "Pausat"),
            "ended" => Text("Ended", "Avslutat"),
            "queued" or "pending" => Text("Queued", "I kö"),
            "sending" or "processing" => Text("In progress", "Pågår"),
            "accepted" or "sent" => Text("Sent (accepted by the mail provider)", "Skickad (accepterad av e-postleverantören)"),
            "blocked" => Text("Blocked", "Blockerad"),
            "rejected" => Text("Rejected", "Avslagen"),
            "failed" => Text("Failed", "Misslyckades"),
            "reconciliation_required" => Text("Outcome needs reconciliation", "Utfallet behöver stämmas av"),
            "executed" or "posted" => Text("Completed", "Genomförd"),
            "open" => Text("Open", "Öppet"),
            "disputed" => Text("Disputed", "Bestritt"),
            "promise_pending" => Text("Open payment promise", "Öppet betalningslöfte"),
            "resolved" => Text("Resolved", "Löst"),
            "cancelled" => Text("Cancelled", "Annullerad"),
            _ => Text("Open the record for current status", "Öppna posten för aktuell status")
        };
        string ScheduleLine(JsonNode? schedule) =>
            $"{Label(schedule, "name")} · {Label(schedule, "customerName")} · {Status(schedule?["status"])}";
        string ReminderLine(JsonNode? reminder)
        {
            var delivery = reminder?["delivery"];
            return $"{Text("Stage", "Steg")} {reminder?["stage"]} · {Amount(reminder?["preparedOpenAmount"], reminder?["currency"])} · " +
                Status(delivery?["status"] ?? reminder?["draftStatus"]);
        }

        switch (tool)
        {
            case ListSchedules:
            {
                var list = result["schedules"]?["items"] as JsonArray ?? [];
                if (list.Count == 0) return Text("No recurring billing schedules match these filters.",
                    "Inga återkommande faktureringsscheman matchar filtren.");
                var total = result["schedules"]?["totalCount"]?.ToString() ?? list.Count.ToString(culture);
                return Text($"**Recurring billing schedules** ({total})", $"**Återkommande faktureringsscheman** ({total})") +
                    "\n\n" + string.Join("\n", list.Take(8).Select(schedule => $"- {ScheduleLine(schedule)}"));
            }
            case ReadSchedule:
            case PrepareSchedule:
            case ManageSchedule:
            {
                var schedule = result["schedule"] ?? result["submission"]?["schedule"];
                var preview = result["preview"]?["occurrences"] as JsonArray;
                var message = result["submission"] is not null
                    ? Text("The schedule was submitted for Finance approval.", "Schemat skickades för ekonomigodkännande.")
                    : ScheduleLine(schedule);
                if (preview is { Count: > 0 })
                    message += "\n\n" + string.Join("\n", preview.Select(item =>
                        $"- {Date(item?["issueDate"])} · {Amount(item?["expectedGrossAmount"], item?["currency"])}" +
                        (item?["blockers"] is JsonArray { Count: > 0 } ? $" · {Text("Blocked", "Blockerad")}" : "")));
                if (Read(result["approvalPath"]) is { } approvalPath && approvalPath.StartsWith("/approvals?", StringComparison.Ordinal))
                    message += $"\n\n[{Text("Open approval", "Öppna godkännande")}]({approvalPath})";
                return message;
            }
            case ReadReminder:
            {
                var reminders = result["reminders"] as JsonArray ?? [];
                return reminders.Count == 0
                    ? Text("No payment reminder is recorded for this invoice.", "Ingen betalningspåminnelse har registrerats för den här fakturan.")
                    : Text("**Payment reminders**", "**Betalningspåminnelser**") + "\n\n" +
                      string.Join("\n", reminders.Select(reminder => $"- {ReminderLine(reminder)}"));
            }
            case SendReminder:
                return $"{Text("Payment reminder delivery", "Leverans av betalningspåminnelse")} · {Status(result["delivery"]?["status"])}";
            case ReadCollectionCase:
            case UpdateCollectionCase:
            {
                var entry = result["case"];
                var followUp = (result["collections"]?["items"] as JsonArray)?.FirstOrDefault();
                var message = entry is null ? Text("There is no collection case for this invoice.",
                    "Den här fakturan har inget inkassoärende.") : $"{Text("Collection case", "Inkassoärende")} · {Status(entry["status"])}";
                if (followUp is not null)
                    message += $"\n\n{Text("Outstanding", "Utestående")} · {Amount(followUp["outstanding"], followUp["currency"])}";
                if (entry?["isOnHold"] is JsonValue onHold && onHold.TryGetValue<bool>(out var held) && held)
                    message += $"\n\n{Text("Collection contact is on hold.", "Kontakten i inkassoärendet är pausad.")}";
                if (Read(entry?["promiseStatus"]) == "pending")
                    message += $"\n\n{Text("Payment promised by", "Betalning utlovad senast")} {Date(entry?["promiseDueDate"])}";
                return message;
            }
            case ReadCorrection:
            case ExecuteCorrection:
            {
                var correction = result["correction"];
                var message = $"{Text("Invoice correction", "Fakturakorrigering")} · {Status(correction?["status"])}";
                if (correction?["amount"] is not null)
                    message += $" · {Amount(correction["amount"], correction["currency"])}";
                return message;
            }
            case ProposeAllocation:
                return Text("A payment allocation candidate is ready for review.", "Ett förslag till betalningsfördelning är klart för granskning.") +
                    $"\n\n- {Text("Proposed amount", "Föreslaget belopp")} · {Amount(result["amount"], result["currency"])}" +
                    $"\n- {Text("Invoice balance", "Fakturasaldo")} · {Amount(result["openBalance"], result["currency"])}" +
                    $"\n- {Text("Payment available", "Tillgängligt från betalningen")} · {Amount(result["availablePaymentAmount"], result["currency"])}";
            case ApplyAllocation:
            case ReadAllocation:
                return Text("**Recorded payment allocation**", "**Registrerad betalningsfördelning**") + "\n\n" +
                    Amount(result["allocation"]?["allocatedAmount"], result["allocation"]?["currency"]);
            default:
                return null;
        }
    }
}
