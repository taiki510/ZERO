using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 患者の背景の細工した書き出しの試験のうち、実装の PR（#609 の開発担当）が足したもの（受入テストではない。受入テストは <see cref="Issue609PatientBackgroundTamperTests"/>）。
/// 実装前の確かめの申し送り（PR #1104 の臨床安全）と、設計メモのレビューのセキュリティ R5（空白の文字だけの値）を受けた。
/// </summary>
[Trait("Issue", "609")]
[Trait("Req", "PB-5")]
public sealed class Issue609PatientBackgroundTamperImplementationTests : Issue609PatientBackgroundExportTestBase
{
    private const string Ledger = "patients.background_ledger_mismatch";
    private const string Invalid = "value.invalid";

    /// <summary>細工ごとに新しい取り込み先を使う。拒まれた取り込みは無効の医療機関を1行残すので（6.2節の4）、同じ取り込み先の2回目は、中身を見る前に tenant.already_exists で止まる。</summary>
    private async Task RunAsync(Func<Scene, Tamper[]> tampers)
    {
        var s = await SeedAsync();
        var folder = await ExportWithBackgroundAsync(s.C.Tenant);
        foreach (var tamper in tampers(s)) await AssertEachRefusedAsync(folder, s.C.Tenant.Id, [tamper]);
    }

    private static Tamper WithoutVersion(string name, Entry entry, params int[] versions) => new(name, Ledger, f =>
    {
        Remove(f, VersionFileOf(entry.Section), r => (string?)r["entryId"] == entry.Id && versions.Contains((int)r["version"]!));
        return AnyLine;
    });

    /// <summary>
    /// 30.4 の (D) の2・3の逆向き（版がないのに台帳の出来事がある）。薬一の取り消し（服用終了の後）だけを抜くと、有効な件の数は変わらず、読む口の食い違いの検査も通るので、
    /// 誤りとして取り消した薬が「服用終了」の薬として戻って見える。止められるのはこの照らしだけ。
    /// </summary>
    [Fact]
    [Trait("Hazard", "HZ-304")]
    [Trait("Hazard", "HZ-404")]
    public Task A_retraction_or_a_discontinuation_missing_only_from_the_versions_is_refused() => RunAsync(s =>
    [
        WithoutVersion("服用終了の後の取り消しの版だけ（有効な件の数は変わらない）", s.M1, 5),
        WithoutVersion("服用中の薬の取り消しの版だけ", s.M4, 2),
        WithoutVersion("薬のアレルギーの取り消しの版だけ", s.B, 2),
        WithoutVersion("既往歴の取り消しの版だけ", s.H2, 2),
        WithoutVersion("服用終了の版だけ", s.M2, 2),
        WithoutVersion("服用終了から後の版を全部", s.M1, 3, 4, 5),
        new("服用終了の出来事を、件数の移り方が同じ「有効な件の取り消し」に替える", Ledger, f =>
        {
            Edit(f, LedgerFile, LedgerOf(s.Ended, "entry_discontinued"), r => r["eventKind"] = "entry_retracted");
            return AnyLine;
        }),
    ]);

    /// <summary>画面の入口は、空白の文字だけの値（全角・半角以外の空白を含む）を「入力なし」にする。取り込みも同じにする（セキュリティ R5）。</summary>
    [Fact]
    public Task Text_made_only_of_other_space_characters_is_refused() => RunAsync(s =>
    [
        .. new[] { ("改行しない空白", "\u00A0"), ("全角の幅の空白", "\u2003\u2003"), ("行の区切り", "\u2028") }.SelectMany(space => new[]
        {
            Value(AllergyFile, VersionOf(s.A, 3), "cause", space),
            Value(AllergyFile, VersionOf(s.A, 3), "symptom", space),
            Value(HistoryFile, VersionOf(s.H1, 3), "conditionName", space),
            Value(OutsideFile, VersionOf(s.M3, 2), "drugName", space),
            Value(OutsideFile, VersionOf(s.M3, 2), "prescriberName", space),
            Value(AllergyFile, VersionOf(s.B, 2), "retractionReason", space),
        }),
    ]);

    private static Tamper Value(string file, Func<JsonObject, bool> of, string field, (string Name, string Text) value) =>
        new($"{field}：{value.Name}だけ", Invalid, f => Edit(f, file, of, r => r[field] = value.Text));

    /// <summary>知らない符号と、区分に合わない版の表。受入テストが符号を決めずに外した細工で、実装は value.invalid で拒む（30.4 の (E) の「符号」）。</summary>
    [Fact]
    [Trait("Hazard", "HZ-402")]
    public Task Unknown_codes_and_a_version_in_the_table_of_another_section_are_refused() => RunAsync(s =>
    [
        new("件の区分", Invalid, f => Edit(f, EntryFile, r => (string?)r["id"] == s.Lone.Id, r => r["section"] = "kakuu_unknown")),
        new("版の種類", Invalid, f => Edit(f, AllergyFile, VersionOf(s.A, 2), r => r["changeKind"] = "kakuu_unknown")),
        new("アレルギーの版に、その表にない種類（変わりない）", Invalid, f => Edit(f, AllergyFile, VersionOf(s.A, 2), r => r["changeKind"] = "reconfirmed")),
        new("版の状態", Invalid, f => Edit(f, OutsideFile, VersionOf(s.M3, 2), r => r["status"] = "kakuu_unknown")),
        new("台帳の出来事", Invalid, f => Edit(f, LedgerFile, LedgerOf(s.P2, Drug, 1), r => r["eventKind"] = "kakuu_unknown")),
        new("件・版・台帳の区分をそろえて、アレルギーから既往歴に", Invalid, f =>
        {
            EditWhole(f, s.Lone, (_, r) => r["section"] = History);
            return [.. RowsOf(f, AllergyFile).Select((r, i) => (Row: r, Line: i + 1)).Where(x => (string?)x.Row["entryId"] == s.Lone.Id).Select(x => (AllergyFile, x.Line))];
        }),
    ]);

    /// <summary>
    /// 「確かめないもの」（30.4）：最後の訂正の版だけを抜いた書き出しは止まらず、訂正前の内容が今の内容として入る。訂正は台帳に行を作らないので、照らす相手がない。
    /// 守れるのは書き出しの署名だけ（12節の4。M4・本番前）。知られた残りとしてここで固定し、黙って変わらないようにする（止められるようになったら、この試験と hazards.md を直す）。
    /// </summary>
    [Fact]
    [Trait("Hazard", "HZ-404")]
    public async Task The_guarantee_stops_there_an_export_that_lost_only_the_last_correction_comes_in_with_the_content_before_it()
    {
        var s = await SeedAsync();
        var folder = Clone(await ExportWithBackgroundAsync(s.C.Tenant));
        var before = (string)RowsOf(folder, AllergyFile).Single(VersionOf(s.A, 2))["cause"]!;
        Remove(folder, AllergyFile, VersionOf(s.A, 3));
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, folder);

        Assert.True(exit == 0, output);
        var doctor = await ReturnAsync(target, s.C.DoctorStaff);
        var body = await ReadOkAsync(await doctor.GetAsync($"{Api}/{s.P1}/allergies"), HttpStatusCode.OK);
        var drug = body["categories"]!.AsArray().Single(c => (string?)c!["category"] == "drug")!;
        Assert.Contains(drug["entries"]!.AsArray(), e => (string?)e!["cause"] == before);
    }
}
