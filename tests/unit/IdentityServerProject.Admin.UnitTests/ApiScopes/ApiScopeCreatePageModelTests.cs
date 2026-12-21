using IdentityServerProject.Pages.Admin.ApiScopes;
using IdentityServerProject.Services.ApiScopes;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.ApiScopes;

public class ApiScopeCreatePageModelTests
{
    [Fact]
    public async Task OnPostAsync_BlankScopeName_RecordsErrorUnderInputNameKey()
    {
        var service = new Mock<IApiScopeEditorService>(MockBehavior.Strict);
        var model = new CreateModel(service.Object)
        {
            Input = new CreateInputModel { Name = "   " }
        };

        IActionResult result = await model.OnPostAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.False(model.ModelState.ContainsKey("Name"));
        Assert.Equal("Scope name is required", model.ModelState["Input.Name"]!.Errors.Single().ErrorMessage);
        service.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task OnPostAsync_DuplicateScopeName_RecordsErrorUnderInputNameKey()
    {
        var service = new Mock<IApiScopeEditorService>();
        service.Setup(s => s.CreateAsync(It.IsAny<CreateApiScopeCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.ConflictResult("Input.Name", "Scope 'orders.read' already exists."));

        var model = new CreateModel(service.Object)
        {
            Input = new CreateInputModel { Name = "orders.read" }
        };

        IActionResult result = await model.OnPostAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.False(model.ModelState.ContainsKey("Name"));
        Assert.Equal("Scope 'orders.read' already exists.",
            model.ModelState["Input.Name"]!.Errors.Single().ErrorMessage);
    }
}
