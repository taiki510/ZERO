using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Kernel.Text;
using Zero.Modules.Orders;
using static Zero.Api.Tests.Orders.MasterFiles;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// マスタの読み込みと切り替え（#1668 の実装A）の、実装者の試験。受入テスト（Issue1668MasterFileRefusalTests など）が見ていない、実装で決めた振る舞いを確かめる。
/// </summary>
[Trait("Issue", "1668")]
public sealed class Issue1668MasterImplementationTests
{
    private static readonly Dictionary<string, string> Units = new(StringComparer.Ordinal) { ["tablet"] = "錠", ["mg"] = "mg", ["ug"] = "μg", ["g"] = "g" };

    private static MasterContent ContentOf(JsonObject file)
    {
        var read = OrderMasterFileReader.Read(Bytes(file), OrderMasterOperator.EmbeddedUnits);
        Assert.Equal((0, 0), (read.Form.Count, read.ContentProblems.Count));
        return read.Content;
    }

    private static string DiffOf(string kind, JsonObject before, JsonObject after, bool all = true) =>
        string.Join('\n', OrderMasterDiff.Lines(kind, ContentOf(before), ContentOf(after), [], OrderMasterOperator.EmbeddedUnits, all));

    private static string LineOf(string text, string part) => Assert.Single(text.Split('\n'), l => l.Contains(part, StringComparison.Ordinal));

    // ======================= 名前の数と含量の照らし（4.3節の「知らせるもの」） =======================

    [Theory]
    [Trait("Hazard", "HZ-114")]
    [InlineData("架空錠 １，０００ｍｇ", "1000", "mg", false)] // 全角の数・桁の区切り・全角の単位
    [InlineData("架空錠 250 mg", "250", "mg", false)] // 数と単位の間の空白
    [InlineData("架空錠 250 mg", "250", "ug", true)]
    [InlineData("架空錠 0.25mg", "250", "ug", true)] // 換算すれば同じでも、書き方が違えば知らせる（計算で「合う」と言わない）
    [InlineData("架空錠 5gel", "5", "mg", false)] // 「g」に英字が続くときは、単位と読まない
    [InlineData("架空錠 5g", "5", "mg", true)]
    [InlineData("架空錠 50", "5", "mg", true)]
    public void A_drug_name_is_compared_with_the_strength_by_number_and_by_the_unit_that_directly_follows_it(string name, string amount, string unit, bool mismatched)
    {
        var drug = ContentOf(File_("2027.1.5", ("drugs", [Tablet("KY0001", name, amount, unit, Units[unit], 2)]))).Drugs[0];

        Assert.Equal(mismatched, new OrderMasterView.NameStrengthCheck(OrderMasterView.UnitLabels([drug], Units)).IsMismatched(drug));
    }

    // ======================= 違いの一覧（6.2節） =======================

