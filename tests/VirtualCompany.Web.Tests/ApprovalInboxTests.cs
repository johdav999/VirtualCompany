using Bunit;
using VirtualCompany.Api.Tests;
using VirtualCompany.Web.Components;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Tests;

public sealed class ApprovalInboxTests
{
    [Fact]
    public void Scrolls_only_when_the_selected_approval_is_in_the_filtered_list()
    {
        using var context = new TestContext().AddVirtualCompanyWebPresentationServices();
        var module = context.JSInterop.SetupModule("./js/approvalInbox.js");
        var approved = new ApprovalRequestViewModel { Id = Guid.NewGuid(), Status = "approved" };
        var pending = new ApprovalRequestViewModel { Id = Guid.NewGuid(), Status = "pending" };
        var rowId = $"approval-item-{approved.Id:D}";
        module.Setup<string>("scrollApprovalIntoView", call => Equals(call.Arguments[1], rowId))
            .SetResult("already-visible");

        var inbox = context.RenderComponent<ApprovalInbox>(parameters => parameters
            .Add(component => component.Approvals, Array.Empty<ApprovalRequestViewModel>())
            .Add(component => component.SelectedApproval, approved));

        Assert.Empty(inbox.FindAll(".approval-queue"));
        Assert.Empty(context.JSInterop.Invocations);

        inbox.SetParametersAndRender(parameters => parameters.Add(component => component.Approvals, new[] { pending }));
        Assert.Empty(inbox.FindAll($"#{rowId}"));
        Assert.Empty(context.JSInterop.Invocations);

        inbox.SetParametersAndRender(parameters => parameters.Add(component => component.Approvals, new[] { approved }));
        Assert.Equal("true", inbox.Find($"#{rowId}").GetAttribute("aria-pressed"));
        Assert.Single(module.Invocations["scrollApprovalIntoView"]);

        inbox.SetParametersAndRender(parameters => parameters.Add(component => component.Approvals, new[] { pending }));
        Assert.Single(module.Invocations["scrollApprovalIntoView"]);

        inbox.SetParametersAndRender(parameters => parameters.Add(component => component.Approvals, new[] { approved }));
        Assert.Equal(2, module.Invocations["scrollApprovalIntoView"].Count);
    }
}
