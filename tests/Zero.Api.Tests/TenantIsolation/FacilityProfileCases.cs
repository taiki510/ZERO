using System.Net.Http.Json;

namespace Zero.Api.Tests.TenantIsolation;

// 医療機関の届け出た情報のエンドポイント（#910、docs/specs/prescription-slips.md 8.2）の分離の事例（設計メモ 7.4節）。ApiIsolationHarnessTests がエンドポイントの一覧と照らす。
// どちらの口も医療機関や版のIDを入力に取らず、いまの医療機関（Cookie の所属）の版だけを読み書きする（5.7）。
// 分離そのものの確かめ（Aの読みにBの版が出ない、Bに版がなければAに版があっても 404、Bの管理者がAの今の版の番号を名乗っても
// Bの版に対する 409 でAに版は足されない、アプリの役割の SQL でも行単位のセキュリティだけで分かれる）は、
// Access/Issue910FacilityProfileIsolationTests の PS29_* が実際に要求を送って確かめる。

internal sealed class ReadFacilityProfileCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/facility-profile";

    // いまの医療機関の今の版だけを返す。対象を指定する入力はない。
    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/facility-profile", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class RecordFacilityProfileVersionCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/facility-profile/versions";

    // 版の番号（expectedVersion）は、いまの医療機関の今の版と比べるだけで、医療機関ごとの資源のIDではない。いまの医療機関に版を足すだけ。
    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/facility-profile/versions", Body(), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;

    private static object Body() => new
    {
        requestId = Guid.NewGuid(), expectedVersion = 1, name = "架空乙内科クリニック", address = "架空県乙市架空町1-1", phone = (string?)null,
        prefectureCode = "27", institutionCode = "0000002",
    };
}
