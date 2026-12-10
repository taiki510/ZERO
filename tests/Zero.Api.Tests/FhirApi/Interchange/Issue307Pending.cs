namespace Zero.Api.Tests.FhirApi.Interchange;

/// <summary>
/// #307 の受入試験のうち、2つ目の PR（往復変換と運用者の手順 --export-fhir。docs/specs/fhir-interchange.md 13節）の実装がないと通らないもの。
/// 1つ目の PR（正規URLと検証の土台）の時点では、型（IFhirInterchange*Reads・FhirInterchangeReader・FhirExport など）と --export-fhir がないので必ず落ちる。
/// CI はこの試験の部品を絞らずに流す（Status=Pending の印は CI で試験を外さない）ので、1つ目の PR を CI に通すために、これらにだけ Skip を付けた。
/// 2つ目の PR は、Skip とこの定数と Status=Pending を一緒に外す（残っていれば、試験が黙って弱くなっている。PR #524・1つ目の PR の本文）。
/// </summary>
internal static class Issue307Pending
{
    internal const string SecondPullRequest = "#307 の2つ目の PR（往復変換と --export-fhir。設計メモ 13節）の実装を待つ。2つ目の PR で Skip を外す";
}
