using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 問診の読みの口が、受付のない患者を開くときの共通の確かめ（IPatientAccessAudit.OpenAsync）を通ること（REQ-702 の1〜3、questionnaire-intake.md 6.9・8節。
/// PR #933 のセキュリティのレビュー M1）。実装者の確かめ。読みの口は5つ：受付ごとの読み・自動の読み直し・履歴・患者ごとの一覧・画像の中身。
/// (a) 理由を選ばせる設定で、今日でない受付の問診を理由なしに読むと 403 access-reason-required で、中身（自由記述・答えの文・画像のバイト列）を返さず、
///     patient.viewed_without_appointment の拒否が1件ずつ増える。理由の符号の誤りは 400。
/// (b) 同じ設定で、決まりにある理由を付ければ 200 で、patient.viewed_without_appointment の成功（理由つき）が1件ずつ残る。
/// (c) 既定の設定（理由を選ばせない）でも、今日でない受付の読みは patient.viewed_without_appointment、今日の受付の読みは patient.viewed で残る。
/// </summary>
[Trait("Issue", "546")]
public sealed class Issue546QuestionnaireAccessReasonTests : Issue546QuestionnaireTestBase
{
    private const string Secret = "架空の過去の秘密の申告";
    private const string SecretAnswer = "架空の過去の薬Q";
    private const string Reason = "result_followup";

    private sealed record Past(World W, string Q, string Image, byte[] Bytes);

