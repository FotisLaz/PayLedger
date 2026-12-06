using System.Diagnostics;
using System.Net;

using Bunit;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

using PayLedger.Web.Api;
using PayLedger.Web.Client.Api;
using PayLedger.Web.Components.Pages;
using PayLedger.Web.Telemetry;
using PayLedger.Web.Tests.Support;
using PayLedger.Web.Transfers;

namespace PayLedger.Web.Tests.Components;

public class NewTransferTests : DashboardContext
{
    private static readonly Account Source = new(Guid.NewGuid(), "Alice EUR", "EUR", 100_000, 0, DateTimeOffset.UtcNow);
    private static readonly Guid Destination = Guid.NewGuid();

    private readonly Queue<Func<Task<HttpResponseMessage>>> _transferAnswers = new();
    private long _sourceBalance = Source.Balance;

    public NewTransferTests()
    {
        Api.Respond = request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/accounts" => Task.FromResult(StubApi.Json(
                HttpStatusCode.OK, new { items = new[] { Source with { Balance = _sourceBalance } }, nextCursor = (string?)null })),
            "/api/v1/transfers" => _transferAnswers.Dequeue()(),
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)),
        };
    }

    private IReadOnlyList<SentRequest> Transfers => [.. Api.Sent.Where(r => r.PathAndQuery == "/api/v1/transfers")];

    [Fact]
    public void Amount_without_two_decimals_shows_an_error_and_sends_nothing()
    {
        var form = RenderForm();

        Fill(form, Destination.ToString(), "25");
        Button(form, "Send").Click();

        Assert.Contains("Enter the amount with 2 decimals, e.g. 25.00.", form.Markup);
        Assert.Empty(Transfers);
    }

    [Fact]
    public void Destination_that_is_not_an_account_id_shows_an_error_and_sends_nothing()
    {
        var form = RenderForm();

        Fill(form, "bob", "25.00");
        Button(form, "Send").Click();

        Assert.Contains("Enter the account id to send to", form.Markup);
        Assert.Empty(Transfers);
    }

    [Fact]
    public void Send_button_is_disabled_while_the_transfer_is_in_flight()
    {
        var answer = new TaskCompletionSource<HttpResponseMessage>();
        _transferAnswers.Enqueue(() => answer.Task);
        var form = RenderForm();

        Fill(form, Destination.ToString(), "25.00");
        Button(form, "Send").Click();

        form.WaitForAssertion(() => Assert.True(Button(form, "Sending…").HasAttribute("disabled")));
        Assert.True(Button(form, "New transfer").HasAttribute("disabled"));

        answer.SetResult(Created());
        form.WaitForAssertion(() => Assert.Contains("Transfer sent.", form.Markup));
        Assert.False(Button(form, "Send").HasAttribute("disabled"));
        Assert.Single(Transfers);
    }

    [Fact]
    public void Retry_after_no_answer_sends_the_same_idempotency_key()
    {
        _transferAnswers.Enqueue(() => throw new HttpRequestException("connection reset"));
        _transferAnswers.Enqueue(() => Task.FromResult(Created(replayed: true)));
        var form = RenderForm();

        Fill(form, Destination.ToString(), "25.00");
        Button(form, "Send").Click();
        form.WaitForAssertion(() => Assert.Contains("The PayLedger API isn't answering.", form.Markup));
        Assert.Contains("We don't know whether the transfer went through.", form.Markup);

        Button(form, "Send").Click();
        form.WaitForAssertion(() => Assert.Contains("Already sent.", form.Markup));

        Assert.Equal(2, Transfers.Count);
        Assert.Equal(Transfers[0].IdempotencyKey, Transfers[1].IdempotencyKey);
    }

    [Fact]
    public void Changing_the_amount_sends_a_new_idempotency_key()
    {
        _transferAnswers.Enqueue(() => Task.FromResult(StubApi.Problem(HttpStatusCode.ServiceUnavailable, "Service unavailable")));
        _transferAnswers.Enqueue(() => Task.FromResult(Created()));
        var form = RenderForm();

        Fill(form, Destination.ToString(), "25.00");
        Button(form, "Send").Click();
        form.WaitForAssertion(() => Assert.Contains("Service unavailable", form.Markup));

        TextInput(form, "Amount").Change("26.00");
        Button(form, "Send").Click();
        form.WaitForAssertion(() => Assert.Contains("Transfer sent.", form.Markup));

        Assert.NotEqual(Transfers[0].IdempotencyKey, Transfers[1].IdempotencyKey);
    }

    [Fact]
    public void Sending_the_same_values_after_a_201_was_shown_is_a_new_transfer()
    {
        _transferAnswers.Enqueue(() => Task.FromResult(Created()));
        _transferAnswers.Enqueue(() => Task.FromResult(Created()));
        var form = RenderForm();

        Fill(form, Destination.ToString(), "25.00");
        Button(form, "Send").Click();
        form.WaitForAssertion(() => Assert.Contains("Transfer sent.", form.Markup));
        Button(form, "Send").Click();
        form.WaitForAssertion(() => Assert.Equal(2, Transfers.Count));

        Assert.NotEqual(Transfers[0].IdempotencyKey, Transfers[1].IdempotencyKey);
    }

    [Fact]
    public async Task Answer_that_arrives_while_the_circuit_is_down_keeps_the_key_for_the_same_values()
    {
        _transferAnswers.Enqueue(() => Task.FromResult(Created()));
        _transferAnswers.Enqueue(() => Task.FromResult(Created(replayed: true)));
        var form = RenderForm();

        Fill(form, Destination.ToString(), "25.00");
        await Services.GetRequiredService<CircuitConnection>().OnConnectionDownAsync(null!, Xunit.TestContext.Current.CancellationToken);
        Button(form, "Send").Click();
        form.WaitForAssertion(() => Assert.Contains("Transfer sent.", form.Markup));
        await Services.GetRequiredService<CircuitConnection>().OnConnectionUpAsync(null!, Xunit.TestContext.Current.CancellationToken);
        Button(form, "Send").Click();

        form.WaitForAssertion(() => Assert.Contains("Already sent.", form.Markup));
        Assert.Equal(Transfers[0].IdempotencyKey, Transfers[1].IdempotencyKey);
    }

    [Fact]
    public void Source_balance_is_reloaded_after_a_transfer_is_sent()
    {
        _transferAnswers.Enqueue(() =>
        {
            _sourceBalance -= 2500;
            return Task.FromResult(Created());
        });
        var form = RenderForm();
        Assert.Contains("1,000.00 EUR", form.Markup);

        Fill(form, Destination.ToString(), "25.00");
        Button(form, "Send").Click();

        form.WaitForAssertion(() => Assert.Contains("975.00 EUR", form.Markup));
        Assert.DoesNotContain("1,000.00 EUR", form.Markup);
    }

    [Fact]
    public void Created_transfer_shows_the_receipt_and_its_idempotency_key()
    {
        _transferAnswers.Enqueue(() => Task.FromResult(Created()));
        var form = RenderForm();

        Fill(form, Destination.ToString(), "25.00");
        Button(form, "Send").Click();

        form.WaitForAssertion(() => Assert.Contains("Transfer sent.", form.Markup));
        Assert.Contains($"25.00 EUR to <code>{Destination}</code>", form.Markup);
        Assert.Contains($"Idempotency-Key: <code>{Transfers[0].IdempotencyKey}</code>", form.Markup);
    }

    [Fact]
    public void Replayed_transfer_says_no_money_moved_again()
    {
        _transferAnswers.Enqueue(() => Task.FromResult(Created(replayed: true)));
        var form = RenderForm();

        Fill(form, Destination.ToString(), "25.00");
        Button(form, "Send").Click();

        form.WaitForAssertion(() => Assert.Contains("Already sent.", form.Markup));
        Assert.Contains("no money moved again", form.Markup);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "A request with this Idempotency-Key is still in progress.", null, "Press Send again in a moment.")]
    [InlineData(HttpStatusCode.UnprocessableEntity, "The source account has insufficient funds.", null, "Change the details to try again.")]
    [InlineData(HttpStatusCode.UnprocessableEntity, "The transfer currency doesn't match the accounts.", "Expected EUR but got USD.", "Change the details")]
    public void Problem_answer_shows_title_detail_and_trace_id(HttpStatusCode status, string title, string? detail, string hint)
    {
        _transferAnswers.Enqueue(() => Task.FromResult(StubApi.Problem(status, title, detail, traceId: "0af7651916cd43dd8448eb211c80319c")));
        var form = RenderForm();

        Fill(form, Destination.ToString(), "25.00");
        Button(form, "Send").Click();

        form.WaitForAssertion(() => Assert.Contains(title, form.Markup));
        Assert.Contains(hint, form.Markup);
        Assert.Contains("Trace id: <code>0af7651916cd43dd8448eb211c80319c</code>", form.Markup);
        if (detail is not null)
        {
            Assert.Contains(detail, form.Markup);
        }
    }

    [Fact]
    public void Rate_limited_transfer_says_when_to_try_again_and_keeps_the_key()
    {
        _transferAnswers.Enqueue(() => Task.FromResult(StubApi.Json(
            HttpStatusCode.TooManyRequests, new { status = 429, title = "Too many requests. Try again later." }, retryAfterSeconds: 7)));
        _transferAnswers.Enqueue(() => Task.FromResult(Created()));
        var form = RenderForm();

        Fill(form, Destination.ToString(), "25.00");
        Button(form, "Send").Click();
        form.WaitForAssertion(() => Assert.Contains("Try again in 7 seconds.", form.Markup));
        Button(form, "Send").Click();
        form.WaitForAssertion(() => Assert.Equal(2, Transfers.Count));

        Assert.Equal(Transfers[0].IdempotencyKey, Transfers[1].IdempotencyKey);
    }

    [Fact]
    public void Unauthorized_answer_sends_the_user_to_login()
    {
        _transferAnswers.Enqueue(() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        var form = RenderForm();

        Fill(form, Destination.ToString(), "25.00");
        Button(form, "Send").Click();

        form.WaitForAssertion(() => Assert.Contains("/login?expired=true&returnUrl=", CurrentUri));
    }

    [Fact]
    public void Transfer_call_runs_inside_the_transfer_submit_span()
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == WebTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        _transferAnswers.Enqueue(() => Task.FromResult(Created()));
        var form = RenderForm();

        Fill(form, Destination.ToString(), "25.00");
        Button(form, "Send").Click();

        form.WaitForAssertion(() => Assert.Single(Transfers));
        Assert.Equal("transfer submit", Transfers[0].Activity);
    }

    [Fact]
    public void Token_never_appears_in_the_rendered_markup()
    {
        _transferAnswers.Enqueue(() => Task.FromResult(Created()));
        var form = RenderForm();

        Fill(form, Destination.ToString(), "25.00");
        Button(form, "Send").Click();

        form.WaitForAssertion(() => Assert.Contains("Transfer sent.", form.Markup));
        Assert.Equal($"Bearer {Token}", Transfers[0].Authorization);
        Assert.DoesNotContain(Token, form.Markup);
    }

    private IRenderedComponent<NewTransfer> RenderForm()
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo($"transfers/new?from={Source.Id}");
        var form = Render<NewTransfer>();
        form.WaitForAssertion(() => Assert.Contains("Alice EUR", form.Markup));
        return form;
    }

    private static void Fill(IRenderedComponent<NewTransfer> form, string destination, string amount)
    {
        TextInput(form, "To account id").Change(destination);
        TextInput(form, "Amount").Change(amount);
    }

    private static HttpResponseMessage Created(bool replayed = false) => StubApi.Json(
        HttpStatusCode.Created,
        new Transfer(Guid.NewGuid(), Source.Id, Destination, 2500, "EUR", DateTimeOffset.UtcNow),
        replayed);
}