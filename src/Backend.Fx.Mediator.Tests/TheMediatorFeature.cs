using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Backend.Fx.Exceptions;
using Backend.Fx.Execution;
using Backend.Fx.Execution.Features;
using Backend.Fx.Execution.SimpleInjector;
using Backend.Fx.Logging;
using Backend.Fx.Mediator.Feature;
using Backend.Fx.Mediator.Feature.Diagnostics;
using FakeItEasy;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Backend.Fx.Mediator.Tests;

public class TheMediatorFeature : IAsyncLifetime
{
    private readonly MyInitializedRequestSpy _initializedRequestSpy = new();
    private readonly MyTestRequestSpy _testRequestSpy = new();
    private readonly MyAuthorizedRequestSpy _authorizedRequestSpy = new();
    private readonly MyTestNotificationSpy _testNotificationSpy = new();
    private readonly IExceptionLogger _exceptionLogger = A.Fake<IExceptionLogger>();
    private readonly INotificationErrorHandler _errorHandler = A.Fake<INotificationErrorHandler>();
    private readonly BackendFxApplication _application;

    public TheMediatorFeature()
    {
        _application = new BackendFxApplication(
            new SimpleInjectorCompositionRoot(),
            _exceptionLogger
        );

        _application.CompositionRoot.Register(ServiceDescriptor.Singleton(_authorizedRequestSpy));
        _application.CompositionRoot.Register(ServiceDescriptor.Singleton(_testRequestSpy));
        _application.CompositionRoot.Register(ServiceDescriptor.Singleton(_testNotificationSpy));
        _application.CompositionRoot.Register(ServiceDescriptor.Singleton(_initializedRequestSpy));

        _application.EnableFeature(new TestAssemblyFeature());

        _application.EnableFeature(
            new MediatorFeature(opt =>
            {
                opt.DefaultRequestor = new GenericIdentity("TestUser");
                opt.ErrorHandler = _errorHandler;
                opt.AutoNotifyResponses = true;
            })
        );
    }

    public async ValueTask InitializeAsync() => await _application.BootAsync();

