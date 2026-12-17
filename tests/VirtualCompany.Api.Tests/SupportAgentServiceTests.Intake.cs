using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Support;
using Xunit;

namespace VirtualCompany.Api.Tests;

public sealed partial class SupportAgentServiceTests
{
    [Fact]
    public async Task Long_email_is_preserved_and_attachment_metadata_is_deduplicated_on_replay()
    {
        await using var connection = await OpenConnectionAsync();
        var company = Guid.NewGuid();
        var user = Guid.NewGuid();
        await using var db = CreateContext(connection, company, user);
        await db.Database.EnsureCreatedAsync();
        db.Companies.Add(new Company(company, "Support"));
        db.Users.Add(new User(user, "operator@example.test", "Operator", "test", user.ToString("N")));
        var mailbox = new MailboxConnection(Guid.NewGuid(), company, user, MailboxProvider.Gmail, "help@example.test", purpose: MailboxPurpose.Support);
        db.MailboxConnections.Add(mailbox);
        await db.SaveChangesAsync();
        var audit = new CaptureAuditEventWriter();
        var reader = new EvidenceReader();
        var scanner = new EvidenceScanner();
        var archive = new SupportMailAttachmentArchive(db, reader, new EvidenceStorage(), scanner);
        var intake = new SupportMailboxIngestionService(db, new SupportCaseService(db, audit), new SupportTriageService(db, audit), archive);
        var body = "Here is the requested correspondence.\n" + new string('a', 25000);
        var input = new SupportMailboxMessageInput(mailbox.Id, null, "customer@example.test", null, "help@example.test",
            "Customer correspondence", body, "provider-1", "thread-1", DateTime.UtcNow, [new("file1", "invoice.pdf", 1024)]);
        var received = await intake.IngestMessageAsync(company, input, default);
        var duplicate = await intake.IngestMessageAsync(company, input, default);
        Assert.True(duplicate.Deduplicated);
        Assert.Equal(body, (await db.SupportMessages.SingleAsync()).Body);
        Assert.Equal(1000, (await db.SupportCases.SingleAsync()).Summary.Length);
        var evidence = new SupportIntakeEvidenceService(db, archive, audit);
        var detail = await evidence.CaseAsync(company, received.SupportCaseId, default);
        Assert.Equal("invoice.pdf", Assert.Single(detail!.Files).Name);
        Assert.Equal(1, reader.Downloads);
        Assert.Equal("%PDF-"u8.ToArray(), (await evidence.DownloadAsync(company, user, received.SupportCaseId, detail.Files[0].Id, default))!.Content);
        Assert.Equal(1, reader.Downloads);
        scanner.Blocked = true;
        var blocked = await Assert.ThrowsAsync<SupportEvidenceUnavailableException>(() => evidence.DownloadAsync(company, user, received.SupportCaseId, detail.Files[0].Id, default));
        Assert.Equal("blocked", blocked.Code);
        var other = Guid.NewGuid();
        Assert.Null(await evidence.CaseAsync(other, received.SupportCaseId, default));
        Assert.Null(await evidence.DownloadAsync(other, Guid.NewGuid(), received.SupportCaseId, detail.Files[0].Id, default));
    }

