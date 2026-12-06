using System.Text.Json;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.TenantIsolation;

/// <summary>
/// 医療機関Bの資源。モジュールごとの「Bのデータを作る」処理が返す（設計メモ 7.4節）。
/// </summary>
/// <param name="ResourceIds">Bの資源のID（名前は事例が決める。例："patientId"）。</param>
/// <param name="Marker">Bにしかない目印の文字列（例：カナ氏名「カクウビーイチロウ」）。応答に出てはいけない。</param>
public sealed record OtherTenantData(IReadOnlyDictionary<string, Guid> ResourceIds, string Marker);

/// <summary>
/// 1つのエンドポイントについて、医療機関Aの利用者がBのデータに届かないことを確かめる事例（設計メモ 7.4節）。
/// 後続のチケットは、エンドポイントを足すたびに、この実装を tests/Zero.Api.Tests/TenantIsolation/ に足す。
/// ApiIsolationHarnessTests はこの型を網羅の確かめ（エンドポイントの一覧との照合）にだけ使い、要求は送らない（#350）。
/// 事例を足しただけでは分離を確かめたことにならない。各モジュールの分離の試験が、実際に要求を送って確かめる。
/// </summary>
public interface ITenantIsolationCase
{
    /// <summary>例："GET"</summary>
    string Method { get; }

    /// <summary>エンドポイントの登録と同じ文字列。例："/api/patients/{patientId}"</summary>
    string RoutePattern { get; }

    /// <summary>Aの利用者のクライアントで、Bの資源のIDを使って送る要求の形の記録。今はどこからも呼ばれていない（網羅の確かめも呼ばない）。</summary>
    Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct);

    /// <summary>同じ要求を、どの医療機関にも存在しないIDで送る。一覧・検索のようにIDを取らないものは null を返す。</summary>
    Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct);
}

/// <summary>各モジュールの分離の試験が使う比較の部品（設計メモ 7.4節）。BodiesEqualIgnoringTraceId は各モジュールの試験が使っている。BodyHidesOtherTenant は今は ApiIsolationHarnessTests だけが使う。</summary>
internal static class ApiIsolationAssertions
{
    /// <summary>本文を JSON として読み、要求ごとの追跡ID（traceId）だけを除いて比べる。JSON でなければ文字列で比べる。</summary>
    public static bool BodiesEqualIgnoringTraceId(string left, string right)
    {
        if (!TryParse(left, out var l) || !TryParse(right, out var r)) return string.Equals(left, right, StringComparison.Ordinal);
        Strip(l);
        Strip(r);
        return JsonNode.DeepEquals(l, r);
    }

    private static bool TryParse(string text, out JsonNode? node)
    {
        try
        {
            node = JsonNode.Parse(text);
            return node is not null;
        }
        catch (JsonException)
        {
            node = null;
            return false;
        }
    }

    private static void Strip(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                o.Remove("traceId");
                foreach (var child in o.Select(kv => kv.Value).ToList()) Strip(child);
                break;
            case JsonArray a:
                foreach (var child in a) Strip(child);
                break;
        }
    }

    /// <summary>応答の本文に、Bの資源のIDとBの目印の文字列が現れない。</summary>
    public static bool BodyHidesOtherTenant(string body, OtherTenantData b) =>
        !body.Contains(b.Marker, StringComparison.Ordinal)
        && b.ResourceIds.Values.All(id => !body.Contains(id.ToString(), StringComparison.OrdinalIgnoreCase));
}
