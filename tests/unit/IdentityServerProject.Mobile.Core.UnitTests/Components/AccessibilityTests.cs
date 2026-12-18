using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using IdentityServerProject.Mobile.Core.Auth;
using IdentityServerProject.Mobile.Core.Components;
using IdentityServerProject.Mobile.Core.Components.Layout;
using IdentityServerProject.Mobile.Core.Components.Pages;
using IdentityServerProject.Mobile.Core.Sync;
using IdentityServerProject.Mobile.Core.UnitTests.Infrastructure;

namespace IdentityServerProject.Mobile.Core.UnitTests.Components;

public sealed class AccessibilityTests : ClientComponentContext
{
    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    // ---- EmptyState & Heading Hierarchy ----

    [Fact]
    public void EmptyState_DefaultsToHeadingLevel2_WithEmptyTitleClass()
    {
        IRenderedComponent<EmptyState> cut = Render<EmptyState>(p => p
            .Add(c => c.Title, "Nothing here"));

        IElement heading = cut.Find("h2.empty-title");
        Assert.Equal("Nothing here", heading.TextContent);
        Assert.Empty(cut.FindAll("h3"));
    }

    [Theory]
    [InlineData(1, "h1")]
    [InlineData(3, "h3")]
    [InlineData(6, "h6")]
    [InlineData(0, "h1")]
    [InlineData(-2, "h1")]
    [InlineData(9, "h6")]
    public void EmptyState_ClampsHeadingLevelBetween1And6(int requestedLevel, string expectedTag)
    {
        IRenderedComponent<EmptyState> cut = Render<EmptyState>(p => p
            .Add(c => c.Title, "State title")
            .Add(c => c.HeadingLevel, requestedLevel));

        IElement heading = cut.Find($"{expectedTag}.empty-title");
        Assert.Equal("State title", heading.TextContent);
    }

    [Fact]
    public void NotFound_RendersEmptyStateAsH1_ForFocusOnNavigate()
    {
        IRenderedComponent<NotFound> cut = Render<NotFound>();

        IElement h1 = cut.Find("h1.empty-title");
        Assert.Equal("That page doesn't exist", h1.TextContent);
    }

    [Fact]
    public void MainLayout_ErrorBoundaryFallback_RendersH1Heading()
    {
        RenderFragment throwingBody = builder =>
        {
            builder.OpenComponent<ThrowingChild>(0);
            builder.CloseComponent();
        };

        IRenderedComponent<MainLayout> cut = Render<MainLayout>(p => p
            .Add(c => c.Body, throwingBody));

        IElement h1 = cut.Find("h1.empty-title");
        Assert.Equal("Something went wrong", h1.TextContent);
    }

    [Fact]
    public async Task Notes_EmptyStates_RenderH2UnderH1()
    {
        IRenderedComponent<Notes> emptyPage = Render<Notes>();
        emptyPage.WaitForAssertion(() => Assert.Equal("No notes yet", emptyPage.Find("h2.empty-title").TextContent));
        Assert.Equal("Notes", emptyPage.Find("h1").TextContent);
        Assert.Empty(emptyPage.FindAll("h3"));

        await App.AddNoteAsync("Groceries");
        IRenderedComponent<Notes> searchPage = Render<Notes>();
        searchPage.WaitForAssertion(() => Assert.NotEmpty(searchPage.FindAll(".row")));
        searchPage.Find("input.search").Input("zzz");
        searchPage.WaitForAssertion(() => Assert.Equal("No matches", searchPage.Find("h2.empty-title").TextContent));
        Assert.Empty(searchPage.FindAll("h3"));
    }

    // ---- ConfirmButton Focus Management ----

    [Fact]
    public void ConfirmButton_OpeningFocusesKeepIt_AndCancelingRestoresFocusToTrigger()
    {
        IRenderedComponent<ConfirmButton> cut = Render<ConfirmButton>(p => p
            .Add(c => c.Label, "Delete note")
            .Add(c => c.Message, "Delete this note?"));

        cut.Find("button.btn-danger-outline").Click();

        IElement cancelButton = cut.Find("button.btn-ghost");
        Assert.Equal("Keep it", cancelButton.TextContent);
        JSInterop.VerifyInvoke("Blazor._internal.domWrapper.focus", 1);

        cancelButton.Click();

        IElement triggerButton = cut.Find("button.btn-danger-outline");
        Assert.Equal("Delete note", triggerButton.TextContent);
        JSInterop.VerifyInvoke("Blazor._internal.domWrapper.focus", 2);
    }

