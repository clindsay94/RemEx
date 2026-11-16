using FluentAssertions;
using Microsoft.Extensions.Logging;
using Remex.Core.Logging;
using Remex.Desktop.Services;
using Xunit;

namespace Remex.Desktop.Tests.Services;

/// <summary>
/// Pins what actually happens to a notification once the router has chosen a channel (RemEx-5wc2).
/// </summary>
/// <remarks>
/// <see cref="NotificationRouterTests"/> pins the DECISION. These pin the consequences of that
/// decision meeting a surface that may not be there — which is the part that decides whether an
/// event reaches a human or quietly does not.
/// </remarks>
public class NotificationServiceTests
{
    private sealed class RecordingToastSink : IInAppNotificationSink
    {
        public List<(NotificationImportance Importance, string Title, string Message)> Shown { get; } = new();

        public void Show(NotificationImportance importance, string title, string message) =>
            Shown.Add((importance, title, message));
    }

    private sealed class RecordingBalloonSink(bool succeeds) : ITrayBalloonSink
    {
        public List<(NotificationImportance Importance, string Title, string Message)> Shown { get; } = new();

        public bool TryShow(NotificationImportance importance, string title, string message)
        {
            Shown.Add((importance, title, message));
            return succeeds;
        }
    }

    private static NotificationService WithBothSurfaces(
        out RecordingToastSink toasts, out RecordingBalloonSink balloons, bool balloonSucceeds = true)
    {
        toasts = new RecordingToastSink();
        balloons = new RecordingBalloonSink(balloonSucceeds);
        return new NotificationService { InApp = toasts, TrayBalloon = balloons };
    }

    [Fact]
    public void AVisibleWindowGetsTheToastAndNoBalloon()
    {
        var service = WithBothSurfaces(out var toasts, out var balloons);

        var delivery = service.Present(
            NotificationImportance.Outcome, "File received", "report.pdf arrived.", windowVisible: true);

        Assert.Equal(NotificationDelivery.InApp, delivery);
        Assert.Equal((NotificationImportance.Outcome, "File received", "report.pdf arrived."), Assert.Single(toasts.Shown));
        Assert.Empty(balloons.Shown);
    }

    [Fact]
    public void AHiddenWindowGetsTheBalloonAndNoToast()
    {
        // The case that matters most: close-to-tray is on by default, so this is where most events
        // land, and it is the one that used to produce nothing visible at all.
        var service = WithBothSurfaces(out var toasts, out var balloons);

        var delivery = service.Present(
            NotificationImportance.Outcome, "File received", "report.pdf arrived.", windowVisible: false);

        Assert.Equal(NotificationDelivery.TrayBalloon, delivery);
        Assert.Equal((NotificationImportance.Outcome, "File received", "report.pdf arrived."), Assert.Single(balloons.Shown));
        Assert.Empty(toasts.Shown);
    }

    /// <summary>
    /// RemEx-pp0rt.16: the routine countdown was announced as an Outcome, so with RemEx open it became
    /// an in-app toast and no balloon appeared. It is the one event that balloons whatever the window.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnImminentActionAlwaysBalloonsAndNeverAlsoToasts(bool windowVisible)
    {
        var service = WithBothSurfaces(out var toasts, out var balloons);

        var delivery = service.PresentImminent("Evening", "Shut down in 15 seconds.", windowVisible);

        Assert.Equal(NotificationDelivery.TrayBalloon, delivery);
        var shown = Assert.Single(balloons.Shown);
        Assert.Equal(("Evening", "Shut down in 15 seconds."), (shown.Title, shown.Message));
        Assert.Equal(NotificationImportance.Problem, shown.Importance); // lingers as long as the countdown
        Assert.Empty(toasts.Shown);
    }

    [Fact]
    public void AnImminentActionFallsBackToTheToastOnlyWhenTheWindowIsVisible()
    {
        var visible = WithBothSurfaces(out var visibleToasts, out _, balloonSucceeds: false);
        Assert.Equal(NotificationDelivery.InApp, visible.PresentImminent("Evening", "m", windowVisible: true));
        Assert.Single(visibleToasts.Shown);

        var hidden = WithBothSurfaces(out var hiddenToasts, out _, balloonSucceeds: false);
        Assert.Equal(NotificationDelivery.Failed, hidden.PresentImminent("Evening", "m", windowVisible: false));
        Assert.Empty(hiddenToasts.Shown);
    }

    [Fact]
    public void NotifyImminentGoesThroughTheDispatcher()
    {
        var balloons = new RecordingBalloonSink(succeeds: true);
        var queued = new List<Action>();
        var service = new NotificationService
        {
            TrayBalloon = balloons,
            WindowVisibleProbe = () => true,
            Dispatch = queued.Add,
        };

        service.NotifyImminent("Evening", "m");
        Assert.Empty(balloons.Shown);

        Assert.Single(queued).Invoke();
        Assert.Single(balloons.Shown);
    }

