using System.Text;
using System.Text.Json;
using VirtualCompany.Application.Agents;
using VirtualCompany.Infrastructure.Companies;

namespace VirtualCompany.Api.Tests;

public sealed class SharedAgentReasoningGatewayTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Stream_emits_only_top_level_answer_text_and_requires_provider_completion(bool completed)
    {
        static string Chunk(string content, string? finish_reason = null) =>
            $"data: {JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content }, finish_reason } } })}\n\n";

        const string first = """{"internal":{"answer":"private"},"answer":"Line 1\""";
        const string second = """nLine 2 \uD83D""";
        const string third = """\uDE80","state":"ready"}""";
        var frames = Chunk(first) + Chunk(second) + Chunk(third);
        if (completed)
            frames += Chunk("", "stop") + "data: [DONE]\n\n";

        using var response = new HttpResponseMessage
        {
            Content = new StringContent(frames, Encoding.UTF8, "text/event-stream")
        };
        var previews = new List<string>();
        var json = await SharedAgentReasoningGateway.ReadAnswerStreamAsync(response, "answer", (text, _) =>
        {
            previews.Add(text);
            return Task.CompletedTask;
        }, default);

        Assert.Equal(new[] { "Line 1", "Line 1\nLine 2 ", "Line 1\nLine 2 🚀" }, previews);
        if (completed)
        {
            using var final = JsonDocument.Parse(json!);
            Assert.Equal(previews[^1], final.RootElement.GetProperty("answer").GetString());
        }
        else
        {
            Assert.Null(json);
        }
    }

    [Fact]
    public void User_message_includes_required_result_version()
    {
        var request = new AgentReasoningRequest(
            Guid.NewGuid(),
            Guid.NewGuid(),
            AgentCapabilityIds.SalesLeadIntelligence,
            "1.0.0",
            "hybrid-email-classification-v1",
            "1.0.0",
            "Classify the inbound email.",
            [new AgentAiSource("email-1", "inbound_email", "Pricing request", "Please send pricing.")],
            ["recommend"],
            []);

        using var payload = JsonDocument.Parse(SharedAgentReasoningGateway.BuildUserMessage(request));

        Assert.Equal("1.0.0", payload.RootElement.GetProperty("requiredResultVersion").GetString());
    }

    [Fact]
    public void Preview_images_are_separate_low_detail_parts_in_the_provider_message()
    {
        var request = new AgentReasoningRequest(Guid.NewGuid(), Guid.NewGuid(), AgentCapabilityIds.MarketingContentAdvice,
            "1.0.0", "recording-cut", "1.0.0", "Review this recording.",
            [new AgentAiSource("frame-1", "recording_preview_frame", "Frame", "Sampled at 1400 ms")], [], [],
            PreviewImages: [new("frame-1", new byte[] { 0xff, 0xd8, 0xff, 0xd9 })], RetainStructuredSummary: false);

        using var payload = JsonDocument.Parse(JsonSerializer.Serialize(SharedAgentReasoningGateway.BuildUserContent(request)));
        var parts = payload.RootElement.EnumerateArray().ToArray();
        Assert.Equal(3, parts.Length);
        Assert.Contains("1400 ms", parts[0].GetProperty("text").GetString());
        Assert.Equal("Preview evidence ID: frame-1", parts[1].GetProperty("text").GetString());
        var image = parts[2].GetProperty("image_url");
        Assert.Equal("low", image.GetProperty("detail").GetString());
        Assert.Equal("data:image/jpeg;base64,/9j/2Q==", image.GetProperty("url").GetString());
    }
}