    [Fact]
    public void ConfirmButton_PressingEscape_CancelsAndRestoresFocusToTrigger()
    {
        IRenderedComponent<ConfirmButton> cut = Render<ConfirmButton>(p => p
            .Add(c => c.Label, "Sign out")
            .Add(c => c.Message, "Sign out of this phone?"));

        cut.Find("button.btn-danger-outline").Click();
        Assert.NotEmpty(cut.FindAll("button.btn-ghost"));

        cut.Find(".confirm").KeyDown(new KeyboardEventArgs { Key = "Escape" });

        Assert.Empty(cut.FindAll("button.btn-ghost"));
        Assert.NotEmpty(cut.FindAll("button.btn-danger-outline"));
        JSInterop.VerifyInvoke("Blazor._internal.domWrapper.focus", 2);
    }

    [Fact]
    public void ConfirmButton_Confirming_InvokesCallbackWithoutRefocusingTrigger()
    {
        bool confirmed = false;
        IRenderedComponent<ConfirmButton> cut = Render<ConfirmButton>(p => p
            .Add(c => c.Label, "Delete note")
            .Add(c => c.Message, "Delete this note?")
            .Add(c => c.Confirmed, EventCallback.Factory.Create(this, () => confirmed = true)));

        cut.Find("button.btn-danger-outline").Click();
        cut.Find("button.btn-danger").Click();

        Assert.True(confirmed);
        // Only the initial open focused "Keep it"; confirming does not refocus the trigger.
        JSInterop.VerifyInvoke("Blazor._internal.domWrapper.focus", 1);
    }

    // ---- Pending Sync Indicator & Decorative Glyphs ----

    [Fact]
    public async Task Notes_PendingIndicator_UsesVisibleTextAndAriaHiddenDot_WithNoRolelessAriaLabel()
    {
        await App.AddNoteAsync("Offline draft");
        IRenderedComponent<Notes> page = Render<Notes>();

        page.WaitForAssertion(() => Assert.Single(page.FindAll(".pending-badge")));
        IElement badge = page.Find(".pending-badge");
        Assert.Contains("Not synced", badge.TextContent);

        IElement dot = badge.QuerySelector(".pending-dot")!;
        Assert.NotNull(dot);
        Assert.Equal("true", dot.GetAttribute("aria-hidden"));
        Assert.Null(dot.GetAttribute("aria-label"));
        Assert.Null(dot.GetAttribute("title"));

        // Ensure no roleless <span> carries aria-label anywhere on Notes.
        IEnumerable<IElement> rolelessLabeledSpans = page.FindAll("span[aria-label]")
            .Where(s => !s.HasAttribute("role"));
        Assert.Empty(rolelessLabeledSpans);
    }

    [Fact]
    public async Task DecorativeGlyphs_AreHiddenFromAssistiveTechnology()
    {
        await SignInAsync();
        await App.AddNoteAsync("Sample");

        IRenderedComponent<Home> home = Render<Home>();
        home.WaitForAssertion(() => Assert.NotEmpty(home.FindAll(".quick-add a")));
        IElement homePlus = home.Find(".quick-add a span[aria-hidden='true']");
        Assert.Equal("＋", homePlus.TextContent);

        IRenderedComponent<Notes> notes = Render<Notes>();
        notes.WaitForAssertion(() => Assert.NotEmpty(notes.FindAll(".fab")));
        IElement fabPlus = notes.Find(".fab span[aria-hidden='true']");
        Assert.Equal("＋", fabPlus.TextContent);

        IRenderedComponent<NoteEdit> noteEdit = Render<NoteEdit>();
        IElement backChevron = noteEdit.Find("a.back span[aria-hidden='true']");
        Assert.Equal("‹", backChevron.TextContent);
    }

    // ---- NoteEdit Form Accessibility ----

    [Fact]
    public void NoteEdit_AssociatesLabelsWithExplicitIds_SetsAriaRequired_AndKeepsValidationMessageOutsideLabel()
    {
        IRenderedComponent<NoteEdit> page = Render<NoteEdit>();

        IElement titleLabel = page.Find("label[for='note-title']");
        IElement titleInput = page.Find("input#note-title");
        IElement bodyLabel = page.Find("label[for='note-body']");
        IElement bodyTextarea = page.Find("textarea#note-body");

        Assert.Equal("Title", titleLabel.TextContent.Trim());
        Assert.Equal("true", titleInput.GetAttribute("aria-required"));
        Assert.Null(titleInput.GetAttribute("aria-invalid"));
        Assert.Null(titleInput.GetAttribute("aria-describedby"));

        Assert.Equal("Note", bodyLabel.TextContent.Trim());
        Assert.Null(bodyTextarea.GetAttribute("aria-invalid"));
        Assert.Null(bodyTextarea.GetAttribute("aria-describedby"));

        // Validation message containers must be siblings outside <label>, never nested inside <label>.
        Assert.Null(titleLabel.QuerySelector("#note-title-error"));
        Assert.Null(bodyLabel.QuerySelector("#note-body-error"));
        Assert.NotNull(page.Find("#note-title-error"));
        Assert.NotNull(page.Find("#note-body-error"));
    }