    [Fact]
    public async Task New_sender_referencing_customer_case_is_held_separately_and_review_is_company_scoped()
    {
        await using var connection = await OpenConnectionAsync();
        var company = Guid.NewGuid();
        var user = Guid.NewGuid();
        await using var db = CreateContext(connection, company, user);
        await db.Database.EnsureCreatedAsync();
        db.Companies.Add(new Company(company, "Support"));
        await db.SaveChangesAsync();
        var audit = new CaptureAuditEventWriter();
        var intake = new SupportMailboxIngestionService(db, new SupportCaseService(db, audit), new SupportTriageService(db, audit));
        var firstInput = new SupportMailboxMessageInput(null, null, "member@example.test", null, "support@example.test",
            "Request", "Please help with the invoice.", "first", "shared-thread", DateTime.UtcNow);
        var first = await intake.IngestMessageAsync(company, firstInput, default);
        var original = await db.SupportCases.SingleAsync();
        var unrelated = await intake.IngestMessageAsync(company, firstInput with { SenderEmail = "other@example.test",
            Subject = $"Re: {original.CaseNumber}", ProviderMessageId = "other", Body = "Could you send the account history?" }, default);
        Assert.NotEqual(first.SupportCaseId, unrelated.SupportCaseId);
        Assert.Single(await db.SupportMessages.Where(m => m.SupportCaseId == original.Id).ToListAsync());
        var caseService = new SupportCaseService(db, audit);
        var reportService = new SupportOperationalReportService(db, new SupportSlaPolicyService(db, audit));
        async Task AssertReviewState(bool expected)
        {
            var items = (await caseService.ListCasesAsync(company, new(), default)).Items;
            Assert.False(Assert.Single(items, x => x.Id == original.Id).RequiresSenderReview);
            Assert.Equal(expected, Assert.Single(items, x => x.Id == unrelated.SupportCaseId).RequiresSenderReview);
            var queue = await reportService.GetAsync(company, new("all"), default);
            Assert.False(Assert.Single(queue.Cases, x => x.Case.Id == original.Id).Case.RequiresSenderReview);
            Assert.Equal(expected, Assert.Single(queue.Cases, x => x.Case.Id == unrelated.SupportCaseId).Case.RequiresSenderReview);
            Assert.Equal(expected, (await caseService.GetCaseAsync(company, unrelated.SupportCaseId, default))!.RequiresSenderReview);
        }
        await AssertReviewState(true);
        var evidence = new SupportIntakeEvidenceService(db, new SupportMailAttachmentArchive(db, new EvidenceReader(), new EvidenceStorage(), new EvidenceScanner()), audit);
        Assert.Single((await evidence.QueueAsync(company, default)).SenderReviews);
        Assert.False(await evidence.ConfirmAsync(Guid.NewGuid(), user, unrelated.SupportCaseId, unrelated.SupportMessageId, default));
        Assert.True(await evidence.ConfirmAsync(company, user, unrelated.SupportCaseId, unrelated.SupportMessageId, default));
        await AssertReviewState(false);
        Assert.Empty((await evidence.QueueAsync(company, default)).SenderReviews);
        var known = await intake.IngestMessageAsync(company, firstInput with { SenderEmail = "MEMBER@example.test", ProviderMessageId = "followup" }, default);
        Assert.Equal(original.Id, known.SupportCaseId);
        Assert.Equal(2, await db.SupportCases.CountAsync());
    }