    [Fact]
    public async Task CallsTheSingleRequestHandler()
    {
        await _application.RequestAsync(
            new MyTestRequest(),
            cancellation: TestContext.Current.CancellationToken
        );

        A.CallTo(() =>
                _testRequestSpy.RequestHandler.HandleAsync(
                    A<MyTestRequest>._,
                    A<CancellationToken>._
                )
            )
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task CallsAllNotificationHandlers()
    {
        await _application.NotifyAsync(new MyTestNotification1());

        A.CallTo(() =>
                _testNotificationSpy.NotificationHandler.HandleAsync(
                    A<MyTestNotification1>._,
                    A<CancellationToken>._
                )
            )
            .MustHaveHappenedTwiceExactly();
    }

    [Fact]
    public async Task FailingRequestIsPropagated()
    {
        await Assert.ThrowsAsync<DivideByZeroException>(async () =>
            await _application.RequestAsync(
                new FailingRequest(),
                cancellation: TestContext.Current.CancellationToken
            )
        );
    }

    [Fact]
    public async Task FailingNotificationIsHandledAndKept()
    {
        await _application.NotifyAsync(new FailingNotification());

        A.CallTo(() =>
                _errorHandler.HandleError(
                    A<Type>._,
                    A<FailingNotification>._,
                    A<IIdentity>._,
                    A<DivideByZeroException>._
                )
            )
            .MustHaveHappenedOnceExactly();

        var failed = _application
            .CompositionRoot.ServiceProvider.GetRequiredService<IFailedNotifications>()
            .FirstOrDefault();
        failed.ShouldNotBeNull();
        failed.Exception.ShouldBeOfType<DivideByZeroException>();
    }

    [Fact]
    public async Task CallsIsAuthorizedOnAuthorizedHandler()
    {
        A.CallTo(() =>
                _authorizedRequestSpy.AuthorizedHandler1.IsAuthorizedAsync(
                    A<IIdentity>._,
                    A<CancellationToken>._
                )
            )
            .Returns(true);

        await _application.RequestAsync(
            new MyAuthorizedRequest1(),
            cancellation: TestContext.Current.CancellationToken
        );

        A.CallTo(() =>
                _authorizedRequestSpy.AuthorizedHandler1.IsAuthorizedAsync(
                    A<IIdentity>._,
                    A<CancellationToken>._
                )
            )
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task CallsIsAuthorizedOnAuthorizedHandlerWithRequest()
    {
        var request = new MyAuthorizedRequest2();

        A.CallTo(() =>
                _authorizedRequestSpy.AuthorizedHandler2.IsAuthorizedAsync(
                    A<IIdentity>._,
                    request,
                    A<CancellationToken>._
                )
            )
            .Returns(true);

        await _application.RequestAsync(
            request,
            cancellation: TestContext.Current.CancellationToken
        );

        A.CallTo(() =>
                _authorizedRequestSpy.AuthorizedHandler2.IsAuthorizedAsync(
                    A<IIdentity>._,
                    request,
                    A<CancellationToken>._
                )
            )
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task CallsInitializeOnInitializableHandler()
    {
        await _application.RequestAsync(
            new MyInitializedRequest(),
            cancellation: TestContext.Current.CancellationToken
        );

        A.CallTo(() =>
                _initializedRequestSpy.InitializableHandler.InitializeAsync(A<CancellationToken>._)
            )
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task CallsInheritedHandlers()
    {
        await _application.NotifyAsync(new MyTestNotification3());

        A.CallTo(() =>
                TheConcreteNotificationHandler3.Spy.HandleAsync(
                    A<MyTestNotification3>._,
                    A<CancellationToken>._
                )
            )
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task CallsAutoNotifyHandlers()
    {
        Fake.ClearRecordedCalls(MyTestResponseHandler.Spy);

        await _application.RequestAsync(
            new MyTestRequest(),
            cancellation: TestContext.Current.CancellationToken
        );

        A.CallTo(() =>
                MyTestResponseHandler.Spy.HandleAsync(A<TestResponse>._, A<CancellationToken>._)
            )
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task IsAuthorizedThrowsForbiddenException()
    {
        A.CallTo(() =>
                _authorizedRequestSpy.AuthorizedHandler1.IsAuthorizedAsync(
                    A<IIdentity>._,
                    A<CancellationToken>._
                )
            )
            .Returns(false);

        await Assert.ThrowsAsync<ForbiddenException>(async () =>
            await _application.RequestAsync(
                new MyAuthorizedRequest1(),
                cancellation: TestContext.Current.CancellationToken
            )
        );
    }

    [Fact]
    public async Task UsesTheDefaultRequestorWhenNoRequestorIsGiven()
    {
        var response = await _application.RequestAsync(
            new MyIdentityProbeRequest(),
            cancellation: TestContext.Current.CancellationToken
        );

        response.IdentityName.ShouldBe("TestUser");
    }

    [Fact]
    public async Task UsesTheGivenRequestor()
    {
        var response = await _application.RequestAsync(
            new MyIdentityProbeRequest(),
            new GenericIdentity("SomebodyElse"),
            TestContext.Current.CancellationToken
        );

        response.IdentityName.ShouldBe("SomebodyElse");
    }

    [Fact]
    public async Task CallsTheSingleArgRequestHandler()
    {
        var response = await _application.RequestAsync(
            new MySuccessRequest(),
            cancellation: TestContext.Current.CancellationToken
        );

        response.ShouldNotBeNull();
        MySuccessRequestHandler.WasCalled.ShouldBeTrue();
    }

    [Fact]
    public async Task CallsHandlersThatHandleMultipleNotificationTypes()
    {
        await _application.NotifyAsync(new MyTestNotification4());
        await _application.NotifyAsync(new MyTestNotification5());

        A.CallTo(() =>
                MyMultiNotificationHandler.Spy4.HandleAsync(
                    A<MyTestNotification4>._,
                    A<CancellationToken>._
                )
            )
            .MustHaveHappenedOnceExactly();

        A.CallTo(() =>
                MyMultiNotificationHandler.Spy5.HandleAsync(
                    A<MyTestNotification5>._,
                    A<CancellationToken>._
                )
            )
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task CallsHandlersThatHandleRequestsAndNotifications()
    {
        var request = new MyMixedRequest();

        var response = await _application.RequestAsync(
            request,
            cancellation: TestContext.Current.CancellationToken
        );

        response.ShouldNotBeNull();
        A.CallTo(() => MyMixedHandler.RequestSpy.HandleAsync(request, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task FailingErrorHandlerDoesNotPreventRecordingTheFailedNotification()
    {
        A.CallTo(() =>
                _errorHandler.HandleError(
                    A<Type>._,
                    A<FailingNotification>._,
                    A<IIdentity>._,
                    A<Exception>._
                )
            )
            .Throws<InvalidOperationException>();

        await _application.NotifyAsync(new FailingNotification());

        var failed = _application
            .CompositionRoot.ServiceProvider.GetRequiredService<IFailedNotifications>()
            .FirstOrDefault();
        failed.ShouldNotBeNull();
        failed.Exception.ShouldBeOfType<DivideByZeroException>();
    }

    [Fact]
    public async Task CallsHandlersMatchingTheRuntimeNotificationType()
    {
        object notification = new MyTestNotification1();

        await _application.NotifyAsync(notification);

        A.CallTo(() =>
                _testNotificationSpy.NotificationHandler.HandleAsync(
                    A<MyTestNotification1>._,
                    A<CancellationToken>._
                )
            )
            .MustHaveHappenedTwiceExactly();
    }

    [Fact]
    public async Task DoesNotSendOutboxedNotificationsOfACancelledOperation()
    {
        await Assert.ThrowsAsync<DivideByZeroException>(async () =>
            await _application.RequestAsync(
                new MyCancelledRequest(),
                cancellation: TestContext.Current.CancellationToken
            )
        );

        MyCancelledNotificationHandler.WasCalled.ShouldBeFalse();
    }

    [Fact]
    public void HasMetaData()
    {
        var handlers = _application.GetFeature<MediatorFeature>()!.MetaData;
        handlers.ShouldNotBeEmpty();
        handlers
            .Single(md => md.HandlerType == typeof(MyAuthorizedRequestHandler1))
            .IsApiGet()
            .ShouldBeTrue();
    }

    public async ValueTask DisposeAsync()
    {
        await _application.DisposeAsync();
    }

    public class TestAssemblyFeature : IFeature
    {
        public void Enable(IBackendFxApplication application) { }

        public IEnumerable<Assembly> Assemblies => [GetType().Assembly];
    }
}
