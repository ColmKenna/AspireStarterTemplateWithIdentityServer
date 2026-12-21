using IdentityServerProject.Pages.Admin.IdentityResources;
using IdentityServerProject.Services.IdentityResources;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.IdentityResources;

public class IdentityResourceCreatePageModelTests
{
    [Fact]
    public async Task OnPostAsync_DuplicateResourceName_RecordsErrorUnderInputNameKey()
    {
        var service = new Mock<IIdentityResourceEditorService>();
        service.Setup(s => s.CreateAsync(It.IsAny<CreateIdentityResourceCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.ConflictResult("Input.Name", "Identity resource 'profile' already exists."));

        var model = new CreateModel(service.Object)
        {
            Input = new CreateInputModel { Name = "profile" }
        };

        IActionResult result = await model.OnPostAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.False(model.ModelState.ContainsKey("Name"));
        Assert.Equal("Identity resource 'profile' already exists.",
            model.ModelState["Input.Name"]!.Errors.Single().ErrorMessage);
    }
}
