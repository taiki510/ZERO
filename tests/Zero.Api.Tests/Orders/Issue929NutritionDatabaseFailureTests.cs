using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 栄養指導の記録の口で DB の障害が起きたときの応答と、書き込みの残り方（#929。設計メモ docs/specs/nutrition-records.md 9節、共通の処理は DatabaseFailureExceptionHandler）。
/// チケットは「503 commit-outcome-unknown（ロック待ちの時間切れ）」と1つに書くが、共通の処理では別の2つなので、分けて確かめる：
/// ロック待ちの時間切れ（SQLSTATE 55P03）は 503 temporarily-unavailable で、取り消し済みなので何も書かれない（受付の行の待ちは今 500 になる。下の試験の注）。
/// コミットの結果が分からない（COMMIT の後の切断）は 503 commit-outcome-unknown で、書かれたかどうかは決まらない。どちらでも、同じ requestId の送り直しで1件になる。
/// </summary>
[Trait("Issue", "929")]
public sealed class Issue929NutritionDatabaseFailureTests : Issue538NutritionRecordTestBase
{
    private readonly CommitFault _fault = new();

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.ConfigureServices(services => services.AddSingleton<Zero.Kernel.Data.TransactionCommitter>(_ => new DisconnectingCommitter(_fault)));
    }

    /// <summary>書く操作1つ。Table は成功したときに行が増える表、Send は同じ requestId・同じ本文で何度でも送れる。</summary>
    private sealed record Operation(string Name, string Table, Func<Task<HttpResponseMessage>> Send);

    /// <summary>依頼の結び付いた記録の、書く操作を1つずつ（どれも、そのまま送れば通る場面を用意する）。</summary>
    private async Task<(NgCtx C, IReadOnlyList<Operation> Operations)> OperationsAsync()
    {
        var c = await NgSetUpAsync();
        var (q, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        var (cancelled, cancelledVersion) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1, "架空の目的：受け付けた後に取消");
        Assert.Equal(HttpStatusCode.OK, (await CancelNrAsync(c.S.Physician, cancelled, c.P1, c.E1, cancelledVersion)).StatusCode);
        var (toCancel, toCancelVersion) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1, "架空の目的：これから取消");

        var (toCorrect, toCorrectVersion) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, q);
        var (toVoid, toVoidVersion) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, q);
        var (voided, voidedVersion) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, q);
        Assert.Equal(HttpStatusCode.OK, (await MarkReadAsync(c.S.Physician, voided, c.P1, voidedVersion)).StatusCode);
        await VoidNgOkAsync(c.Dietitian, voided, c.P1, c.E1, voidedVersion);
        var (toFinalize, revision) = await CreateNgOkAsync(c.Dietitian, c.E1, c.P1, q);
        revision = await SaveNgOkAsync(c.Dietitian, toFinalize, NgSaveBody(c.P1, c.E1, revision, await EncounterAcceptedAtAsync(c.E1)));

        var ids = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToArray();
        return (c,
        [
            // 作成は別の管理栄養士（同じ職員の開いた下書きがあると 409 になるため）
            new("create", "records.clinical_record", () => CreateNgAsync(c.Dietitian2, c.E1, c.P1, q, ids[0])),
            new("finalize", "records.record_version", () => FinalizeNgAsync(c.Dietitian, toFinalize, c.P1, c.E1, revision, ids[1])),
            new("start_correction", "records.record_draft", () => StartNgCorrectionAsync(c.Dietitian, toCorrect, c.P1, c.E1, toCorrectVersion, ids[2])),
            new("void", "records.record_voiding", () => VoidNgAsync(c.Dietitian, toVoid, c.P1, c.E1, toVoidVersion, requestId: ids[3])),
            new("cancel_request", "orders.nutrition_request_cancellation", () => CancelNrAsync(c.S.Physician, toCancel, c.P1, c.E1, toCancelVersion, ids[4])),
            new("read", "records.nutrition_record_read", () => MarkReadAsync(c.S.Physician, toCorrect, c.P1, toCorrectVersion, ids[5])),
            new("acknowledge_void", "records.nutrition_record_void_ack", () => AckVoidAsync(c.S.Physician, voided, c.P1, ids[6])),
            new("acknowledge_cancellation", "orders.nutrition_request_cancellation_ack", () => AckCancellationAsync(c.Dietitian, cancelled, c.P1, ids[7])),
        ]);
    }

    /// <summary>応答の本文が、共通の処理の決まった形（種類・題名・状態・追跡ID）だけ。記録・患者・依頼の中身と ID を返さない。</summary>
    private static async Task AssertUnavailableAsync(Operation operation, HttpResponseMessage response, string code)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.ServiceUnavailable, $"{operation.Name}：503 のはずが {(int)response.StatusCode} {body}");
        var json = JsonNode.Parse(body)!.AsObject();
        Assert.Equal(Problem(code), (string?)json["type"]);
        Assert.Equal(["status", "title", "traceId", "type"], json.Select(p => p.Key).Order(StringComparer.Ordinal));
    }

    private Task<long> RowsAsync(NgCtx c, Operation operation) =>
        CountAsync($"SELECT count(*) FROM {operation.Table} WHERE tenant_id = @t", ("t", c.S.Tenant.Id));

    // ---------- ロック待ちの時間切れ（55P03） ----------

    /// <summary>
    /// 受付の行のロックを別のトランザクションが持ち続けると、受付をロックする操作は待ちの上限（5秒）で失敗し、何も書かれない。放した後の同じ要求は通る。
    /// 確かめていないこと：応答が 503 temporarily-unavailable であること。今の製品は、5つの操作のどれも 500 internal-error を返す（#929 で見つけた欠陥。EF Core の読みの文で起きた
    /// 55P03 は InvalidOperationException に包まれ、DatabaseFailureExceptionHandler が中を見ない）。直した PR で、下の 5xx の照らしを AssertUnavailableAsync(…, "temporarily-unavailable") に替える。
    /// 既読・取消の確かめは受付のロックを取らない（6.6・6.8）ので、この場面では止まらず、下の監査の錠の場面で確かめる。
    /// </summary>
    [Fact]
    [Trait("Req", "M3-09")]
    public async Task DB_when_the_encounter_row_stays_locked_the_operations_that_lock_it_fail_write_nothing_and_pass_afterwards_the_503_is_not_checked_here()
    {
        var (c, all) = await OperationsAsync();
        var operations = all.Where(o => o.Name is "create" or "finalize" or "start_correction" or "void" or "cancel_request").ToList();
        Assert.Equal(5, operations.Count);
        var before = await NgTablesFingerprintAsync(c.S.Tenant);

        await using (var holder = new NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await holder.OpenAsync(Ct);
            await using var tx = await holder.BeginTransactionAsync(Ct);
            await using (var command = new NpgsqlCommand("SELECT 1 FROM reception.encounter_state WHERE encounter_id = @e FOR UPDATE", holder, tx))
            {
                command.Parameters.AddWithValue("e", Guid.Parse(c.E1));
                Assert.Equal(1, await command.ExecuteScalarAsync(Ct));
            }

            foreach (var operation in operations)
            {
                var response = await operation.Send();
                var body = await response.Content.ReadAsStringAsync(Ct);
                Assert.True((int)response.StatusCode >= 500, $"{operation.Name}：ロックの待ちの上限で失敗するはずが {(int)response.StatusCode} {body}");
                Assert.Equal(["status", "title", "traceId", "type"], JsonNode.Parse(body)!.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal));
            }

            await tx.RollbackAsync(Ct);
        }

        Assert.Equal(before, await NgTablesFingerprintAsync(c.S.Tenant));
        await AssertEachPassesAsync(c, operations);
    }

    /// <summary>
    /// 監査の連鎖の錠を別のトランザクションが持ち続けると、業務の行を足した後、コミットの前の監査で時間切れになる。どの書く操作も 503 になり、足した行は残らない
    /// （監査に書けない操作は完了しない。NFR-016 の3）。放した後の同じ要求は通る。
    /// </summary>
    [Fact]
    [Trait("Req", "M3-09")]
    [Trait("Req", "NFR-016-3")]
    public async Task DB503_when_the_audit_lock_times_out_after_the_rows_were_added_every_write_is_503_temporarily_unavailable_and_rolled_back()
    {
        var (c, operations) = await OperationsAsync();
        var before = await NgTablesFingerprintAsync(c.S.Tenant);

        await using (await HoldAuditLockAsync(c.S.Tenant))
            await AssertAllTimeOutAsync(operations);

        Assert.Equal(before, await NgTablesFingerprintAsync(c.S.Tenant));
        await AssertEachPassesAsync(c, operations);
    }

    /// <summary>
    /// 1つずつ送る。まとめて送ると、受付をロックする操作どうしが受付の行を待ち合い、監査の錠まで届かずに時間切れになる（受付の行の待ちは上の試験で確かめる）。
    /// </summary>
    private static async Task AssertAllTimeOutAsync(IReadOnlyList<Operation> operations)
    {
        foreach (var operation in operations)
            await AssertUnavailableAsync(operation, await operation.Send(), "temporarily-unavailable");
    }

    private async Task AssertEachPassesAsync(NgCtx c, IReadOnlyList<Operation> operations)
    {
        foreach (var operation in operations)
        {
            var rows = await RowsAsync(c, operation);
            var response = await operation.Send();
            Assert.True(response.IsSuccessStatusCode, $"{operation.Name}：放した後が {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
            Assert.True(await RowsAsync(c, operation) == rows + 1, $"{operation.Name}：{operation.Table} の行が1つ増えていない");
        }
    }

    // ---------- コミットの結果が分からない ----------

    /// <summary>
    /// COMMIT の結果が分からないときは 503 commit-outcome-unknown。相手（DB）で済んでいた場合（saved）も、済んでいなかった場合（lost）も、
    /// 同じ requestId で送り直すと、行はちょうど1つになる（二重に書かれない・失われない）。
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Req", "M3-09")]
    public async Task DB503_when_the_commit_outcome_is_unknown_every_write_is_503_commit_outcome_unknown_and_resending_the_same_request_leaves_exactly_one_row(bool saved)
    {
        var (c, operations) = await OperationsAsync();
        foreach (var operation in operations)
        {
            var before = await NgTablesFingerprintAsync(c.S.Tenant);
            var rows = await RowsAsync(c, operation);
            _fault.Arm(operation.Table, saved);

            await AssertUnavailableAsync(operation, await operation.Send(), "commit-outcome-unknown");

            Assert.False(_fault.IsArmed, $"{operation.Name}：差し込みが働いていない（試験の準備の誤り）");
            Assert.Equal(rows + (saved ? 1 : 0), await RowsAsync(c, operation));
            if (!saved) Assert.Equal(before, await NgTablesFingerprintAsync(c.S.Tenant));

            var again = await operation.Send();
            Assert.True(again.IsSuccessStatusCode, $"{operation.Name}：送り直しが {(int)again.StatusCode} {await again.Content.ReadAsStringAsync(Ct)}");
            Assert.True(await RowsAsync(c, operation) == rows + 1, $"{operation.Name}：送り直した後の {operation.Table} の行が1つ増えた形でない");
        }
    }

    // ---------- 試験だけの差し込み ----------

    /// <summary>次に、決まった表に行を足したトランザクションのコミットで、1回だけ接続が切れた形にする。</summary>
    private sealed class CommitFault
    {
        private (string Table, bool Saved)? _next;

        public bool IsArmed => _next is not null;

        public void Arm(string table, bool saved) => _next = (table, saved);

        public (string Table, bool Saved)? Next => _next;

        public void Disarm() => _next = null;
    }

    private sealed class DisconnectingCommitter(CommitFault fault) : Zero.Kernel.Data.TransactionCommitter
    {
        public override async Task CommitAsync(NpgsqlTransaction transaction, CancellationToken cancellationToken)
        {
            var hit = false;
            var next = fault.Next;
            if (next is { } armed)
            {
                // このトランザクションが足した行があるか。EF Core の保存はセーブポイントの中なので、xmin は子の番号（親の番号より後）になる。
                // 要求は1つずつ送るので、親の番号以後の見える行は自分の行だけ（表の名前は試験の定数だけ）
                await using var probe = new NpgsqlCommand(
                    $"SELECT EXISTS (SELECT 1 FROM {armed.Table} WHERE xmin::text::bigint >= (txid_current() % 4294967296))", transaction.Connection, transaction);
                hit = (bool)(await probe.ExecuteScalarAsync(CancellationToken.None))!;
            }

            if (!hit)
            {
                await base.CommitAsync(transaction, cancellationToken);
                return;
            }

            fault.Disarm();
            if (next!.Value.Saved) await base.CommitAsync(transaction, cancellationToken);
            else await transaction.RollbackAsync(CancellationToken.None); // COMMIT が届く前に切れた：DB は取り消す
            throw new NpgsqlException("試験：COMMIT の結果が届かなかった", new IOException("接続が切れた（試験）"));
        }
    }
}
