using IdentityServerProject.Admin.UnitTests.Infrastructure;
using IdentityServerProject.Pages.Admin.AuditLogs;
using IdentityServerProject.Services.AuditLogs;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.AuditLogs;

public class AuditLogsIndexPageModelTests
{
    private static Pagination DefaultPagination => Pagination.From(1, TestOptions.PageSize);

    [Fact]
    public async Task Should_PopulateAuditLogEntriesFromService_When_OnGet()
    {
        var mockService = new Mock<IAuditLogListService>();
        var expectedResult = new ListResult<AuditLogListItem>
        {
            Items = new List<AuditLogListItem>
            {
                new()
                {
                    Id = 1,
                    Timestamp = DateTime.UtcNow,
                    ActorName = "admin@example.com",
                    Category = AuditCategory.Client,
                    Action = AuditAction.From("ClientDeleted"),
                    TargetName = "client-123",
                    Outcome = AuditOutcome.Succeeded,
                    IsSuccess = true,
                    Details = "Deleted via Admin UI"
                }
            },
            TotalCount = 1,
            PageNumber = 1,
            PageSize = 10
        };

        mockService
            .Setup(s => s.GetAuditLogEntriesAsync(It.Is<AuditLogFilter>(filter => filter.ActorSubjectId == null),
                DefaultPagination, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedResult);

        var model = new IndexModel(mockService.Object, TestOptions.AdminConsole);

        await model.OnGetAsync(CancellationToken.None);

        Assert.Equal(expectedResult, model.AuditLogEntries);
    }

    [Fact]
    public async Task Should_PassStructuredFiltersAndPageNumberToService_When_OnGet()
    {
        var page2 = Pagination.From(2, TestOptions.PageSize);
        var expectedResult = new ListResult<AuditLogListItem>
        {
            Items = [],
            TotalCount = 0,
            PageNumber = 2,
            PageSize = 10
        };
        var mockService = new Mock<IAuditLogListService>();
        mockService
            .Setup(s => s.GetAuditLogEntriesAsync(It.Is<AuditLogFilter>(filter =>
                filter.ActorSubjectId == "admin-123" &&
                filter.TargetId == "client-123" &&
                filter.Category == AuditCategory.Client &&
                filter.Action == AuditAction.Update &&
                filter.Outcome == AuditOutcome.Succeeded &&
                filter.CorrelationId == "correlation-123"), page2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedResult).Verifiable(Times.Once);

        var model = new IndexModel(mockService.Object, TestOptions.AdminConsole)
        {
            Filter = new AuditLogFilter
            {
                ActorSubjectId = "admin-123",
                TargetId = "client-123",
                Category = AuditCategory.Client,
                Action = AuditAction.Update,
                Outcome = AuditOutcome.Succeeded,
                CorrelationId = "correlation-123"
            },
            PageNumber = 2
        };

        await model.OnGetAsync(CancellationToken.None);
        mockService.Verify();
        Assert.Same(expectedResult, model.AuditLogEntries);
    }

    [Fact]
    public async Task Should_NormalizeNonPositivePageNumberToOne_When_OnGet()
    {
        var mockService = new Mock<IAuditLogListService>();
        mockService
            .Setup(s => s.GetAuditLogEntriesAsync(It.IsAny<AuditLogFilter>(), DefaultPagination,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ListResult<AuditLogListItem>
            {
                Items = [],
                TotalCount = 0,
                PageNumber = 1,
                PageSize = 10
            });

        var model = new IndexModel(mockService.Object, TestOptions.AdminConsole)
        {
            PageNumber = 0
        };

        await model.OnGetAsync(CancellationToken.None);

        Assert.Equal(1, model.PageNumber);
        mockService.Verify(
            s => s.GetAuditLogEntriesAsync(It.IsAny<AuditLogFilter>(), DefaultPagination,
                It.IsAny<CancellationToken>()), Times.Once);
    }
}