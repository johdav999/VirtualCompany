using Bunit;
using VirtualCompany.Api.Tests;
using VirtualCompany.Web.Components.Agents;

namespace VirtualCompany.Web.Tests;

public sealed class SharedAgentChatReplyTests
{
    [Fact]
    public void Reply_uses_headings_paragraphs_and_semantic_lists()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        const string body = """
            ### Collection review
            Two **open invoices** are *overdue*.

            - Contact the customer.
            • Review account history.

            3\. Verify recorded payment.

            4. Review the [invoice](/finance/invoices/123).
            """;
        var card = context.RenderComponent<SharedAgentChatReply>(parameters => parameters
            .Add(reply => reply.Body, body));

        Assert.Equal("Collection review", card.Find("h3").TextContent.Trim());
        Assert.Equal("open invoices", card.Find("p strong").TextContent);
        Assert.Equal("overdue", card.Find("p em").TextContent);
        Assert.Equal(2, card.FindAll("ul li").Count);
        Assert.Equal(2, card.FindAll("ol li").Count);
        Assert.Equal("3", card.Find("ol li").GetAttribute("value"));
        Assert.Equal("/finance/invoices/123", card.Find("ol a").GetAttribute("href"));
        Assert.Single(card.FindAll("svg[aria-hidden='true']"));
    }

    [Fact]
    public void Reply_keeps_unsafe_markup_and_links_inert()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        const string body = """
            <script>message()</script>
            [blocked](javascript:message) [remote](//somewhere.test/) [slash](/\somewhere.test/)
            ![image](/image.png)

            ```html
            <img src="/image.png" onload="message()">
            ```
            """;
        var card = context.RenderComponent<SharedAgentChatReply>(parameters => parameters
            .Add(reply => reply.Body, body));

        Assert.Empty(card.FindAll("script, img, a"));
        Assert.Contains("<script>message()</script>", card.Find("p").TextContent);
        Assert.Contains("[blocked](javascript:message)", card.Find("p").TextContent);
        Assert.Contains("![image](/image.png)", card.Find("p").TextContent);
        Assert.Contains("<img", card.Find("pre code").TextContent);
    }

    [Fact]
    public void Streaming_reply_can_complete_an_inline_token_without_losing_text()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        var card = context.RenderComponent<SharedAgentChatReply>(parameters => parameters
            .Add(reply => reply.Body, "Review **payment"));

        Assert.Contains("Review **payment", card.Find("p").TextContent);
        Assert.Empty(card.FindAll("strong"));

        card.SetParametersAndRender(parameters => parameters
            .Add(reply => reply.Body, "Review **payment history** first."));

        Assert.Equal("payment history", card.Find("strong").TextContent);
        Assert.Contains("first.", card.Find("p").TextContent);
    }

    [Fact]
    public void Very_long_inline_content_remains_readable_as_text()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        var body = "**" + new string('x', 17_000) + "**";
        var card = context.RenderComponent<SharedAgentChatReply>(parameters => parameters
            .Add(reply => reply.Body, body));

        Assert.Equal(body, card.Find("p").TextContent.Trim());
        Assert.Empty(card.FindAll("strong"));
    }
}