    [Fact]
    public void InformationalChatterTouchesNoSurfaceWhileHidden()
    {
        var service = WithBothSurfaces(out var toasts, out var balloons);

        var delivery = service.Present(
            NotificationImportance.Informational, "Syncing", "42%", windowVisible: false);

        Assert.Equal(NotificationDelivery.Suppressed, delivery);
        Assert.Empty(toasts.Shown);
        Assert.Empty(balloons.Shown);
    }

    [Fact]
    public void ARefusedBalloonIsReportedAsFailedRatherThanDelivered()
    {
        // A sink that could not draw must not be indistinguishable from one that did. This is the
        // difference between "the user was told" and "we tried", and only the service can see it.
        var service = WithBothSurfaces(out _, out var balloons, balloonSucceeds: false);

        var delivery = service.Present(
            NotificationImportance.Problem, "Transfer failed", "The link dropped.", windowVisible: false);

        Assert.Equal(NotificationDelivery.Failed, delivery);
        Assert.Single(balloons.Shown);
    }

    [Fact]
    public void AMissingSurfaceIsFailedRatherThanACrash()
    {
        // Both surfaces are installed by the UI, and both errors this feature announces can fire
        // before that has happened - app initialization is one of them.
        var service = new NotificationService();

        Assert.Equal(NotificationDelivery.Failed,
            service.Present(NotificationImportance.Problem, "Startup", "…", windowVisible: true));
        Assert.Equal(NotificationDelivery.Failed,
            service.Present(NotificationImportance.Problem, "Startup", "…", windowVisible: false));
    }

    [Fact]
    public void AVisibleWindowWithNoToastHostFallsBackToTheBalloon()
    {
        // The toast host is installed by the shell, and app initialization failing is wired to this
        // - so the one notification most worth showing is the one most likely to be raised before
        // there is anywhere to show it. Ballooning is not the double notification the router guards
        // against, because the toast it would be doubling does not exist.
        var balloons = new RecordingBalloonSink(succeeds: true);
        var service = new NotificationService { TrayBalloon = balloons };

        var delivery = service.Present(
            NotificationImportance.Problem, "Startup", "…", windowVisible: true);

        Assert.Equal(NotificationDelivery.TrayBalloon, delivery);
        Assert.Single(balloons.Shown);
    }

    [Fact]
    public void AThrowingSurfaceIsFailedRatherThanAnEscapedException()
    {
        // Notify runs its body on the dispatcher, where an escaping exception has nowhere to be
        // observed - and the one thing it could not do there is announce itself.
        var service = new NotificationService { InApp = new ThrowingToastSink() };

        Assert.Equal(NotificationDelivery.Failed,
            service.Present(NotificationImportance.Outcome, "Export", "…", windowVisible: true));
    }

    [Fact]
    public void AFailedDeliveryLeavesARecord()
    {
        // The whole reason Failed is survivable rather than silent: suppressing the ANNOUNCEMENT is
        // a UI decision, suppressing the RECORD is the RemEx-43ha defect. The sink is not cleared
        // first - this test class shares that static with every other one in the suite.
        const string Title = "A notification with nowhere to go";
        var service = new NotificationService();

        service.Present(NotificationImportance.Problem, Title, "…", windowVisible: false);

        InMemoryLogSink.GetEntries()
            .Should().Contain(entry => entry.Level == LogLevel.Warning && entry.Message.Contains(Title));
    }

    private sealed class ThrowingToastSink : IInAppNotificationSink
    {
        public void Show(NotificationImportance importance, string title, string message) =>
            throw new InvalidOperationException("the toast host is not ready");
    }

    [Fact]
    public void AnUnanswerableVisibilityProbeIsTreatedAsHidden()
    {
        // Close-to-tray defaults on, so "do not know" is far more likely hidden - and the two
        // mistakes are not symmetric. Guessing visible announces to an empty screen; guessing
        // hidden merely double-notifies someone who could also have seen it in the window.
        var toasts = new RecordingToastSink();
        var balloons = new RecordingBalloonSink(succeeds: true);
        var service = new NotificationService
        {
            InApp = toasts,
            TrayBalloon = balloons,
            WindowVisibleProbe = null,
            Dispatch = work => work(),
        };

        service.Notify(NotificationImportance.Outcome, "File received", "report.pdf arrived.");

        Assert.Single(balloons.Shown);
        Assert.Empty(toasts.Shown);
    }

    [Fact]
    public void NotifyAsksTheProbeEveryTimeRatherThanCachingIt()
    {
        // The window is shown and hidden constantly; a probe read once at install time would route
        // every later event by the state the app happened to be in at startup.
        var toasts = new RecordingToastSink();
        var balloons = new RecordingBalloonSink(succeeds: true);
        var visible = true;
        var service = new NotificationService
        {
            InApp = toasts,
            TrayBalloon = balloons,
            WindowVisibleProbe = () => visible,
            Dispatch = work => work(),
        };

        service.Notify(NotificationImportance.Outcome, "First", "…");
        visible = false;
        service.Notify(NotificationImportance.Outcome, "Second", "…");

        Assert.Equal("First", Assert.Single(toasts.Shown).Title);
        Assert.Equal("Second", Assert.Single(balloons.Shown).Title);
    }