    /// <summary>P1 の問診（画像1枚・入力）を作り、P1 の受付を30日前の受付にする（今日の受付のない患者。準備は管理用の接続）。</summary>
    private async Task<Past> PastQuestionnaireAsync()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (image, n) = await AttachOkAsync(w.Clerk, q, w.P1, 1);
        await EntryOkAsync(w.Clerk, q, w.P1, n, Secret, Answer(w.Item["allergies"], presence: "yes", text: SecretAnswer));
        var bytes = await StoredBytesAsync(image);
        Assert.Equal(1L, await CountAdminAsync(
            "WITH u AS (UPDATE reception.encounter SET service_date = service_date - 30 WHERE id = @e RETURNING 1) SELECT count(*) FROM u", ("e", Guid.Parse(w.P1.EncounterId))));
        return new Past(w, q, image, bytes);
    }

    private Task<long> CountAsync(TestTenant tenant, string patientId, string action, string outcome) =>
        CountAdminAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = @a AND outcome = @o AND patient_id = @p",
            ("t", tenant.Id), ("a", action), ("o", outcome), ("p", Guid.Parse(patientId)));

    private static string Query(string? reason, bool first) => reason is null ? "" : $"{(first ? "?" : "&")}accessReason={reason}";

    /// <summary>5つの読みの口の URL（理由は付けるときだけ）。自動の読み直しは人の口の応答の openToken を見出しで送る。</summary>
    private static Dictionary<string, Func<string?, Task<HttpResponseMessage>>> Routes(Past s, string openToken)
    {
        var p = s.W.P1;
        var b = s.W.Physician;
        return new()
        {
            ["受付ごとの読み"] = r => b.GetAsync($"{Enc}/{p.EncounterId}/questionnaire?patientId={p.PatientId}{Query(r, false)}"),
            ["自動の読み直し"] = r => b.SendWithHeaderAsync(HttpMethod.Get, $"{Enc}/{p.EncounterId}/questionnaire/refresh?patientId={p.PatientId}{Query(r, false)}", null,
                "X-Zero-Open-Token", openToken),
            ["履歴"] = r => b.GetAsync($"{QBase}/{s.Q}/history?patientId={p.PatientId}&encounterId={p.EncounterId}{Query(r, false)}"),
            ["患者ごとの一覧"] = r => b.GetAsync($"/api/patients/{p.PatientId}/questionnaires{Query(r, true)}"),
            ["画像の中身"] = r => b.GetAsync($"{QBase}/{s.Q}/images/{s.Image}/content?patientId={p.PatientId}&encounterId={p.EncounterId}{Query(r, false)}"),
        };
    }

    [Fact]
    [Trait("Req", "REQ-702-2")]
    [Trait("Req", "REQ-702-3")]
    [Trait("Req", "QI-18")]
    public async Task REQ702_with_the_reason_setting_every_questionnaire_read_of_a_past_encounter_is_403_without_content_and_200_with_a_reason()
    {
        var s = await PastQuestionnaireAsync();
        var w = s.W;
        await EnableAccessReasonRequiredAsync(w.Tenant);

        // 自動の読み直しの印は、理由つきの人の読みで受け取る（この読みも受付のない閲覧として1件残る）
        var opened = await w.Physician.GetAsync($"{Enc}/{w.P1.EncounterId}/questionnaire?patientId={w.P1.PatientId}&accessReason={Reason}");
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        var openToken = (string)(await JsonOf(opened))!["openToken"]!;
        var routes = Routes(s, openToken);

        foreach (var (name, send) in routes)
        {
            // (a) 理由なし：403 access-reason-required。中身を返さず、拒否が1件増え、成功の閲覧は増えない
            var denied = await CountAsync(w.Tenant, w.P1.PatientId, "patient.viewed_without_appointment", "denied");
            var succeeded = await CountAsync(w.Tenant, w.P1.PatientId, "patient.viewed_without_appointment", "succeeded");
            var viewedToday = await CountAsync(w.Tenant, w.P1.PatientId, "patient.viewed", "succeeded");
            var imageViewed = await AuditAsync(w.Tenant, "questionnaire.image_viewed");
            var noReason = await send(null);
            var bytes = await noReason.Content.ReadAsByteArrayAsync(Ct);
            var text = System.Text.Encoding.UTF8.GetString(bytes);
            Assert.True(noReason.StatusCode == HttpStatusCode.Forbidden, $"{name}：理由なしが {(int)noReason.StatusCode}");
            Assert.Equal(Urn("access-reason-required"), (string?)JsonNode.Parse(text)!["type"]);
            Assert.DoesNotContain(Secret, text, StringComparison.Ordinal);
            Assert.DoesNotContain(SecretAnswer, text, StringComparison.Ordinal);
            Assert.DoesNotContain(s.Image, text, StringComparison.OrdinalIgnoreCase);
            Assert.False(bytes.AsSpan().SequenceEqual(s.Bytes), $"{name}：画像のバイト列を返した");
            Assert.Equal(denied + 1, await CountAsync(w.Tenant, w.P1.PatientId, "patient.viewed_without_appointment", "denied"));
            Assert.Equal(succeeded, await CountAsync(w.Tenant, w.P1.PatientId, "patient.viewed_without_appointment", "succeeded"));
            Assert.Equal(viewedToday, await CountAsync(w.Tenant, w.P1.PatientId, "patient.viewed", "succeeded"));
            Assert.Equal(imageViewed, await AuditAsync(w.Tenant, "questionnaire.image_viewed"));

            // 理由の符号の誤り：400。中身を返さず、成功の閲覧は増えない
            var bad = await send("curiosity");
            var badText = await bad.Content.ReadAsStringAsync(Ct);
            Assert.True(bad.StatusCode == HttpStatusCode.BadRequest, $"{name}：誤った理由が {(int)bad.StatusCode}");
            Assert.DoesNotContain(Secret, badText, StringComparison.Ordinal);
            Assert.Equal(succeeded, await CountAsync(w.Tenant, w.P1.PatientId, "patient.viewed_without_appointment", "succeeded"));

            // (b) 理由つき：200。受付のない閲覧の成功が1件、理由つきで残る（受付のある閲覧 patient.viewed は増えない）
            var ok = await send(Reason);
            Assert.True(ok.StatusCode == HttpStatusCode.OK, $"{name}：理由つきが {(int)ok.StatusCode}");
            Assert.Equal(succeeded + 1, await CountAsync(w.Tenant, w.P1.PatientId, "patient.viewed_without_appointment", "succeeded"));
            Assert.Equal(viewedToday, await CountAsync(w.Tenant, w.P1.PatientId, "patient.viewed", "succeeded"));
            if (name == "画像の中身")
            {
                Assert.Equal(s.Bytes, await ok.Content.ReadAsByteArrayAsync(Ct));
                Assert.Equal(imageViewed + 1, await AuditAsync(w.Tenant, "questionnaire.image_viewed"));
            }
        }

        Assert.True(await CountAdminAsync(
            "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'patient.viewed_without_appointment' AND outcome = 'succeeded' AND access_reason = @r AND patient_id = @p",
            ("t", w.Tenant.Id), ("r", Reason), ("p", Guid.Parse(w.P1.PatientId))) >= routes.Count + 1, "理由が閲覧の記録に残っていない");
        foreach (var secret in new[] { Secret, SecretAnswer })
            Assert.False(await AuditRowsContainAsync(w.Tenant, secret), $"監査に {secret} が入っている");
    }

    [Fact]
    [Trait("Req", "REQ-702-3")]
    [Trait("Req", "QI-18")]
    public async Task REQ702_3_with_the_default_setting_a_past_encounter_read_is_viewed_without_appointment_and_a_today_read_is_patient_viewed()
    {
        var s = await PastQuestionnaireAsync();
        var w = s.W;
        var opened = await w.Physician.GetAsync($"{Enc}/{w.P1.EncounterId}/questionnaire?patientId={w.P1.PatientId}");
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode); // 既定の設定では理由なしで読める
        var routes = Routes(s, (string)(await JsonOf(opened))!["openToken"]!);
        foreach (var (name, send) in routes)
        {
            var without = await CountAsync(w.Tenant, w.P1.PatientId, "patient.viewed_without_appointment", "succeeded");
            var viewed = await CountAsync(w.Tenant, w.P1.PatientId, "patient.viewed", "succeeded");
            var r = await send(null);
            Assert.True(r.StatusCode == HttpStatusCode.OK, $"{name}：{(int)r.StatusCode}");
            Assert.True(without + 1 == await CountAsync(w.Tenant, w.P1.PatientId, "patient.viewed_without_appointment", "succeeded"), $"{name}：受付のない閲覧が残っていない");
            Assert.True(viewed == await CountAsync(w.Tenant, w.P1.PatientId, "patient.viewed", "succeeded"), $"{name}：今日でない受付の読みを受付のある閲覧にした");
        }

        // 今日の受付（P2）の読みは patient.viewed で、受付のない閲覧にならない
        var q2 = await CreateQOkAsync(w.Clerk, w.P2);
        await AttachOkAsync(w.Clerk, q2, w.P2, 1);
        var todayViewed = await CountAsync(w.Tenant, w.P2.PatientId, "patient.viewed", "succeeded");
        await ReadOkAsync(w.Physician, w.P2);
        Assert.Equal(HttpStatusCode.OK, (await PatientListAsync(w.Physician, w.P2.PatientId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await HistoryAsync(w.Physician, q2, w.P2.PatientId, w.P2.EncounterId)).StatusCode);
        Assert.Equal(todayViewed + 3, await CountAsync(w.Tenant, w.P2.PatientId, "patient.viewed", "succeeded"));
        Assert.Equal(0L, await CountAsync(w.Tenant, w.P2.PatientId, "patient.viewed_without_appointment", "succeeded"));
    }
}
