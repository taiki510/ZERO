using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 束の Patient の中身（識別情報）の受入試験。PR #436（#417 順1）の臨床安全のレビューの推奨1・2を、順2の受入テストとして qa が足した。
/// 順2では、束の Patient の応答を、台帳の登録の本人の確かめ（生年月日）と抽出の判定に使う（fhir-read-batch.md 8.3）。
/// 推奨1：氏名・カナ・生年月日・性別がすべて違う2人の一方を訂正で版2にし、同じ束で Patient?identifier= と Patient/&lt;id&gt; を読むと、
///       それぞれが本人の今の版の4項目と meta.versionId を返す（lessons「受入テスト」(8)）。
/// 推奨2：同じ医療機関で同じ患者番号の行が2つ読めてしまったとき（分離・一意の守りが破れたとき）、番号の検索が黙ってどちらか一方を返さない
///       （0件か、束全体の失敗か、両方を返して連携元の側で Ambiguous にするかのどれか。どちらか1人を本人として返すことだけを拒む）。
/// 架空のデータだけ（「架空　太郎」「試験　花子」、医療機関「架空第一クリニック」）。
/// </summary>
[Trait("Issue", "417")]
[Trait("Status", "Pending")]
public sealed class Issue417BatchPatientIdentityAcceptanceTests : Issue417BatchTestBase
{
    private static JsonObject Hanako() => new()
    {
        ["name"] = "試験　花子",
        ["nameKana"] = "シケン　ハナコ",
        ["birthDate"] = "1991-07-15",
        ["sex"] = "female",
        ["postalCode"] = "1000002",
        ["address"] = "架空県別市4-5-6",
        ["phone"] = "000-1111-2222",
        ["duplicateDecision"] = null,
    };

    private static void AssertIdentity(JsonNode patient, string id, string number, string name, string kana, string birth, string gender, string label)
    {
        Assert.True((string?)patient["id"] == id, $"{label}：別の患者の Patient（{patient["id"]}）");
        Assert.Equal(number, IdentifierValue(patient, PatientNumberSystem));
        var names = patient["name"]!.AsArray();
        Assert.True((string?)names[0]!["text"] == name, $"{label}：氏名が今の版でない");
        Assert.True((string?)names[1]!["text"] == kana, $"{label}：カナが今の版でない");
        Assert.True((string?)patient["birthDate"] == birth, $"{label}：生年月日が今の版でない");
        Assert.True((string?)patient["gender"] == gender, $"{label}：性別が今の版でない");
    }