    [Fact]
    [Trait("Hazard", "HZ-114")]
    public void A_renamed_unit_symbol_whose_decimals_also_changed_is_not_folded_into_the_summary()
    {
        static JsonObject File(string symbol, int decimals)
        {
            var drug = Tablet("KL0001", "架空液剤");
            drug["productUnit"] = symbol;
            drug["units"] = new JsonArray(Unit(symbol, "架空ミリ", "product", decimals));
            return File_("2027.1.5", ("drugs", [drug]));
        }

        var line = LineOf(DiffOf("drug", File("kakuu_ml", 1), File("kakuu_mL", 2), all: false), "KL0001");

        Assert.Contains("小数1桁", line, StringComparison.Ordinal);
        Assert.Contains("小数2桁", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Diff_master_lists_what_use_master_only_counts_for_every_kind()
    {
        // 医薬品：カナ・請求用コード・使えなくなる・なくなる
        static JsonObject With(JsonObject item, string key, JsonNode? value)
        {
            item[key] = value;
            return item;
        }

        var (before, after) = (
            File_("2027.1.5", ("drugs", [Tablet("KY0001", "架空A錠"), Tablet("KY0002", "架空B錠"), Tablet("KY0003", "架空C錠"), Tablet("KY0004", "架空D錠"), Tablet("KY0005", "架空E錠", available: false)])),
            File_("2027.2.5", ("drugs", [With(Tablet("KY0001", "架空A錠"), "nameKana", "カクウエー"), Tablet("KY0002", "架空B錠", claimCode: "990200009"), Tablet("KY0003", "架空C錠", available: false), Tablet("KY0005", "架空E錠")])));
        var all = DiffOf("drug", before, after);
        Assert.Contains("カクウノクスリ → カクウエー", LineOf(all, "KY0001"), StringComparison.Ordinal);
        Assert.Contains("990200001 → 990200009", LineOf(all, "KY0002"), StringComparison.Ordinal);
        Assert.Contains("使えなくなる", LineOf(all, "KY0003"), StringComparison.Ordinal);
        LineOf(all, "KY0004"); // なくなる薬
        Assert.Contains("使えるようになる", LineOf(all, "KY0005"), StringComparison.Ordinal);
        var cut = DiffOf("drug", before, after, all: false);
        Assert.DoesNotContain("KY000", cut, StringComparison.Ordinal); // --use-master では件数だけ
        LineOf(cut, "使えるようになる薬：1 件");

        // 病名・修飾語・検査
        var diseases = DiffOf("disease",
            File_("2027.1.5", ("diseases", [Disease("KE0001", "架空病A")]), ("modifiers", [Modifier("KN0001", "慢性")])),
            File_("2027.2.5", ("diseases", [Disease("KE0001", "架空病A", "9200109")]), ("modifiers", [Modifier("KN0001", "慢性", "suffix")])));
        Assert.Contains("9200101 → 9200109", LineOf(diseases, "KE0001"), StringComparison.Ordinal);
        Assert.Contains("前に付ける → 後ろに付ける", LineOf(diseases, "KN0001"), StringComparison.Ordinal);
        var labs = DiffOf("lab", File_("2027.1.5", ("labTests", [LabTest("ZL6001", "架空検査A")])), File_("2027.2.5", ("labTests", [LabTest("ZL6001", "架空検査A", claimCode: null)])));
        Assert.Contains("190200001 → なし", LineOf(labs, "ZL6001"), StringComparison.Ordinal);
        LineOf(labs, "請求用コードのない、使える検査");
    }

    [Fact]
    [Trait("Hazard", "HZ-505")]
    public void A_set_is_affected_when_a_code_that_vanished_comes_back_as_another_test()
    {
        // 1回目の切り替えで ZL6001 がなくなり、2回目で別の検査として現れる。1つ前の版とだけ比べると、2回目は「増える検査」にしか見えない
        var sets = new[] { new ActiveLabSet(Guid.NewGuid(), "架空の定期セット", ["ZL6001", "ZL6002"]) };
        var first = ContentOf(File_("2027.1.5", ("labTests", [LabTest("ZL6001", "架空検査A"), LabTest("ZL6002", "架空検査B")])));
        var second = ContentOf(File_("2027.2.5", ("labTests", [LabTest("ZL6002", "架空検査B")])));
        var third = ContentOf(File_("2027.3.5", ("labTests", [LabTest("ZL6001", "架空の別の検査Z"), LabTest("ZL6002", "架空検査B")])));

        Assert.Contains("架空の別の検査Z", Assert.Single(Assert.Single(OrderMasterDiff.AffectedSets(sets, second, third)).Changes), StringComparison.Ordinal);
        Assert.Single(OrderMasterDiff.AffectedSets(sets, first, second));
        Assert.Empty(OrderMasterDiff.AffectedSets(sets, second, second)); // 前にも後にもない符号は、変わらない
    }

    // ======================= 断る符号・文字の部品 =======================

    [Fact]
    public void Every_refusal_code_of_the_reader_has_an_explanation_for_the_operator()
    {
        var codes = typeof(OrderMasterFileReader).GetFields(BindingFlags.NonPublic | BindingFlags.Static)
            .Where(f => f is { IsLiteral: true } && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!).ToList();

        Assert.True(codes.Count >= 30, "符号の一覧を取り出せていない");
        Assert.All(codes, c => Assert.StartsWith("master", c, StringComparison.Ordinal));
        Assert.DoesNotContain(codes, c => OrderMasterCommands.Explain(c).Length == 0);
    }

    [Theory]
    [InlineData(0x200B, true, false)]
    [InlineData(0x2028, true, false)]
    [InlineData(0x0009, true, false)]
    [InlineData(0xFE0F, false, true)]
    [InlineData(0xE0100, false, true)]
    [InlineData(0x3164, false, true)]
    [InlineData(0xFFFD, false, false)] // 呼ぶ側ごとに扱いが違うものは、共通の部品に入れない（4.3節）
    [InlineData(0x0378, false, false)]
    [InlineData(0x3000, false, false)]
    [InlineData(0x85AC, false, false)]
    public void The_shared_character_rules_cover_only_what_every_module_refuses(int codePoint, bool controlOrFormat, bool unseen)
    {
        var rune = new Rune(codePoint);

        Assert.Equal((controlOrFormat, unseen), (UnseenText.IsControlOrFormat(rune), UnseenText.IsUnseenMark(rune)));
    }

    [Theory]
    [Trait("Req", "NFR-060-2")]
    [InlineData(MasterCommand.Load, "file")]
    [InlineData(MasterCommand.Diff, "drug", "架空の外部マスタ", "2027.2.1")]
    [InlineData(MasterCommand.Use, "drug", "架空の外部マスタ", "2027.2.1")]
    public async Task In_production_the_commands_stop_before_anything_when_a_connection_uses_the_password_of_the_development_database(string command, params string[] rest)
    {
        var connections = new Dictionary<string, string?>
        {
            ["ZeroMigration"] = "Host=127.0.0.1;Port=1;Username=zero_owner;Password=Kakuu-Pass-1668;Timeout=2", ["Zero"] = "Host=127.0.0.1;Port=1;Username=zero_app_login;Password=zero_app_dev;Timeout=2",
        };
        string[] args = [command, "kakuu-01", .. rest.Select(r => r == "file" ? PathOf(Drugs) : r)];

        var run = (await MasterCommand.RunAsync(connections, new TypedLines("2027.1.1"), args, "Production")).AssertExit(1);

        Assert.Contains("開発用", run.Text, StringComparison.Ordinal);
        Assert.Equal(0, run.Asked);
        Assert.DoesNotContain("読んだファイル", run.Text, StringComparison.Ordinal);
    }
}

/// <summary>同じく実装者の試験のうち、DB の要るもの。</summary>
[Trait("Issue", "1668")]
public sealed class Issue1668MasterSharedLoadingTests : Issue1668TestBase
{
    [Fact]
    [Trait("Hazard", "HZ-310")]
    public async Task The_shared_loading_used_by_the_import_does_not_refuse_an_injection_without_total_units()
    {
        // 投与総量の単位の確かめは、運用者の読み込みと種まきの側だけで行う（4.3節の (b) の6）。取り込みで断ると、前に受け付けた原本が引っ越せなくなる
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var id = new TenantId(tenant.Id);
        var file = SmallDrugs();
        file["drugs"]![1]!.AsObject().Remove("totalUnits");
        var json = file.ToJsonString();

        await using var provider = OrdersModule.OwnerServices(Root.Database.OwnerConnectionString);
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(id, Ct);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(Ct);
        Assert.Equal(1, await OrdersModule.LoadReleasesAsync(unitOfWork, id, json, "drug", makeCurrent: false, Ct));
        await unitOfWork.RollbackAsync(Ct);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => OrdersModule.LoadMasterAsync(Root.Database.OwnerConnectionString, id, json, Ct));
        Assert.StartsWith("master-total-units-missing", refused.Message, StringComparison.Ordinal);
    }
}
