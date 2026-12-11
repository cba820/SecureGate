using System.Security.Claims;
using Ardalis.Specification;
using Gateway.Api.Observability;
using Gateway.Domain.Auditing;
using Gateway.Infrastructure.Database.Repositories;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Moq;

namespace Gateway.Tests.Observability;

public sealed class TransactionLoggingMiddlewareTests {
    private readonly Mock<IUnitOfWork> _uow = new();
    private readonly Mock<IRepositoryBase<GatewayTransactionLog>> _repo = new();
    private readonly List<GatewayTransactionLog> _persisted = new();

    public TransactionLoggingMiddlewareTests() {
        _repo
            .Setup(r => r.AddAsync(It.IsAny<GatewayTransactionLog>(), It.IsAny<CancellationToken>()))
            .Callback<GatewayTransactionLog, CancellationToken>((log, _) => _persisted.Add(log))
            .ReturnsAsync((GatewayTransactionLog log, CancellationToken _) => log);

        _uow.Setup(u => u.Repository<GatewayTransactionLog>()).Returns(_repo.Object);
        _uow.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
    }

    private TransactionLoggingMiddleware CreateSut(TransactionLoggingOptions? options = null)
        => new(_uow.Object, Options.Create(options ?? new TransactionLoggingOptions()));

    private static DefaultHttpContext CreateContext(string method = "GET", string path = "/orders/42", string? query = null) {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = method;
        ctx.Request.Path = path;
        if (query is not null)
            ctx.Request.QueryString = new QueryString(query);
        return ctx;
    }

    [Fact]
    public async Task InvokeAsync_WhenDisabled_CallsNextAndPersistsNothing() {
        var sut = CreateSut(new TransactionLoggingOptions { Enabled = false });
        var nextCalled = false;

        await sut.InvokeAsync(CreateContext(), _ => { nextCalled = true; return Task.CompletedTask; });

        nextCalled.Should().BeTrue();
        _persisted.Should().BeEmpty();
        _uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task InvokeAsync_PersistsRequestAndResponseData() {
        var sut = CreateSut();
        var ctx = CreateContext("POST", "/orders/42");
        ctx.Request.Headers.UserAgent = "unit-test";
        ctx.Request.ContentLength = 128;

        await sut.InvokeAsync(ctx, c => { c.Response.StatusCode = StatusCodes.Status201Created; return Task.CompletedTask; });

        var log = _persisted.Should().ContainSingle().Subject;
        log.HttpMethod.Should().Be("POST");
        log.InboundPath.Should().Be("/orders/42");
        log.StatusCode.Should().Be(201);
        log.UserAgent.Should().Be("unit-test");
        log.RequestBodySizeBytes.Should().Be(128);
        log.DurationMs.Should().BeGreaterThanOrEqualTo(0);
        log.ErrorCode.Should().BeNull();
        _uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task InvokeAsync_GeneratesRequestId_AndReturnsItInResponseHeader() {
        var sut = CreateSut();
        var ctx = CreateContext();

        await sut.InvokeAsync(ctx, _ => Task.CompletedTask);

        var log = _persisted.Single();
        log.RequestId.Should().NotBeNullOrWhiteSpace();
        log.CorrelationId.Should().Be(log.RequestId);
        ctx.Response.Headers["x-request-id"].ToString().Should().Be(log.RequestId);
    }

    [Fact]
    public async Task InvokeAsync_PrefersCorrelationIdHeader() {
        var sut = CreateSut();
        var ctx = CreateContext();
        ctx.Request.Headers["x-correlation-id"] = "corr-123";
        ctx.Request.Headers["x-request-id"] = "req-456";

        await sut.InvokeAsync(ctx, _ => Task.CompletedTask);

        var log = _persisted.Single();
        log.CorrelationId.Should().Be("corr-123");
        log.RequestId.Should().Be("req-456");
        log.InboundHeaders.Should().Contain("corr-123").And.Contain("req-456");
    }

    [Fact]
    public async Task InvokeAsync_MasksConfiguredQueryKeys() {
        var sut = CreateSut();
        var ctx = CreateContext(query: "?user=bob&password=s3cret");

        await sut.InvokeAsync(ctx, _ => Task.CompletedTask);

        var query = _persisted.Single().InboundQuery;
        query.Should().Contain("user=bob");
        query.Should().NotContain("s3cret");
        query.Should().Contain("password=***");
    }

    [Fact]
    public async Task InvokeAsync_CapturesAuthenticatedUser() {
        var sut = CreateSut();
        var ctx = CreateContext();
        var userId = Guid.NewGuid();
        ctx.User = new ClaimsPrincipal(new ClaimsIdentity(new[] {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(ClaimTypes.Name, "alice")
        }, authenticationType: "Test"));

        await sut.InvokeAsync(ctx, _ => Task.CompletedTask);

        var log = _persisted.Single();
        log.UserId.Should().Be(userId);
        log.Username.Should().Be("alice");
    }

    [Theory]
    [InlineData(502, "BAD_GATEWAY")]
    [InlineData(504, "GATEWAY_TIMEOUT")]
    [InlineData(503, "UPSTREAM_ERROR")]
    public async Task InvokeAsync_MapsServerErrorStatusToErrorCode(int status, string expectedCode) {
        var sut = CreateSut();

        await sut.InvokeAsync(CreateContext(), c => { c.Response.StatusCode = status; return Task.CompletedTask; });

        _persisted.Single().ErrorCode.Should().Be(expectedCode);
    }

    [Fact]
    public async Task InvokeAsync_WhenNextThrows_PersistsErrorAndRethrows() {
        var sut = CreateSut();

        var act = () => sut.InvokeAsync(CreateContext(), _ => throw new InvalidOperationException("boom"));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("boom");
        var log = _persisted.Single();
        log.StatusCode.Should().Be(500);
        log.ErrorCode.Should().Be(nameof(InvalidOperationException));
        log.ErrorMessage.Should().Be("boom");
    }

    [Fact]
    public async Task InvokeAsync_WhenPersistenceFails_DoesNotBreakTheRequest() {
        _uow.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("db down"));
        var sut = CreateSut();
        var ctx = CreateContext();

        var act = () => sut.InvokeAsync(ctx, c => { c.Response.StatusCode = 200; return Task.CompletedTask; });

        await act.Should().NotThrowAsync();
        ctx.Response.StatusCode.Should().Be(200);
    }
}