    [Fact]
    public void NoteEdit_InvalidSubmit_SetsAriaInvalidAndAriaDescribedBy_AndClearsWhenValid()
    {
        IRenderedComponent<NoteEdit> page = Render<NoteEdit>();

        page.Find("form").Submit();

        page.WaitForAssertion(() =>
        {
            IElement titleInput = page.Find("input#note-title");
            Assert.Equal("true", titleInput.GetAttribute("aria-invalid"));
            Assert.Equal("note-title-error", titleInput.GetAttribute("aria-describedby"));

            IElement errorContainer = page.Find("#note-title-error");
            Assert.Contains("Enter a title.", errorContainer.TextContent);
            Assert.Null(page.Find("label[for='note-title']").QuerySelector(".validation-message"));
        });

        page.Find("input#note-title").Change("Valid title");

        page.WaitForAssertion(() =>
        {
            IElement titleInput = page.Find("input#note-title");
            Assert.Null(titleInput.GetAttribute("aria-invalid"));
            Assert.Null(titleInput.GetAttribute("aria-describedby"));
        });
    }

    // ---- PageTitle & HeadOutlet across routes ----

    [Theory]
    [InlineData("/", "Home")]
    [InlineData("/notes", "Notes")]
    [InlineData("/notes/new", "New note")]
    [InlineData("/settings", "Settings")]
    [InlineData("/not-found", "Not found")]
    public async Task AuthenticatedRoutes_PublishPageTitle_ToHeadOutlet(string path, string expectedTitle)
    {
        JSInterop.Setup<string>("Blazor._internal.PageTitle.getAndRemoveExistingTitle").SetResult("IdentityServerProject");
        await SignInAsync();
        Navigation.NavigateTo(path);

        IRenderedComponent<HeadOutlet> head = Render<HeadOutlet>();
        IRenderedComponent<Routes> app = Render<Routes>();

        app.WaitForAssertion(() => Assert.NotEmpty(app.FindAll("h1")));
        head.WaitForAssertion(() => Assert.Contains($"<title>{expectedTitle}</title>", head.Markup));
    }

    [Fact]
    public void SignInRoute_PublishesPageTitle_ToHeadOutlet()
    {
        JSInterop.Setup<string>("Blazor._internal.PageTitle.getAndRemoveExistingTitle").SetResult("IdentityServerProject");
        Navigation.NavigateTo("/signin");

        IRenderedComponent<HeadOutlet> head = Render<HeadOutlet>();
        IRenderedComponent<Routes> app = Render<Routes>();

        app.WaitForAssertion(() => Assert.NotEmpty(app.FindAll("h1")));
        head.WaitForAssertion(() => Assert.Contains("<title>Sign in</title>", head.Markup));
    }

    // ---- Host Shell & CSS Guards ----