    // Live link moments (RemEx-d1od5): a toast or balloon can carry buttons.

    private sealed class ActionToastSink : IInAppNotificationSink
    {
        public List<(string Title, string Message, IReadOnlyList<NotificationAction> Actions)> Shown { get; } = new();

        public void Show(NotificationImportance importance, string title, string message) =>
            Shown.Add((title, message, Array.Empty<NotificationAction>()));

        public void Show(NotificationImportance importance, string title, string message, IReadOnlyList<NotificationAction> actions) =>
            Shown.Add((title, message, actions));
    }

    private sealed class ActionBalloonSink : ITrayBalloonSink
    {
        public List<(string Title, string Message, IReadOnlyList<NotificationAction> Actions)> Shown { get; } = new();

        public bool TryShow(NotificationImportance importance, string title, string message)
        {
            Shown.Add((title, message, Array.Empty<NotificationAction>()));
            return true;
        }

        public bool TryShow(NotificationImportance importance, string title, string message, IReadOnlyList<NotificationAction> actions)
        {
            Shown.Add((title, message, actions));
            return true;
        }
    }

    private static NotificationAction[] LockAndRoutine(List<string> pressed) =>
    [
        new NotificationAction("Lock", () => pressed.Add("Lock")),
        new NotificationAction("Run a routine", () => pressed.Add("Routine")),
    ];

    [Fact]
    public void ActionsReachTheToast_AndPressingOneRunsIt()
    {
        var toasts = new ActionToastSink();
        var service = new NotificationService { InApp = toasts, TrayBalloon = new ActionBalloonSink() };
        var pressed = new List<string>();

        var delivery = service.Present(
            NotificationImportance.Outcome, "Pixel 9 left", "Lock this PC?", actions: LockAndRoutine(pressed), windowVisible: true);

        Assert.Equal(NotificationDelivery.InApp, delivery);
        var shown = Assert.Single(toasts.Shown);
        Assert.Equal(("Pixel 9 left", "Lock this PC?"), (shown.Title, shown.Message));
        shown.Actions.Select(a => a.Label).Should().Equal("Lock", "Run a routine");

        shown.Actions[0].Invoke();
        pressed.Should().Equal("Lock");
    }

    [Fact]
    public void ActionsReachTheBalloon_AndPressingOneRunsIt()
    {
        var balloons = new ActionBalloonSink();
        var service = new NotificationService { InApp = new ActionToastSink(), TrayBalloon = balloons };
        var pressed = new List<string>();

        var delivery = service.Present(
            NotificationImportance.Outcome, "Pixel 9 left", "Lock this PC?", actions: LockAndRoutine(pressed), windowVisible: false);

        Assert.Equal(NotificationDelivery.TrayBalloon, delivery);
        var shown = Assert.Single(balloons.Shown);
        Assert.Equal(("Pixel 9 left", "Lock this PC?"), (shown.Title, shown.Message));
        shown.Actions.Select(a => a.Label).Should().Equal("Lock", "Run a routine");

        shown.Actions[1].Invoke();
        pressed.Should().Equal("Routine");
    }

    [Fact]
    public void ASinkWithoutTheActionsOverload_StillGetsTheTitleAndMessage()
    {
        // The default-interface fallback is what keeps every existing sink and test double working.
        var service = WithBothSurfaces(out var toasts, out var balloons);
        var pressed = new List<string>();

        service.Present(NotificationImportance.Outcome, "Pixel 9 left", "Lock this PC?", actions: LockAndRoutine(pressed), windowVisible: true);
        service.Present(NotificationImportance.Outcome, "Pixel 9 is back", "Welcome back.", actions: LockAndRoutine(pressed), windowVisible: false);

        Assert.Equal((NotificationImportance.Outcome, "Pixel 9 left", "Lock this PC?"), Assert.Single(toasts.Shown));
        Assert.Equal((NotificationImportance.Outcome, "Pixel 9 is back", "Welcome back."), Assert.Single(balloons.Shown));
        pressed.Should().BeEmpty("delivering a notification never presses its buttons");
    }

    [Fact]
    public void ActionsDoNotChangeTheRouting()
    {
        var toasts = new ActionToastSink();
        var balloons = new ActionBalloonSink();
        var service = new NotificationService { InApp = toasts, TrayBalloon = balloons };

        var delivery = service.Present(
            NotificationImportance.Informational, "Syncing", "42%", actions: LockAndRoutine(new List<string>()), windowVisible: false);

        Assert.Equal(NotificationDelivery.Suppressed, delivery);
        Assert.Empty(toasts.Shown);
        Assert.Empty(balloons.Shown);
    }
}
