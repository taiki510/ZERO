namespace Zero.Contracts.FhirRead;

/// <summary>
/// 本体の FHIR R4 の読みの口（docs/specs/fhir-read-api.md 4.2節、ADR-0033）。読むだけで、書き込みの口は置かない。
/// 医療機関・操作した職員・クライアントは要求の値から受け取らない。医療機関と職員は呼んだ側の要求のスコープ（認証したセッション）から、
/// クライアントは DI の登録（同じプロセスでは内蔵のクライアント zero-care-support）から決まる。
/// 応答は HTTP と同じ意味の状態コードと FHIR R4 の JSON（リソース、searchset の Bundle、または OperationOutcome）。
/// </summary>
public interface IFhirReadPort
{
    Task<FhirReadResponse> ReadAsync(FhirReadRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// 読みの束（FHIR R4 の batch のうち、GET の entry だけ。docs/specs/fhir-read-batch.md 5.1節、ADR-0034）。
    /// <paramref name="entries"/> の i 番目の結果が、応答の Bundle（type = batch-response）の entry の i 番目に入る。entry ごとの状態コード・本文・監査は、
    /// 同じ要求を <see cref="ReadAsync"/> で1件ずつ読んだときと同じ。束そのものを処理できないとき（entry が 0個・上限を超える・時間切れなど）は、
    /// 束全体の状態コードと OperationOutcome を返し、entry ごとの結果は返さない（切り詰めない）。読むだけで、書き込みを含む束（transaction）は持たない。
    /// </summary>
    Task<FhirReadResponse> ReadBatchAsync(IReadOnlyList<FhirReadRequest> entries, CancellationToken cancellationToken);
}

/// <summary>
/// 読みの要求。<paramref name="ResourceType"/> は "Patient" など（機能の宣言は "metadata"）、<paramref name="Id"/> は1件の読みのときだけ。
/// 検索の引数の値は、FHIR の検索の逃がし（\, \| \$ \\）を済ませた文字列。URL の符号化はしない。
/// </summary>
public sealed record FhirReadRequest(string ResourceType, string? Id, IReadOnlyList<KeyValuePair<string, string>> Parameters);

/// <summary>HTTP と同じ意味の状態コードと、FHIR R4 の JSON。</summary>
public sealed record FhirReadResponse(int StatusCode, string Json);
