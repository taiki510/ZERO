namespace Zero.Api.Tests.TenantIsolation;

// 確定していない記録の一覧（#1599、docs/specs/unfinalized-records.md 6節）の分離の事例。ApiIsolationHarnessTests がエンドポイントの一覧と照らす。
// 分離そのものの確かめ（別の医療機関の下書きが、3つの口のどれにも出ない）は、Records/Issue1599AccessAcceptanceTests.cs の UL10 が行う。

/// <summary>要求に何も取らない読みの口（今の医療機関の下書きだけ）。</summary>
internal abstract class UnfinalizedRecordCase(string path) : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => path;

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync(path, ct); // 医療機関を入力に取らない

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class ListUnfinalizedRecordsCase() : UnfinalizedRecordCase("/api/unfinalized-records");

internal sealed class CountUnfinalizedRecordsCase() : UnfinalizedRecordCase("/api/unfinalized-records/count");

internal sealed class ListAllUnfinalizedRecordsCase() : UnfinalizedRecordCase("/api/admin/unfinalized-records");