    [Fact]
    public void MobileHostShell_AndStylesheet_MeetAccessibilityRequirements()
    {
        string repoRoot = LocateRepoRoot();

        string indexHtml = File.ReadAllText(Path.Combine(repoRoot, "src", "IdentityServerProject.Mobile", "wwwroot", "index.html"));
        Assert.Contains("width=device-width, initial-scale=1.0, viewport-fit=cover", indexHtml);
        Assert.DoesNotContain("maximum-scale=1.0", indexHtml);
        Assert.DoesNotContain("user-scalable=no", indexHtml);
        Assert.Contains("<div id=\"blazor-error-ui\" role=\"alert\">", indexHtml);

        string mainPageXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "IdentityServerProject.Mobile", "MainPage.xaml"));
        Assert.Contains("Selector=\"head::after\"", mainPageXaml);
        Assert.Contains("HeadOutlet", mainPageXaml);
        Assert.Contains("Microsoft.AspNetCore.Components.Web", mainPageXaml);

        string appCss = File.ReadAllText(Path.Combine(repoRoot, "src", "IdentityServerProject.Mobile.Core", "wwwroot", "css", "app.css"));
        Assert.Contains("animation: pulse 1s ease-in-out 5;", appCss);
        Assert.DoesNotContain("pulse 1s ease-in-out infinite", appCss);
        Assert.Contains("@media (prefers-reduced-motion: reduce)", appCss);
        Assert.Contains(".empty-title", appCss);
        Assert.DoesNotContain(".empty h3", appCss);
        Assert.Contains(".visually-hidden", appCss);
    }

    // ---- Live Regions: SyncNotice & Notes Search ----

    [Fact]
    public async Task SyncNotice_KeepsPoliteAndAssertiveLiveContainersMounted_AndRoutesStatesBySeverity()
    {
        await SignInAsync();
        IRenderedComponent<SyncNotice> cut = Render<SyncNotice>();

        IElement politeRegion = cut.Find("div[role='status'][aria-live='polite'][aria-atomic='true']");
        IElement assertiveRegion = cut.Find("div[role='alert'][aria-live='assertive'][aria-atomic='true']");
        Assert.Empty(politeRegion.TextContent.Trim());
        Assert.Empty(assertiveRegion.TextContent.Trim());

        // Info state (Offline) routes to polite status region
        await App.AddNoteAsync("Offline note");
        App.Network.IsOnline = false;
        await App.Coordinator.SyncNowAsync();

        cut.WaitForAssertion(() =>
        {
            IElement polite = cut.Find("div[role='status'][aria-live='polite'][aria-atomic='true']");
            IElement assertive = cut.Find("div[role='alert'][aria-live='assertive'][aria-atomic='true']");
            Assert.NotNull(polite.QuerySelector(".notice.notice-info"));
            Assert.Contains("You're offline", polite.TextContent);
            Assert.Empty(assertive.TextContent.Trim());
        });

        // Warn state (Failed) routes to assertive alert region
        App.Network.IsOnline = true;
        App.Api.OnPush = _ => throw new HttpRequestException("offline");
        await App.Coordinator.SyncNowAsync();

        cut.WaitForAssertion(() =>
        {
            IElement polite = cut.Find("div[role='status'][aria-live='polite'][aria-atomic='true']");
            IElement assertive = cut.Find("div[role='alert'][aria-live='assertive'][aria-atomic='true']");
            Assert.Empty(polite.TextContent.Trim());
            Assert.NotNull(assertive.QuerySelector(".notice.notice-warn"));
            Assert.Contains("safe on this device", assertive.TextContent);
        });

        // Warn state (AuthRequired) routes to assertive alert region with sign-in link
        App.Time.Advance(TimeSpan.FromHours(2));
        App.Oidc.OnRefresh = _ => Task.FromResult(AuthResult.Failed(AuthFailure.Rejected));
        await App.Session.GetAccessTokenAsync();
        await App.Coordinator.SyncNowAsync();

        cut.WaitForAssertion(() =>
        {
            IElement polite = cut.Find("div[role='status'][aria-live='polite'][aria-atomic='true']");
            IElement assertive = cut.Find("div[role='alert'][aria-live='assertive'][aria-atomic='true']");
            Assert.Empty(polite.TextContent.Trim());
            Assert.NotNull(assertive.QuerySelector(".notice.notice-warn a[href='settings']"));
            Assert.Contains("Your sign-in has expired", assertive.TextContent);
        });
    }

    [Fact]
    public async Task Notes_LiveSearch_AnnouncesDebouncedMatchCountsAndZeroMatches()
    {
        await App.AddNoteAsync("Harbour ferry", "Morning crossing");
        await App.AddNoteAsync("Harbour market", "Fresh fruit");
        await App.AddNoteAsync("Groceries", "Milk and bread");

        IRenderedComponent<Notes> page = Render<Notes>();
        page.WaitForAssertion(() => Assert.Equal(3, page.FindAll(".row").Count));

        IElement liveRegion = page.Find("div.visually-hidden[role='status'][aria-live='polite'][aria-atomic='true']");
        Assert.Equal(string.Empty, liveRegion.TextContent);

        // Multiple matches
        page.Find("input.search").Input("Harbour");
        page.WaitForAssertion(
            () => Assert.Equal("2 notes match “Harbour”.", page.Find("div.visually-hidden[role='status']").TextContent),
            TimeSpan.FromSeconds(2));

        // Single match
        page.Find("input.search").Input("Groceries");
        page.WaitForAssertion(
            () => Assert.Equal("1 note matches “Groceries”.", page.Find("div.visually-hidden[role='status']").TextContent),
            TimeSpan.FromSeconds(2));

        // Zero matches
        page.Find("input.search").Input("zzz");
        page.WaitForAssertion(
            () => Assert.Equal("No notes match “zzz”.", page.Find("div.visually-hidden[role='status']").TextContent),
            TimeSpan.FromSeconds(2));

        // Clearing search announces restored list count
        page.Find("input.search").Input(string.Empty);
        page.WaitForAssertion(
            () => Assert.Equal("Showing 3 notes.", page.Find("div.visually-hidden[role='status']").TextContent),
            TimeSpan.FromSeconds(2));
    }

    private static string LocateRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Sales.slnx")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root containing Sales.slnx.");
    }

    private sealed class ThrowingChild : ComponentBase
    {
        protected override void OnInitialized() => throw new InvalidOperationException("Boom");
    }
}