    [Fact]
    public async Task Backlog_advances_across_batches_even_after_oldest_message_fails()
    {
        await using var connection = await OpenConnectionAsync();
        var company = Guid.NewGuid();
        var user = Guid.NewGuid();
        await using var db = CreateContext(connection, company, user);
        await db.Database.EnsureCreatedAsync();
        db.Companies.Add(new Company(company, "Support"));
        db.Users.Add(new User(user, "operator@example.test", "Operator", "test", user.ToString("N")));
        var mailbox = new MailboxConnection(Guid.NewGuid(), company, user, MailboxProvider.Gmail, "help@example.test", purpose: MailboxPurpose.Support);
        db.MailboxConnections.Add(mailbox);
        var old = DateTime.UtcNow.AddDays(-6);
        var run = new EmailIngestionRun(Guid.NewGuid(), company, mailbox.Id, user, MailboxProvider.Gmail, old);
        db.EmailIngestionRuns.Add(run);
        for (int i = 0; i < 5; i++)
            db.EmailMessageSnapshots.Add(new EmailMessageSnapshot(Guid.NewGuid(), company, mailbox.Id, run.Id, $"item{i}",
                "sender@example.test", null, "Help", old.AddMinutes(i), "INBOX", null, null, "Hello", BillSourceType.EmailBodyOnly,
                EmailCandidateDecision.Candidate, [], "Support mailbox"));
        await db.SaveChangesAsync();
        var audit = new CaptureAuditEventWriter();
        var reader = new EvidenceReader { FailedItem = "item0" };
        var archive = new SupportMailAttachmentArchive(db, reader, new EvidenceStorage(), new EvidenceScanner());
        var intake = new SupportMailboxIngestionService(db, new SupportCaseService(db, audit), new SupportTriageService(db, audit), archive);
        var router = new SupportMailboxRoutingService(db, intake, reader: reader);
        for (int i = 0; i < 3; i++)
            await router.RouteUnlinkedInboundMessagesAsync(DateTime.UtcNow.AddMinutes(-5), 2, default);
        Assert.Equal(4, await db.SupportCases.CountAsync());
        var evidence = new SupportIntakeEvidenceService(db, archive, audit);
        var failure = Assert.Single((await evidence.QueueAsync(company, default)).Failures);
        Assert.False(await evidence.RetryAsync(Guid.NewGuid(), user, failure.Id, default));
        Assert.True(await evidence.RetryAsync(company, user, failure.Id, default));
        reader.FailedItem = null;
        await router.RouteUnlinkedInboundMessagesAsync(DateTime.UtcNow.AddMinutes(-5), 2, default);
        Assert.Empty((await evidence.QueueAsync(company, default)).Failures);
        Assert.Equal(5, await db.SupportMessages.CountAsync());

        var historical = await db.SupportMessages.SingleAsync(m => m.ProviderMessageId == "item1");
        var attachment = new EmailAttachmentSnapshot(Guid.NewGuid(), company, historical.EmailMessageSnapshotId!.Value,
            "legacy-provider-file", "original.pdf", "application/pdf", 5, "old-snapshot-hash", null, BillSourceType.PdfAttachment, null);
        db.EmailAttachmentSnapshots.Add(attachment);
        await db.SaveChangesAsync();
        Assert.Equal(attachment.Id, Assert.Single((await evidence.CaseAsync(company, historical.SupportCaseId, default))!.Files).Id);
        await router.RouteUnlinkedInboundMessagesAsync(DateTime.UtcNow.AddMinutes(-5), 2, default);
        var archived = Assert.Single((await evidence.CaseAsync(company, historical.SupportCaseId, default))!.Files);
        Assert.Equal("%PDF-"u8.ToArray(), (await evidence.DownloadAsync(company, user, historical.SupportCaseId, archived.Id, default))!.Content);
        Assert.Equal(5, await db.SupportMessages.CountAsync());
    }

    private sealed class EvidenceReader : ISupportMailboxEvidenceReader
    {
        public int Downloads { get; private set; }
        public string? FailedItem { get; set; }
        public Task<MailboxInboundMessage> MessageAsync(Guid company, Guid connection, string messageId, CancellationToken ct) =>
            messageId == FailedItem ? throw new IOException("Provider unavailable") : Task.FromResult(new MailboxInboundMessage(
                messageId, null, null, "Help", "Hello", null, new("sender@example.test", null), [], DateTime.UtcNow, new Dictionary<string, string>()));
        public Task<MailboxAttachmentContent?> AttachmentAsync(Guid company, Guid connection, MailboxAttachmentFetchRequest request, CancellationToken ct)
        {
            Downloads++;
            return Task.FromResult<MailboxAttachmentContent?>(new(request.AttachmentId, request.FileName, "application/pdf", "%PDF-"u8.ToArray()));
        }
    }
    private sealed class EvidenceStorage : ICompanyDocumentStorage
    {
        private readonly Dictionary<string, byte[]> files = [];
        public Task<Stream> OpenReadAsync(string key, CancellationToken ct) => Task.FromResult<Stream>(new MemoryStream(files[key]));
        public async Task<DocumentStorageWriteResult> WriteAsync(DocumentStorageWriteRequest request, CancellationToken ct)
        {
            using var bytes = new MemoryStream();
            await request.Content.CopyToAsync(bytes, ct);
            files[request.StorageKey] = bytes.ToArray();
            return new(request.StorageKey, null);
        }
        public Task DeleteAsync(string key, CancellationToken ct) { files.Remove(key); return Task.CompletedTask; }
    }
    private sealed class EvidenceScanner : ICompanyDocumentVirusScanner
    {
        public bool Blocked { get; set; }
        public Task<CompanyDocumentVirusScanResult> ScanAsync(CompanyDocumentVirusScanRequest request, CancellationToken ct) =>
            Task.FromResult(new CompanyDocumentVirusScanResult(Blocked ? CompanyDocumentVirusScanOutcome.Blocked : CompanyDocumentVirusScanOutcome.Clean, "fixture", "1", DateTime.UtcNow));
    }
}
