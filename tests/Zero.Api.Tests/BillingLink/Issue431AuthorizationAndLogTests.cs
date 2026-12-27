using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;

using Microsoft.Extensions.DependencyInjection;

using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #431（BL-5）の受入試験：権限と照らし合わせ（設計メモ billing-link-m3.md 12.4〜12.6・12.9。M3B-25）、取消の権限の印（12.6。M3B-21 の後半）、
/// 起動の確かめと型（M3B-23）、ログ・監査に理由・メモ・相手の識別子を出さないこと（M3B-25）。HZ-106・HZ-123・HZ-111。
/// 削除・新しい世代・直した記録・レセコンの受付の取消は billing.operate。レセコンの受付の取消と、visit_cancellation の照会・送り直しは、加えて appointment.manage
/// （REQ-701 の今の表には「billing.operate を持ち appointment.manage を持たない職種」がないので、#429 と同じく職員の権限を読む口を差し替えて作る：
/// <see cref="Issue429Base.WithoutAppointmentManage"/>）。
/// 実装の PR（#431）で Status=Pending を外した。
/// </summary>
public sealed class Issue431AuthorizationAndLogTests : Issue431Base
{
    private int AdapterCalls => CallsOf("DeleteMedicalDataAsync") + CallsOf("SubmitMedicalDataAsync") + CallsOf("FindMedicalDataAsync")
        + CallsOf("CancelVisitAsync") + CallsOf("FindVisitAsync") + CallsOf("SubmitVisitAsync");

    /// <summary>取り消せる zero の受付（処方なし・記録をすべて取消・来院は受理）。</summary>
    private async Task<Ready431> CancellableAsync(Setup? setup = null, int person = 1)
    {
        var r = await Ready431Async(setup: setup, prescriptions: _ => [], person: person, withAppointment: true);
        await VoidRecordAsync(r, r.RecordVersionId);
        return r;
    }

    // ======================= billing.operate のない職員（M3B-25） =======================