    [Fact]
    [Trait("Req", "AC8")]
    [Trait("Req", "T-BA1")]
    public async Task AC8_batch_patient_entries_return_each_patients_own_current_version_when_four_items_differ_and_one_was_corrected()
    {
        var s = await SetUpReceptionAsync();
        var a = await RegisterOkAsync(s.Clerk, Person(1)); // 架空　太郎・カクウ　タロウ・1980-04-02・male
        var b = await RegisterOkAsync(s.Clerk, Hanako());  // 4項目すべてが a と違う
        var v1 = (string?)(await BatchAsync(s.Clerk, PatientEntry(b.Id))).Entries.Single().Resource!["meta"]!["versionId"];
        Assert.False(string.IsNullOrEmpty(v1));

        var opened = await OpenAsync(s.Clerk, b.Id);
        var corrected = await CorrectAsync(s.Clerk, b.Id, opened, name: "試験　春子", nameKana: "シケン　ハルコ", birthDate: "1991-07-16", sex: "male", reason: "架空の訂正");
        Assert.True(corrected.IsSuccessStatusCode, $"訂正が {(int)corrected.StatusCode}");

        var batch = await BatchAsync(s.Clerk, PatientByNumberEntry(a.Number), PatientByNumberEntry(b.Number), PatientEntry(a.Id), PatientEntry(b.Id), PatientByNumberEntry(b.Number));
        Assert.Equal(200, batch.Status);
        var e = batch.Entries;
        Assert.Equal(5, e.Count);
        Assert.All(e, x => Assert.Equal(200, x.Status));

        var aByNumber = Assert.Single(e[0].Resources);
        var bByNumber = Assert.Single(e[1].Resources);
        var aById = e[2].Resource!;
        var bById = e[3].Resource!;
        AssertIdentity(aByNumber, a.Id, a.Number, "架空　太郎", "カクウ　タロウ", "1980-04-02", "male", "a の番号の検索");
        AssertIdentity(aById, a.Id, a.Number, "架空　太郎", "カクウ　タロウ", "1980-04-02", "male", "Patient/a");
        AssertIdentity(bByNumber, b.Id, b.Number, "試験　春子", "シケン　ハルコ", "1991-07-16", "male", "b の番号の検索");
        AssertIdentity(bById, b.Id, b.Number, "試験　春子", "シケン　ハルコ", "1991-07-16", "male", "Patient/b");
        AssertIdentity(Assert.Single(e[4].Resources), b.Id, b.Number, "試験　春子", "シケン　ハルコ", "1991-07-16", "male", "b の番号の検索（同じ束の2つ目）");

        // 版：b は訂正で版が進み、番号の検索と Patient/<id> で同じ今の版を返す。a は版1のまま。どれも1件の読みと同じ。
        var v2 = (string?)bById["meta"]!["versionId"];
        Assert.NotEqual(v1, v2);
        Assert.Equal(v2, (string?)bByNumber["meta"]!["versionId"]);
        Assert.Equal((string?)aById["meta"]!["versionId"], (string?)aByNumber["meta"]!["versionId"]);
        AssertSameAsSingle(e[1], await SingleAsync(s.Clerk, PatientByNumberEntry(b.Number)), "b の番号の検索");
        AssertSameAsSingle(e[3], await SingleAsync(s.Clerk, PatientEntry(b.Id)), "Patient/b");
        AssertSameAsSingle(e[0], await SingleAsync(s.Clerk, PatientByNumberEntry(a.Number)), "a の番号の検索");

        // 束の応答の生の本文に、b の訂正の前の氏名・カナ・生年月日が出ない
        Assert.DoesNotContain("試験　花子", batch.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("シケン　ハナコ", batch.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("1991-07-15", batch.Json, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "AC8")]
    public async Task AC8_when_two_rows_of_the_same_clinic_share_a_patient_number_the_number_search_does_not_silently_return_one_of_them()
    {
        var s = await SetUpReceptionAsync();
        var a = await RegisterOkAsync(s.Clerk, Person(1));
        var b = await RegisterOkAsync(s.Clerk, Hanako());

        // 医療機関の中の番号の一意の守りが破れた状態を、この試験の DB（試験ごとの使い捨て）にだけ作る
        await AdminExecAsync("DROP INDEX patients.ix_patient_tenant_id_patient_number");
        await AdminExecAsync("UPDATE patients.patient SET patient_number = (SELECT patient_number FROM patients.patient WHERE id = @a) WHERE id = @b",
            ("a", Guid.Parse(a.Id)), ("b", Guid.Parse(b.Id)));

        var batch = await BatchAsync(s.Clerk, PatientByNumberEntry(a.Number), PatientEntry(a.Id));
        var single = await SingleAsync(s.Clerk, PatientByNumberEntry(a.Number));

        if (batch.Status == 200)
        {
            var entry = batch.Entries[0];
            Assert.False(entry.Status == 200 && entry.Resources.Count == 1, $"束の番号の検索が、同じ番号の2人のうち1人だけを返した：{entry.Json}");
        }
        else
        {
            Assert.Equal(503, batch.Status); // 束全体を失敗にする扱いなら、entry ごとの結果は返さない
        }

        Assert.False(single.Status == 200 && single.Resources.Count == 1, $"1件の番号の検索が、同じ番号の2人のうち1人だけを返した：{single.Json}");
    }
}
