using System.Data.Common;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Auth;
using Zero.Modules.Records;

namespace Zero.Api.Tests.Records;

/// <summary>
/// ひな形の作成の送り直しが同時に届く順番（#1072）。1つ目の要求を、requestId の確かめの後・次の確かめの直前で止め、
/// その間に2つ目を確定させてから進める。時間に頼らず同じ順番になる。
/// </summary>
[Trait("Issue", "1072")]
public sealed class Issue1072TemplateCreateRaceTests : RecordsTestBase
{
    private const string Own = "/api/record-templates";
    private const string NameCheck = "SELECT EXISTS";
    private const string CountCheck = "SELECT count(*)";

    private readonly PauseBeforeCommand _pause = new();

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.ConfigureTestServices(services => services.ConfigureDbContext<RecordsDbContext>(o => o.AddInterceptors(_pause)));
    }

    private static JsonObject Body(string name, Guid requestId, bool active = true) => new()
    {
        ["requestId"] = requestId.ToString(),
        ["target"] = "physician_soap",
        ["name"] = name,
        ["displayOrder"] = 1,
        ["active"] = active,
        ["items"] = new JsonArray(new JsonObject { ["section"] = "subjective", ["kind"] = "text", ["body"] = "架空の定型文" }),
    };

    /// <summary><paramref name="first"/> を <paramref name="pauseBefore"/> の確かめの直前で止め、<paramref name="second"/> を終わらせてから進める。</summary>
    private async Task<(HttpResponseMessage Paused, HttpResponseMessage Overtaking)> OvertakeAsync(
        Browser browser, string pauseBefore, JsonObject first, JsonObject second)
    {
        var (reached, release) = _pause.Arm(pauseBefore);
        var paused = browser.PostAsync(Own, first);
        await reached.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        HttpResponseMessage overtaking;
        try
        {
            overtaking = await browser.PostAsync(Own, second);
        }
        finally
        {
            release.SetResult();
        }

        return (await paused, overtaking);
    }

    private async Task<long> CountNamedAsync(string name) =>
        Convert.ToInt64(await ScalarAdminAsync("SELECT count(*) FROM records.record_template WHERE name = @n", ("n", name)), System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT06_a_resend_overtaken_before_the_name_check_is_200_with_the_same_id()
    {
        var s = await SetUpReceptionAsync();
        var body = Body("追い越しの型", Guid.NewGuid());

        var (paused, overtaking) = await OvertakeAsync(s.Physician, NameCheck, body, (JsonObject)body.DeepClone());

        Assert.Equal(HttpStatusCode.Created, overtaking.StatusCode);
        Assert.Equal(HttpStatusCode.OK, paused.StatusCode);
        Assert.Equal((string)(await JsonOf(overtaking))!["templateId"]!, (string)(await JsonOf(paused))!["templateId"]!);
        Assert.Equal(1, await CountNamedAsync("追い越しの型"));
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT06_a_resend_overtaken_before_the_limit_check_is_200_with_the_same_id()
    {
        var s = await SetUpReceptionAsync();
        for (var i = 1; i < RecordTemplateContent.MaxOwnTemplates; i++)
        {
            Assert.Equal(HttpStatusCode.Created, (await s.Physician.PostAsync(Own, Body($"上限の手前{i}", Guid.NewGuid(), active: false))).StatusCode);
        }

        // 使わないひな形は名前の確かめをしないので、次の確かめは数の上限。
        var body = Body("上限の最後", Guid.NewGuid(), active: false);
        var (paused, overtaking) = await OvertakeAsync(s.Physician, CountCheck, body, (JsonObject)body.DeepClone());

        Assert.Equal(HttpStatusCode.Created, overtaking.StatusCode);
        Assert.Equal(HttpStatusCode.OK, paused.StatusCode);
        Assert.Equal((string)(await JsonOf(overtaking))!["templateId"]!, (string)(await JsonOf(paused))!["templateId"]!);
        Assert.Equal(1, await CountNamedAsync("上限の最後"));
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT06_another_request_id_with_the_same_name_is_still_409_when_overtaken()
    {
        var s = await SetUpReceptionAsync();

        var (paused, overtaking) = await OvertakeAsync(s.Physician, NameCheck, Body("別の要求の型", Guid.NewGuid()), Body("別の要求の型", Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.Created, overtaking.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, paused.StatusCode);
        Assert.Equal("urn:zero:problem:record-template-name-in-use", (string)(await JsonOf(paused))!["type"]!);
        Assert.Equal(1, await CountNamedAsync("別の要求の型"));
    }

    /// <summary>仕掛けた後、文がその書き出しで始まる最初のコマンドを、放されるまで止める（1回だけ）。</summary>
    private sealed class PauseBeforeCommand : DbCommandInterceptor
    {
        private sealed record Gate(string Prefix, TaskCompletionSource Reached, TaskCompletionSource Release);

        private Gate? _gate;

        public (Task Reached, TaskCompletionSource Release) Arm(string prefix)
        {
            var gate = new Gate(prefix, new(TaskCreationOptions.RunContinuationsAsynchronously), new(TaskCreationOptions.RunContinuationsAsynchronously));
            _gate = gate;
            return (gate.Reached.Task, gate.Release);
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            var gate = _gate;
            if (gate is not null && command.CommandText.StartsWith(gate.Prefix, StringComparison.Ordinal)
                && command.CommandText.Contains("record_template", StringComparison.Ordinal)
                && Interlocked.CompareExchange(ref _gate, null, gate) == gate)
            {
                gate.Reached.SetResult();
                await gate.Release.Task.WaitAsync(cancellationToken);
            }

            return result;
        }
    }
}