    [Theory]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-111")]
    [InlineData(Role.Physician)]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Admin)]
    public async Task M3B25_staff_without_billing_operate_get_403_on_deletion_new_generation_resolution_and_receipt_visit_cancellation_and_nothing_is_written(Role role)
    {
        var s = await SetUpReceptionAsync();
        var sent = await Ready431Async(setup: s);
        var md = await SendMdIdAsync(sent);
        await CorrectRecordAsync(sent, sent.RecordVersionId);
        var deleted = await Ready431Async(setup: s, masters: sent.R.M, person: 2);
        var deletedMd = await SendMdIdAsync(deleted);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(deleted, deletedMd)).StatusCode);
        var cancellable = await CancellableAsync(s, 3);

        var user = await LoginAsync(s.Tenant, "test-user-16", "架空 職員", role);
        var before = await Written431Async(s.Tenant);
        var calls = AdapterCalls;
        var denials = await DenialsAsync(s.Tenant);

        Assert.Equal(HttpStatusCode.Forbidden, (await DeleteMdAsync(user, md, sent.PatientId, sent.EncounterId)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ReplaceMdAsync(user, deleted.EncounterId, deleted.PatientId, deletedMd)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ResolveAsync(user, sent.EncounterId, sent.PatientId, "fixed_at_receipt", md)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CancelReceiptVisitAsync(user, cancellable.EncounterId, cancellable.PatientId)).StatusCode);

        Assert.Equal(before, await Written431Async(s.Tenant));
        Assert.Equal(calls, AdapterCalls);
        Assert.True(await DenialsAsync(s.Tenant) >= denials + 4, "拒否の記録が4つ残っていない");
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-123")]
    public async Task M3B21_a_clerk_without_appointment_manage_gets_403_on_the_receipt_visit_cancellation_and_the_part_is_not_called()
    {
        var r = await CancellableAsync();
        WithoutAppointmentManage.Add(r.S.ClerkStaffId);
        var before = await Written431Async(r.S.Tenant);
        var denials = await DenialsAsync(r.S.Tenant);

        Assert.Equal(HttpStatusCode.Forbidden, (await CancelReceiptVisitAsync(r)).StatusCode);

        Assert.Equal(before, await Written431Async(r.S.Tenant));
        Assert.Equal(0, CallsOf("CancelVisitAsync"));
        Assert.True(await ReceiptVisitAliveAsync(r));
        Assert.Equal(denials + 1, await DenialsAsync(r.S.Tenant)); // 拒否の記録だけが残る
    }

    // ======================= 取消の権限の印（12.6） =======================

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-123")]
    [Trait("Hazard", "HZ-106")]
    public async Task M3B21_a_billing_only_clerk_inquiring_an_unknown_visit_cancellation_gets_403_the_part_is_not_called_and_the_encounter_is_not_cancelled()
    {
        // 照会の結果が NotFound なら ZERO の受付を取り消す入口なので、取消の権限の印が要る（印を取らない変異で落ちる）
        var r = await CancellableAsync();
        ForwardThenRespond("CancelVisitAsync", "Unknown", "Timeout", null); // 相手では取り消された（照会すれば NotFound → cancelled になる形）
        Assert.Equal(HttpStatusCode.OK, (await CancelReceiptVisitAsync(r)).StatusCode);
        var cancellation = (await CancellationOfAsync(r.EncounterId))!;
        WithoutAppointmentManage.Add(r.S.ClerkStaffId);
        var before = await Written431Async(r.S.Tenant);
        var finds = CallsOf("FindVisitAsync");
        var denials = await DenialsAsync(r.S.Tenant);

        Assert.Equal(HttpStatusCode.Forbidden, (await InquireAsync(r.S.Clerk, cancellation, r.PatientId, r.EncounterId)).StatusCode);

        Assert.Equal(finds, CallsOf("FindVisitAsync"));
        Assert.Equal(before, await Written431Async(r.S.Tenant));
        Assert.NotEqual("cancelled", await EncounterStatusAsync(r.EncounterId));
        Assert.Equal(denials + 1, await DenialsAsync(r.S.Tenant));
        Assert.Equal(("send", "unknown"), await LastAttemptAsync(cancellation));
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-123")]
    [Trait("Hazard", "HZ-106")]
    public async Task M3B21_a_billing_only_clerk_resending_a_not_delivered_visit_cancellation_gets_403_and_the_part_is_not_called()
    {
        var r = await CancellableAsync();
        Respond("CancelVisitAsync", "NotDelivered");
        Assert.Equal(HttpStatusCode.OK, (await CancelReceiptVisitAsync(r)).StatusCode);
        var cancellation = (await CancellationOfAsync(r.EncounterId))!;
        WithoutAppointmentManage.Add(r.S.ClerkStaffId);
        var before = await Written431Async(r.S.Tenant);
        var calls = CallsOf("CancelVisitAsync");
        var denials = await DenialsAsync(r.S.Tenant);

        Assert.Equal(HttpStatusCode.Forbidden, (await ResendAsync(r.S.Clerk, cancellation, r.PatientId, r.EncounterId)).StatusCode);

        Assert.Equal(calls, CallsOf("CancelVisitAsync"));
        Assert.Equal(before, await Written431Async(r.S.Tenant));
        Assert.True(await ReceiptVisitAliveAsync(r));
        Assert.NotEqual("cancelled", await EncounterStatusAsync(r.EncounterId));
        Assert.Equal(denials + 1, await DenialsAsync(r.S.Tenant));
    }

    [Theory]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-123")]
    [InlineData(Role.Physician)]
    [InlineData(Role.Nurse)]
    public async Task M3B21_staff_with_appointment_manage_but_without_billing_operate_get_403_on_visit_cancellation_inquiries_and_resends(Role role)
    {
        // 実装の PR で足した（PR #476 のセキュリティの推奨1）：入口の権限を appointment.manage に置き換える書き間違いを止める
        var s = await SetUpReceptionAsync();
        var pending = await PendingInquiriesAndResendsAsync(s);
        var user = await LoginAsync(s.Tenant, "test-user-17", "架空 職員", role);
        var before = await Written431Async(s.Tenant);
        var calls = AdapterCalls;
        var denials = await DenialsAsync(s.Tenant);

        foreach (var (name, r, id) in pending.Items.Where(x => x.Name.StartsWith("visit_cancellation", StringComparison.Ordinal)))
        {
            Assert.True(HttpStatusCode.Forbidden == (await InquireAsync(user, id, r.PatientId, r.EncounterId)).StatusCode, $"{name}：照会");
            Assert.True(HttpStatusCode.Forbidden == (await ResendAsync(user, id, r.PatientId, r.EncounterId)).StatusCode, $"{name}：送り直し");
        }

        Assert.Equal(calls, AdapterCalls);
        Assert.Equal(before, await Written431Async(s.Tenant));
        Assert.Equal(denials + 4, await DenialsAsync(s.Tenant));
        await AssertPendingUntouchedAsync(pending, $"{role} の後");
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B21_a_billing_only_clerk_can_still_inquire_and_resend_medical_data_and_deletions()
    {
        // 来院・中途データ・削除の照会・送り直しは、今のとおり billing.operate だけ（12.6 の取消の権限の印）
        var s = await SetUpReceptionAsync();
        var r = await Ready431Async(setup: s);
        var md = await SendMdIdAsync(r);
        Respond("DeleteMedicalDataAsync", "Unknown", "Timeout", null);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        var deletion = (await DeletionOfAsync(md))!;
        WithoutAppointmentManage.Add(s.ClerkStaffId);

        Assert.Equal(HttpStatusCode.OK, (await InquireAsync(s.Clerk, deletion, r.PatientId, r.EncounterId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ResendAsync(s.Clerk, deletion, r.PatientId, r.EncounterId)).StatusCode);
        Assert.Equal("deleted", await DeletionStatusAsync(r));
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-123")]
    public void M3B21_the_cancellation_grant_is_a_sealed_type_only_reception_can_make_and_both_locked_methods_require_it()
    {
        var reception = typeof(IEncounterRecordPresence).Assembly;
        var grant = reception.GetType("Zero.Modules.Reception.EncounterCancellationGrant")
            ?? throw new Xunit.Sdk.XunitException("Reception に EncounterCancellationGrant がない（12.6 の取消の権限の印）");
        Assert.True(grant.IsSealed, "印の型は封じる");
        Assert.Empty(grant.GetConstructors(BindingFlags.Public | BindingFlags.Instance)); // Reception の中でしか作れない
        Assert.DoesNotContain(grant.GetMethods(BindingFlags.Public | BindingFlags.Static), m => m.ReturnType == grant); // 外から作る口もない

        var port = reception.GetType("Zero.Modules.Reception.IEncounterCancellation")
            ?? throw new Xunit.Sdk.XunitException("Reception に IEncounterCancellation がない（12.6）");
        Assert.True(port.IsInterface && port.IsPublic);
        var authorize = port.GetMethod("AuthorizeAsync") ?? throw new Xunit.Sdk.XunitException("IEncounterCancellation.AuthorizeAsync がない");
        Assert.Contains(authorize.GetParameters(), p => p.ParameterType == typeof(StaffId)); // 職員は認証済みの値だけ（本文から取らない）
        foreach (var name in new[] { "CanCancelLockedAsync", "CancelLockedAsync" })
        {
            var method = port.GetMethod(name) ?? throw new Xunit.Sdk.XunitException($"IEncounterCancellation.{name} がない");
            Assert.True(method.GetParameters().Length > 0 && method.GetParameters()[0].ParameterType == grant, $"{name} の最初の引数が印でない（印がなければ呼べない形にする）");
        }

        Assert.Null(Services.CreateScope().ServiceProvider.GetService(grant)); // 印を DI から取れない
        Assert.NotNull(Services.CreateScope().ServiceProvider.GetService(port));
    }

    // ======================= 起動の確かめ（M3B-23） =======================

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-123")]
    public void M3B23_without_the_receipt_cancellation_check_startup_stops_and_with_it_startup_passes()
    {
        // 登録がなければ「レセコンに何もない」と読んで取り消させてしまうので、起動を止める（12.6）
        var check = typeof(IEncounterRecordPresence).Assembly.GetType("Zero.Modules.Reception.IEncounterReceiptCancellationCheck")
            ?? throw new Xunit.Sdk.XunitException("Reception に IEncounterReceiptCancellationCheck がない（12.6）");
        Assert.True(check.IsInterface && check.IsPublic);

        var without = Dependencies(withCheck: null);
        var error = Assert.Throws<InvalidOperationException>(() => ReceptionModule.EnsureDependenciesRegistered(without.GetRequiredService<IServiceProviderIsService>()));
        Assert.Contains("IEncounterReceiptCancellationCheck", error.Message, StringComparison.Ordinal);

        var with = Dependencies(withCheck: check);
        ReceptionModule.EnsureDependenciesRegistered(with.GetRequiredService<IServiceProviderIsService>());

        // 実際のアプリには BillingLink が実装を登録している
        Assert.NotNull(Services.CreateScope().ServiceProvider.GetService(check));
    }

    private static ServiceProvider Dependencies(Type? withCheck)
    {
        IServiceCollection services = new ServiceCollection();
        var reception = typeof(IEncounterRecordPresence).Assembly;
        // 今ある口はすべて登録したことにする（名前で探す。中身は呼ばない）
        // #545 で IEncounterRevertBlockers・IEncounterOpenWork を足した
        foreach (var name in new[] { "IEncounterRecordPresence", "IEncounterBillingStatusSource", "IEncounterRecordStateSource", "IEncounterCancellation", "IEncounterOrderStateSource", "IEncounterRevertBlockers", "IEncounterOpenWork" })
        {
            var type = reception.GetType($"Zero.Modules.Reception.{name}");
            if (type is not null) services.Add(new ServiceDescriptor(type, _ => new object(), ServiceLifetime.Scoped));
        }

        if (withCheck is not null) services.Add(new ServiceDescriptor(withCheck, _ => new object(), ServiceLifetime.Scoped));
        return services.BuildServiceProvider();
    }

    // ======================= 照らし合わせ（M3B-25） =======================

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-106")]
    public async Task M3B25_a_body_with_another_patient_is_409_record_context_mismatch_on_every_new_entry_and_nothing_is_written_or_asked()
    {
        var s = await SetUpReceptionAsync();
        var a = await Ready431Async(setup: s);
        var mdA = await SendMdIdAsync(a);
        await CorrectRecordAsync(a, a.RecordVersionId);
        var b = await Ready431Async(setup: s, masters: a.R.M, person: 2);
        var mdB = await SendMdIdAsync(b);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(b, mdB)).StatusCode);
        var c = await CancellableAsync(s, 3);
        var before = await Written431Async(s.Tenant);
        var calls = AdapterCalls;

        // 削除：本文の患者・受付が送信の行と違う（a の送信に b の患者）／（a の送信に b の受付）
        await AssertStatusAsync(await DeleteMdAsync(s.Clerk, mdA, b.PatientId, a.EncounterId), HttpStatusCode.Conflict, "record-context-mismatch");
        await AssertStatusAsync(await DeleteMdAsync(s.Clerk, mdA, a.PatientId, b.EncounterId), HttpStatusCode.Conflict, "record-context-mismatch");
        // 新しい世代：b の受付に a の患者
        await AssertStatusAsync(await ReplaceMdAsync(s.Clerk, b.EncounterId, a.PatientId, mdB), HttpStatusCode.Conflict, "record-context-mismatch");
        // 直した記録：a の受付に b の患者
        await AssertStatusAsync(await ResolveAsync(s.Clerk, a.EncounterId, b.PatientId, "fixed_at_receipt", mdA), HttpStatusCode.Conflict, "record-context-mismatch");
        // 直した記録：a の受付に、b の受付の送信
        Assert.Equal(HttpStatusCode.Conflict, (await ResolveAsync(s.Clerk, a.EncounterId, a.PatientId, "fixed_at_receipt", mdB)).StatusCode);
        // レセコンの受付の取消：c の受付に a の患者
        await AssertStatusAsync(await CancelReceiptVisitAsync(s.Clerk, c.EncounterId, a.PatientId), HttpStatusCode.Conflict, "record-context-mismatch");

        Assert.Equal(before, await Written431Async(s.Tenant));
        Assert.Equal(calls, AdapterCalls);
        Assert.True(await ReceiptVisitAliveAsync(c));
    }

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Req", "REQ-505-4")]
    public async Task M3B25_another_clinic_gets_404_on_every_new_entry_and_nothing_is_written()
    {
        var a = await Ready431Async();
        var md = await SendMdIdAsync(a);
        await CorrectRecordAsync(a, a.RecordVersionId);
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var before = await Written431Async(a.S.Tenant);
        var calls = AdapterCalls;

        Assert.Equal(HttpStatusCode.NotFound, (await DeleteMdAsync(other.Clerk, md, a.PatientId, a.EncounterId)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ReplaceMdAsync(other.Clerk, a.EncounterId, a.PatientId, md)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ResolveAsync(other.Clerk, a.EncounterId, a.PatientId, "fixed_at_receipt", md)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CancelReceiptVisitAsync(other.Clerk, a.EncounterId, a.PatientId)).StatusCode);

        Assert.Equal(before, await Written431Async(a.S.Tenant));
        Assert.Equal(calls, AdapterCalls);

        // 対照：自分の医療機関からなら口がある（404 が「口がない」ための素通りでないことを確かめる）
        await FixedAtReceiptOkAsync(a, md);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(a, md)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ReplaceMdAsync(a, md)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await CancelReceiptVisitAsync(a)).StatusCode); // 中途データが生きている・記録がある
    }

    /// <summary>
    /// 照会・送り直しを待つ送信を4つ作る（12.6 の取消の入口の照会・送り直しと、12.4 の削除の照会・送り直し）：
    /// 取消の不明（相手では取消済み。照会すれば ZERO の受付が取消になる形）、取消の届かなかった（送り直せば取り消す形）、削除の不明（相手では削除済み）、削除の届かなかった。
    /// </summary>
    private async Task<Pending431> PendingInquiriesAndResendsAsync(Setup s)
    {
        var masters = await SeedMastersAsync(s.Tenant);
        var unknownVisit = await Ready431Async(setup: s, masters: masters, prescriptions: _ => [], person: 1, withAppointment: true);
        await VoidRecordAsync(unknownVisit, unknownVisit.RecordVersionId);
        ForwardThenRespond("CancelVisitAsync", "Unknown", "Timeout", null);
        Assert.Equal(HttpStatusCode.OK, (await CancelReceiptVisitAsync(unknownVisit)).StatusCode);
        var unknownCancellation = (await CancellationOfAsync(unknownVisit.EncounterId))!;
        Assert.Equal(("send", "unknown"), await LastAttemptAsync(unknownCancellation));
        Assert.False(await ReceiptVisitAliveAsync(unknownVisit)); // 照らし合わせがなければ、照会で ZERO の受付が取消になる形

        var notDeliveredVisit = await Ready431Async(setup: s, masters: masters, prescriptions: _ => [], person: 2, withAppointment: true);
        await VoidRecordAsync(notDeliveredVisit, notDeliveredVisit.RecordVersionId);
        Respond("CancelVisitAsync", "NotDelivered");
        Assert.Equal(HttpStatusCode.OK, (await CancelReceiptVisitAsync(notDeliveredVisit)).StatusCode);
        var notDeliveredCancellation = (await CancellationOfAsync(notDeliveredVisit.EncounterId))!;

        var unknownMd = await Ready431Async(setup: s, masters: masters, person: 3);
        var md3 = await SendMdIdAsync(unknownMd);
        ForwardThenRespond("DeleteMedicalDataAsync", "Unknown", "Timeout", null);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(unknownMd, md3)).StatusCode);
        var unknownDeletion = (await DeletionOfAsync(md3))!;

        var notDeliveredMd = await Ready431Async(setup: s, masters: masters, person: 4);
        var md4 = await SendMdIdAsync(notDeliveredMd);
        Respond("DeleteMedicalDataAsync", "NotDelivered");
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(notDeliveredMd, md4)).StatusCode);
        var notDeliveredDeletion = (await DeletionOfAsync(md4))!;
        Assert.Equal(1, Md().LiveCount(s.Tenant.Id)); // 届かなかった削除の分だけ相手に残る
        ClearScripts();

        return new Pending431([
            ("visit_cancellation/unknown", unknownVisit, unknownCancellation),
            ("visit_cancellation/not_delivered", notDeliveredVisit, notDeliveredCancellation),
            ("medical_data_deletion/unknown", unknownMd, unknownDeletion),
            ("medical_data_deletion/not_delivered", notDeliveredMd, notDeliveredDeletion),
        ]);
    }

    private sealed record Pending431(IReadOnlyList<(string Name, Ready431 R, string SubmissionId)> Items);

    private async Task AssertPendingUntouchedAsync(Pending431 pending, string what)
    {
        foreach (var (name, r, id) in pending.Items)
        {
            Assert.True(await EncounterStatusAsync(r.EncounterId) != "cancelled", $"{what}：{name} の受付が取消になった");
            var last = await LastAttemptAsync(id);
            Assert.True(last.Mode == "send" && last.Outcome is "unknown" or "not_delivered", $"{what}：{name} の台帳の最後の試行が ({last.Mode}, {last.Outcome})");
        }

        Assert.True(await ReceiptVisitAliveAsync(pending.Items[1].R), $"{what}：届かなかった取消の受付がレセコンで取り消された");
    }

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Hazard", "HZ-123")]
    public async Task M3B25_inquiries_and_resends_of_visit_cancellations_and_deletions_with_another_patient_or_encounter_are_409_record_context_mismatch_and_nothing_is_asked_written_or_cancelled()
    {
        // 12.6：照会・送り直しは ZERO の受付を取り消しうる入口。本文の患者・受付を送信の行と照らす前に、部品を呼ぶ・印を取る・取消にする作りで落ちる
        var s = await SetUpReceptionAsync();
        var pending = await PendingInquiriesAndResendsAsync(s);
        var stranger = await Ready431Async(setup: s, masters: pending.Items[0].R.R.M, prescriptions: _ => [], person: 5);
        var before = await Written431Async(s.Tenant);
        var calls = AdapterCalls;

        foreach (var (name, r, id) in pending.Items)
        {
            foreach (var (how, patient, encounter) in new[]
            {
                ("別の患者", stranger.PatientId, r.EncounterId),
                ("別の受付", r.PatientId, stranger.EncounterId),
                ("別の患者と受付", stranger.PatientId, stranger.EncounterId),
            })
            {
                // 状態として受けられる操作で確かめる（不明は照会、届かなかったは送り直し。状態の確かめと照らし合わせの順に頼らない）
                var response = name.EndsWith("/unknown", StringComparison.Ordinal)
                    ? await InquireAsync(s.Clerk, id, patient, encounter)
                    : await ResendAsync(s.Clerk, id, patient, encounter);
                await AssertStatusAsync(response, HttpStatusCode.Conflict, "record-context-mismatch");
                Assert.True(calls == AdapterCalls, $"{name}・{how}：部品が呼ばれた");
                Assert.True(before == await Written431Async(s.Tenant), $"{name}・{how}：何かが書かれた");
            }
        }

        await AssertPendingUntouchedAsync(pending, "取り違えの後");
        Assert.NotEqual("cancelled", await EncounterStatusAsync(stranger.EncounterId));

        // 対照：正しい患者・受付なら、取消の不明の照会で ZERO の受付が取消になる（409 が口のない・照会が効かないための素通りでないことを確かめる）
        Assert.Equal(HttpStatusCode.OK, (await InquireAsync(s.Clerk, pending.Items[0].SubmissionId, pending.Items[0].R.PatientId, pending.Items[0].R.EncounterId)).StatusCode);
        Assert.Equal("cancelled", await EncounterStatusAsync(pending.Items[0].R.EncounterId));
    }

    [Theory]
    [Trait("Req", "REQ-505-2")]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Hazard", "HZ-123")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task M3B25_another_clinic_gets_404_not_403_on_inquiries_and_resends_of_visit_cancellations_and_deletions_and_nothing_is_asked_written_or_cancelled(bool otherHasAppointmentManage)
    {
        // 12.6：種類を見て分ける最初の読みを医療機関で絞らないと、別の医療機関の職員が取消を照会して ZERO の受付を取り消せる。
        // appointment.manage を持たない別の医療機関の職員にも 403 でなく 404（送信があることを漏らさない）
        var s = await SetUpReceptionAsync();
        var pending = await PendingInquiriesAndResendsAsync(s);
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        if (!otherHasAppointmentManage) WithoutAppointmentManage.Add(other.ClerkStaffId);
        var before = await Written431Async(s.Tenant);
        var otherBefore = await Written431Async(other.Tenant);
        var calls = AdapterCalls;

        foreach (var (name, r, id) in pending.Items)
        {
            Assert.True(HttpStatusCode.NotFound == (await InquireAsync(other.Clerk, id, r.PatientId, r.EncounterId)).StatusCode, $"{name}：別の医療機関の照会");
            Assert.True(HttpStatusCode.NotFound == (await ResendAsync(other.Clerk, id, r.PatientId, r.EncounterId)).StatusCode, $"{name}：別の医療機関の送り直し");
            Assert.True(calls == AdapterCalls, $"{name}：部品が呼ばれた");
        }

        Assert.Equal(before, await Written431Async(s.Tenant));
        Assert.Equal(otherBefore, await Written431Async(other.Tenant));
        await AssertPendingUntouchedAsync(pending, "別の医療機関の後");

        // 対照：自分の医療機関からなら照会・送り直しの口がある
        WithoutAppointmentManage.Remove(other.ClerkStaffId);
        Assert.Equal(HttpStatusCode.OK, (await ResendAsync(s.Clerk, pending.Items[1].SubmissionId, pending.Items[1].R.PatientId, pending.Items[1].R.EncounterId)).StatusCode);
        Assert.Equal("cancelled", await EncounterStatusAsync(pending.Items[1].R.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    public async Task M3B25_unauthenticated_requests_are_401_and_requests_without_the_forgery_token_are_400()
    {
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        var anonymous = NewBrowser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await DeleteMdAsync(anonymous, md, r.PatientId, r.EncounterId)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ResolveAsync(anonymous, r.EncounterId, r.PatientId, "fixed_at_receipt", md)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await CancelReceiptVisitAsync(anonymous, r.EncounterId, r.PatientId)).StatusCode);

        // 「印がない」の 400（#1327）で通らないように、正しい印を付ける（#1327 の実装の前は、台帳に印がないので付けない）
        var resolution = new JsonObject { ["patientId"] = r.PatientId, ["kind"] = "fixed_at_receipt", ["submissionId"] = md, ["idempotencyKey"] = Guid.NewGuid().ToString() };
        if (await CurrentCorrectionVersionAsync(r.S.Clerk, r.EncounterId) is { } version) resolution[ExpectedCorrectionVersion] = version;
        var before = await Written431Async(r.S.Tenant);
        foreach (var (path, body) in new[]
        {
            ($"{Billing}/{md}/deletions", new JsonObject { ["patientId"] = r.PatientId, ["encounterId"] = r.EncounterId, ["idempotencyKey"] = Guid.NewGuid().ToString() }),
            ($"{Enc}/{r.EncounterId}/billing-manual-resolutions", resolution),
            ($"{Enc}/{r.EncounterId}/receipt-visit-cancellations", new JsonObject { ["patientId"] = r.PatientId, ["reason"] = "架空の理由", ["idempotencyKey"] = Guid.NewGuid().ToString() }),
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await r.S.Clerk.SendAsync(HttpMethod.Post, path, body, withAntiforgery: false)).StatusCode);
        }

        Assert.Equal(before, await Written431Async(r.S.Tenant));
        Assert.Equal(0, CallsOf("DeleteMedicalDataAsync") + CallsOf("CancelVisitAsync"));
    }

    [Theory]
    [Trait("Req", "REQ-505-2")]
    [InlineData("{}")]
    [InlineData("{\"patientId\":\"not-a-guid\",\"encounterId\":\"ENC\",\"idempotencyKey\":\"00000000-0000-0000-0000-000000000001\"}")]
    [InlineData("{\"patientId\":\"PATIENT\",\"encounterId\":\"ENC\",\"idempotencyKey\":\"not-a-guid\"}")]
    [InlineData("{\"patientId\":\"PATIENT\",\"encounterId\":null,\"idempotencyKey\":\"00000000-0000-0000-0000-000000000001\"}")]
    public async Task M3B25_a_deletion_with_a_missing_or_malformed_body_is_400_and_nothing_is_written(string body)
    {
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        var before = await Written431Async(r.S.Tenant);
        var json = JsonNode.Parse(body.Replace("PATIENT", r.PatientId, StringComparison.Ordinal).Replace("ENC", r.EncounterId, StringComparison.Ordinal))!.AsObject();

        Assert.Equal(HttpStatusCode.BadRequest, (await r.S.Clerk.PostAsync($"{Billing}/{md}/deletions", json)).StatusCode);

        Assert.Equal(before, await Written431Async(r.S.Tenant));
        Assert.Equal(0, CallsOf("DeleteMedicalDataAsync"));
    }

    [Fact]
    [Trait("Req", "REQ-505-2")]
    public async Task M3B25_a_replacement_with_a_malformed_replaces_submission_id_is_400()
    {
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        var before = await Written431Async(r.S.Tenant);

        var response = await r.S.Clerk.PostAsync(MdPath(r.EncounterId), new JsonObject
        {
            ["patientId"] = r.PatientId,
            ["idempotencyKey"] = Guid.NewGuid().ToString(),
            ["replacesSubmissionId"] = "not-a-guid",
            ["expectedContentsVersion"] = await CurrentContentsVersionAsync(r.S.Clerk, r.EncounterId), // 「印がない」の 400（#543）で通らないように、正しい印を付ける
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await Written431Async(r.S.Tenant));
    }

    // ======================= ログ・監査（M3B-25） =======================

    [Fact]
    [Trait("Req", "REQ-505-3")]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B25_logs_and_audit_carry_neither_the_cancellation_reason_nor_the_note_nor_the_other_side_references()
    {
        const string Reason = "架空の取消理由ログ確認用";
        const string Note = "架空のメモログ確認用";
        var s = await SetUpReceptionAsync();
        var a = await Ready431Async(setup: s);
        var md = await SendMdIdAsync(a);
        var dataRef = (await MdLedgerAsync(md))[0].DataRef!;
        await CorrectRecordAsync(a, a.RecordVersionId);
        // 「直した」は削除の前に記録する（削除済みの世代への記録は受けない。#431 のPMの記録）
        await FixedAtReceiptOkAsync(a, md, Note);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(a, md)).StatusCode);
        Assert.Equal("accepted", Status(await StateAsync(await ReplaceMdAsync(a, md), HttpStatusCode.OK)));

        var c = await CancellableAsync(s, 2);
        var visitRef = (string)(await VisitLinkRowAsync(c.EncounterId))!["external_visit_ref"]!;
        Assert.Equal(HttpStatusCode.OK, (await CancelReceiptVisitAsync(c.S.Clerk, c.EncounterId, c.PatientId, Reason)).StatusCode);

        var words = new[] { Reason, Note, dataRef, visitRef, a.R.Number, c.R.Number, DrugAName, ClaimA };
        AssertNoWordInLogs(words);
        foreach (var (_, _, text) in LevelLog.Lines)
            foreach (var word in words) IdentifierNoise.AssertDoesNotContainOutsideIds(word, text, "ログ");
        foreach (var word in words) Assert.False(await AuditRowsContainAsync(s.Tenant, word), $"監査に {word} が出ている");
        // 監査は受付・患者・種類（12.4・12.5・12.6）
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "billing_link.medical_data_deletion_requested", a.PatientId));
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "billing_link.manual_resolution_recorded", a.PatientId));
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "billing_link.visit_cancellation_requested", c.PatientId));
    }
}
