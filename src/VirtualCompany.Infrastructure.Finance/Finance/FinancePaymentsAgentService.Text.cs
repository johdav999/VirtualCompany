using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class FinancePaymentsAgentService
{
    private static string PaymentMessage(string reason, bool swedish)
    {
        string Text(string en, string sv) => swedish ? sv : en;
        return reason switch
        {
            "finance_payment_action_unavailable" => Text(
                "The requested payment action is unavailable in this Finance workflow.",
                "Den begärda betalningsåtgärden är inte tillgänglig i det här ekonomiflödet."),
            "finance_payment_agent_approval_required" => Text(
                "This payment workflow action requires an authorized Finance user and its approved review.",
                "Betalningsåtgärden kräver en behörig ekonomianvändare och ett godkänt granskningsbeslut."),
            "finance_payment_selection_required" or PaymentBatchReasonCodes.NoObligations => Text(
                "Choose the current payment obligations and the planned execution date.",
                "Välj de aktuella betalningsåtagandena och planerat betalningsdatum."),
            PaymentBatchReasonCodes.BatchNotFound or PaymentExecutionReasonCodes.NotFound => Text(
                "The payment batch or execution is unavailable in this company.",
                "Betalningsbatchen eller körningen är inte tillgänglig i det här företaget."),
            PaymentBatchReasonCodes.ObligationNotFound => Text(
                "This payment obligation is unavailable in the active company.",
                "Betalningsåtagandet är inte tillgängligt i det aktiva företaget."),
            PaymentBatchReasonCodes.ObligationDuplicate or PaymentExecutionReasonCodes.AlreadyExists => Text(
                "Review the existing payment batch before proposing this obligation again.",
                "Granska den befintliga betalningsbatchen innan åtagandet föreslås igen."),
            PaymentBatchReasonCodes.BeneficiaryChanged or PaymentExecutionReasonCodes.BeneficiaryChanged => Text(
                "The verified beneficiary details changed. Review them before continuing.",
                "Den verifierade betalningsmottagarens uppgifter har ändrats. Granska dem innan du fortsätter."),
            PaymentBatchReasonCodes.BeneficiaryMissing or PaymentBatchReasonCodes.BeneficiaryUnverified => Text(
                "Verify the beneficiary details in the Payments workspace.",
                "Verifiera betalningsmottagarens uppgifter i betalningsvyn."),
            PaymentBatchReasonCodes.ObligationHeld or PaymentBatchReasonCodes.ObligationDisputed => Text(
                "Resolve the payment hold or dispute before preparing this obligation.",
                "Åtgärda betalningsspärren eller tvisten innan åtagandet förbereds."),
            PaymentBatchReasonCodes.ObligationSettled => Text(
                "The obligation is already settled.",
                "Betalningsåtagandet är redan reglerat."),
            PaymentBatchReasonCodes.ObligationIneligible => Text(
                "Open the obligation to review its approval, export, and settlement status.",
                "Öppna betalningsåtagandet för att granska status för godkännande, export och avveckling."),
            PaymentBatchReasonCodes.CashAvailabilityUnknown => Text(
                "Current cash evidence is missing for one or more batch currencies.",
                "Aktuellt likviditetsunderlag saknas för en eller flera valutor i batchen."),
            PaymentBatchReasonCodes.InsufficientCash or PaymentExecutionReasonCodes.InsufficientCash => Text(
                "Available cash does not cover the payments in one or more currencies.",
                "Tillgängliga medel täcker inte betalningarna i en eller flera valutor."),
            PaymentBatchReasonCodes.InvalidExecutionDate => Text(
                "Review the payment date, bank cut-off time, and non-banking days.",
                "Granska betalningsdatum, bankens bryttid och bankfria dagar."),
            PaymentBatchReasonCodes.UnsupportedRail or PaymentBatchReasonCodes.UnsupportedCurrency => Text(
                "Check the payment rail and currency for the selected obligation.",
                "Kontrollera betalningssätt och valuta för det valda åtagandet."),
            PaymentBatchReasonCodes.ValidationRequired => Text(
                "Validate the current batch before requesting internal approval.",
                "Validera den aktuella batchen innan du begär internt godkännande."),
            PaymentBatchReasonCodes.ApprovalPending or PaymentBatchStatuses.AwaitingApproval => Text(
                "The payment batch is awaiting its internal approval.",
                "Betalningsbatchen väntar på internt godkännande."),
            PaymentBatchReasonCodes.ApprovalStale or PaymentExecutionReasonCodes.ApprovalStale or
                PaymentBatchReasonCodes.SourceChanged or PaymentAgentReasonCodes.ReviewChanged or
                PaymentBatchReasonCodes.VersionConflict or PaymentExecutionReasonCodes.VersionConflict => Text(
                "Payment evidence changed. Review the current record before requesting this action again.",
                "Betalningsunderlaget har ändrats. Granska den aktuella posten innan du begär åtgärden igen."),
            PaymentAgentReasonCodes.BankRowNotBooked => Text(
                "Select a booked bank transaction from a retained source.",
                "Välj en bokförd banktransaktion från ett sparat underlag."),
            PaymentAgentReasonCodes.BankRowAlreadyMatched => Text(
                "This bank transaction is already matched. Review its reconciliation before continuing.",
                "Banktransaktionen är redan matchad. Granska avstämningen innan du fortsätter."),
            PaymentAgentReasonCodes.ExactBankReferenceRequired => Text(
                "Review the bank reference. The booked row must uniquely identify the completed payment.",
                "Granska bankreferensen. Den bokförda raden måste entydigt identifiera den genomförda betalningen."),
            PaymentExecutionReasonCodes.SettlementEvidenceMissing => Text(
                "Wait for the provider’s confirmation and select the booked bank transaction.",
                "Invänta leverantörens bekräftelse och välj den bokförda banktransaktionen."),
            PaymentExecutionReasonCodes.SettlementMismatch => Text(
                "The booked row’s amount, currency, direction, or debit account differs from the completed payment.",
                "Den bokförda radens belopp, valuta, riktning eller debiteringskonto avviker från betalningen."),
            PaymentExecutionReasonCodes.StatusReconciliationRequired or PaymentExecutionReasonCodes.SubmissionAmbiguous or
                PaymentExecutionStatuses.ReconciliationRequired => Text(
                "Check the outcome with the bank before creating or releasing another payment.",
                "Kontrollera utfallet med banken innan du skapar eller skickar en ny betalning."),
            PaymentBatchStatuses.Draft => Text("The batch is being prepared for review.", "Batchen förbereds för granskning."),
            PaymentBatchStatuses.Validated => Text("The batch passed validation and can be submitted for review.",
                "Batchen har validerats och kan skickas för granskning."),
            PaymentBatchStatuses.Approved => Text("The internal review is complete. An authorized person can initiate the bank step.",
                "Den interna granskningen är slutförd. En behörig person kan starta banksteget."),
            PaymentExecutionStatuses.Queued or PaymentExecutionStatuses.Submitting => Text(
                "The approved payment is being submitted to the bank.", "Den godkända betalningen skickas till banken."),
            PaymentExecutionStatuses.AwaitingAuthorization => Text(
                "An authorized person needs to complete bank authorization.", "En behörig person behöver slutföra bankgodkännandet."),
            PaymentExecutionStatuses.ProviderAccepted or PaymentExecutionStatuses.Processing => Text(
                "The bank received the payment and is still processing it.", "Banken har tagit emot betalningen och behandlar den."),
            PaymentExecutionStatuses.ProviderCompleted => Text(
                "The bank confirmed completion. Match the booked transaction to finish settlement.",
                "Banken har bekräftat betalningen. Matcha den bokförda transaktionen för att slutföra avstämningen."),
            PaymentExecutionStatuses.Settled => Text(
                "The payment is reconciled with booked bank evidence.", "Betalningen är avstämd mot bokfört bankunderlag."),
            PaymentExecutionStatuses.Rejected => Text(
                "The payment was rejected. Open the batch for the recorded reason.",
                "Betalningen avvisades. Öppna batchen för att se den registrerade orsaken."),
            PaymentExecutionStatuses.Cancelled => Text("The payment was cancelled.", "Betalningen avbröts."),
            _ => Text("Open the payment batch to review its current evidence.", "Öppna betalningsbatchen för att granska det aktuella underlaget.")
        };
    }
}
